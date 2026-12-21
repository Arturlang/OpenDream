using System.Diagnostics.Contracts;
using System.Globalization;
using System.Text;
using OpenDreamClient.Interface.Html;
using OpenDreamClient.Resources;
using OpenDreamClient.Resources.ResourceTypes;
using System.IO;
using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface.RichText;
using Robust.Shared.ContentPack;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Helper for rendering maptext to a render target.
/// Adapted from RobustToolbox's RichTextEntry.
/// </summary>
public sealed partial class MapTextRenderer {
    [Dependency] private IResourceCache _resourceCache = default!;
    [Dependency] private MarkupTagManager _tagManager = default!;
    [Dependency] private IDreamResourceManager _dreamResourceManager = default!;
    [Dependency] private IResourceManager _resourceManager = default!;
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    private ShaderInstance? _outlineShader;
    private const string OutlineShaderId = "maptext_outline";

    private const float Scale = 1f;

    /// Size in points of maptext with no font-size when the map control has none: BYOND draws it at 10pt.
    private const int FallbackFontSize = 10;

    /// The face of maptext in a family the client does not have, or with no family: BYOND draws Arial there.
    /// Liberation Sans has the metrics of Arial. NotoSans gives the letters it does not have.
    /// Regular, bold, italic, bold italic: BYOND draws Arial's own bold and italic faces.
    private static readonly ResPath[] DefaultFontPaths = {
        new("/Fonts/LiberationSans-Regular.ttf"), new("/Fonts/LiberationSans-Bold.ttf"),
        new("/Fonts/LiberationSans-Italic.ttf"), new("/Fonts/LiberationSans-BoldItalic.ttf")
    };
    private static readonly ResPath GlyphFallbackFontPath = new("/Fonts/NotoSans-Regular.ttf");

    /// <summary>
    /// font-family name to the loaded font, or null while a lookup is outstanding or
    /// after one failed. SS13 ships its map fonts as DM resources
    /// (interface/fonts/Grand9K_Pixel.ttf and friends) and refers to them by family
    /// name, so the name has to be resolved back to a resource before it can be drawn.
    /// </summary>
    private readonly Dictionary<string, FontResource?> _fontFamilies = new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _fontFamiliesRequested = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Built fonts by family/size. Every span asks for a font and word-wrap walks the
    /// message twice more, so building a VectorFont per lookup meant several allocations
    /// per maptext per frame. Only fully-resolved families are cached; a family whose
    /// lookup is still outstanding must not have its fallback stick.
    /// </summary>
    private readonly Dictionary<(string? Family, int Size, bool Bold, bool Italic), Font> _fontCache = new();

    /// <summary>
    /// Class name to its declaration block, from the map control's `style` param. SS13
    /// keeps nearly all of its maptext styling there rather than inline: MAPTEXT() emits
    /// only &lt;span class='maptext'&gt;, and runechat adds `center` plus a size class. With
    /// no stylesheet the common case draws in the fallback face, left-aligned.
    /// </summary>
    private readonly Dictionary<string, string> _classRules = new(StringComparer.OrdinalIgnoreCase);

    private string _styleSheetSource = string.Empty;

    /// The map control's own font-family/font-size, which all maptext inherits.
    /// The size is in points, the unit both BYOND and Robust's font sizing take.
    private string? _mapFontFamily;
    private int _mapFontSize = FallbackFontSize;

    private readonly Color _defaultColor = Color.White;

    /// The face maptext falls back to: the map control's own font, not NotoSans.
    private Font DefaultFont => GetFont(_mapFontFamily, _mapFontSize);

    /// <summary>
    /// Adopts the map control's font and stylesheet. Both are skin properties rather
    /// than anything the game sends per-atom, so they are pushed in whenever the
    /// interface (re)loads.
    /// </summary>
    public void SetMapStyle(string styleSheet, string fontFamily, int fontSizePoints) {
        if (!_watchingResources) {
            _watchingResources = true;
            _dreamResourceManager.ResourceUpdated += ForgetMissingFonts;
        }

        if (!string.Equals(styleSheet, _styleSheetSource, StringComparison.Ordinal)) {
            _styleSheetSource = styleSheet;
            ParseStyleSheet(styleSheet);
            DreamViewOverlay.RequestRedraw();
        }

        var family = string.IsNullOrWhiteSpace(fontFamily) ? null : fontFamily.Trim().Trim('\'', '"').Trim();
        var size = fontSizePoints > 0 ? fontSizePoints : FallbackFontSize;
        if (family == _mapFontFamily && size == _mapFontSize)
            return;

        DreamViewOverlay.RequestRedraw();
        _mapFontFamily = family;
        _mapFontSize = size;
        _fontCache.Clear();
        if (family != null && !_fontFamilies.ContainsKey(family))
            RequestFontFamily(family);
    }

    /// <summary>
    /// Off a server: forget its fonts, icon files and skin style. They are the server's (resource ids, files by
    /// name); kept, a family that one server did not have stayed "none" on the next one (MISC-45).
    /// </summary>
    public void Reset() {
        _generation++;
        _fontFamilies.Clear();
        _fontFamiliesRequested.Clear();
        _fontCache.Clear();
        _fontWaiters.Clear();
        _iconFiles.Clear();
        _iconWaiters.Clear();
        _classRules.Clear();
        _styleSheetSource = string.Empty;
        _mapFontFamily = null;
        _mapFontSize = FallbackFontSize;
        DreamViewOverlay.RequestRedraw(); // Drops the laid-out maptext too
    }

    /// Counts the resets: an answer for a lookup made before the last one is dropped
    private int _generation;

    private bool _watchingResources;

    /// The server's resources changed: a family it did not have is asked for again at its next use
    private void ForgetMissingFonts() {
        var missing = new List<string>();
        foreach (var (family, font) in _fontFamilies) {
            if (font == null)
                missing.Add(family);
        }

        if (missing.Count == 0)
            return;

        foreach (var family in missing) {
            _fontFamilies.Remove(family);
            _fontFamiliesRequested.Remove(family);
        }

        _fontCache.Clear();
        DreamViewOverlay.RequestRedraw();
    }

    /// <summary>
    /// Pulls bare class selectors out of a skin stylesheet. Anything else - element
    /// selectors like `img.icon`, descendant selectors - has no counterpart in a maptext
    /// span, so it is skipped rather than half-applied.
    /// </summary>
    private void ParseStyleSheet(string css) {
        _classRules.Clear();

        var i = 0;
        while (i < css.Length) {
            var open = css.IndexOf('{', i);
            if (open < 0)
                break;

            var close = css.IndexOf('}', open + 1);
            if (close < 0)
                break;

            var body = css[(open + 1)..close];
            foreach (var selector in css[i..open].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
                if (selector.Length < 2 || selector[0] != '.')
                    continue;

                var name = selector[1..];
                if (name.AsSpan().IndexOfAny(" 	.#:>[".AsSpan()) >= 0)
                    continue;

                // Later rules for the same class append rather than replace, so the last
                // declaration of a property wins the way a real cascade would resolve it.
                _classRules[name] = _classRules.TryGetValue(name, out var existing)
                    ? existing + ";" + body
                    : body;
            }

            // Fetch the fonts the classes name now, as BYOND has them from the start. Fetched at the first maptext
            // in them, that maptext was drawn in the default face until the font came (TGMC's HUD after a swap).
            foreach (var declaration in body.Split(';')) {
                var colon = declaration.IndexOf(':');
                if (colon < 0)
                    continue;

                var property = declaration[..colon].Trim();
                string? family = null;
                if (property.Equals("font-family", StringComparison.OrdinalIgnoreCase))
                    family = ParseFontFamily(declaration[(colon + 1)..]);
                else if (property.Equals("font", StringComparison.OrdinalIgnoreCase))
                    family = ParseFontShorthand(declaration[(colon + 1)..])?.Family;
                if (family != null && !_fontFamilies.ContainsKey(family))
                    RequestFontFamily(family);
            }

            i = close + 1;
        }
    }

    /// <summary>
    /// The declaration blocks that apply to a node, in cascade order: each of its
    /// classes, then its inline style, so `style` overrides `class`.
    /// </summary>
    private IEnumerable<string> EnumerateDeclarations(MarkupNode node) {
        if (node.Attributes.TryGetValue("class", out var classParameter) &&
            classParameter.StringValue is { } classes) {
            foreach (var name in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
                if (_classRules.TryGetValue(name, out var body))
                    yield return body;
            }
        }

        if (node.Attributes.TryGetValue("style", out var styleParameter) &&
            styleParameter.StringValue is { } style)
            yield return style;
    }

    /// <summary>
    /// Maptext sizes are carried in points, because that is what BYOND and Robust both
    /// take: FontManager hands FreeType the size as a point value against a 96 DPI base,
    /// so a point is 4/3 of a pixel at either end and no conversion belongs in between.
    ///
    /// Getting this right is not cosmetic. SS13's map fonts are pixel fonts drawn at one
    /// exact pixel size and declared at the matching point size - Grand9K Pixel at 6pt
    /// rasterises to 8 pixels per em, which reproduces its shipped metrics exactly
    /// (advance 5 for 'e', 6 for 'M', 2 for 'i', 12 for a line). Rasterise it a size off
    /// and every glyph lands between pixels, which is what makes maptext look blurry.
    /// </summary>
    private static int PixelsToPoints(float pixels) => Math.Max(1, (int)MathF.Round(pixels * 0.75f));

    private static ISawmill Sawmill => Logger.GetSawmill("opendream.maptext");

    private readonly record struct TextOutline(Color Color, int Size);

    /// An icon in the text (BYOND's "\icon[x]": &lt;IMG CLASS=icon SRC=[ref] ICONSTATE='state'&gt;), drawn at its own size
    private readonly record struct MapIcon(AtlasTexture Texture, int Width, int Height);

    /// The text of an img node: one rune that the layout reads as the node's icon
    private const char IconChar = (char)0xFFFC;
    private static readonly string IconText = IconChar.ToString();

    /// Icon files by resource id; null while one loads
    private readonly Dictionary<int, DMIResource?> _iconFiles = new();
    private readonly Dictionary<int, List<Action>> _iconWaiters = new();

    private sealed class MapTextContext {
        /// The icon of the last img node, for its IconChar
        public MapIcon? Icon;
        public readonly MarkupDrawingContext Drawing = new(null);
        public readonly Stack<TextOutline?> Outline = new();
        /// Inherited font-family, so a nested span that only sets font-size keeps the face.
        public readonly Stack<string?> Family = new();
        /// CSS line-height multiplier. SS13's pixel fonts declare their own (TinyUnicode
        /// 0.75, Spess Font 1.4) because the faces carry more leading than the design
        /// wants, so ignoring it spaces multi-line maptext wrongly.
        public readonly Stack<float> LineHeight = new();
        /// Whether the run is underlined, from <u> or text-decoration.
        public readonly Stack<bool> Underline = new();
        /// Whether the run is struck through, from <s> or text-decoration.
        public readonly Stack<bool> Strike = new();
        public readonly Stack<bool> Bold = new();
        public readonly Stack<bool> Italic = new();
    }

    private enum TextAlignment {
        Left,
        Center,
        Right
    }

    /// <summary>
    /// The size maptext would draw at, wrapped at <paramref name="maxWidth"/> (0 for no
    /// wrapping). This is what client.MeasureText() reports, and SS13 sizes every
    /// runechat box from it, so it has to agree with what RenderToTarget then draws.
    /// </summary>
    public Vector2i Measure(string maptext, int maxWidth) {
        var message = new FormattedMessage();
        HtmlParser.Parse(StringFormatDecoder.RemoveFormatting(maptext), message);

        var (_, lineBreaks) = ProcessWordWrap(message, maxWidth > 0 ? maxWidth : float.MaxValue);
        var (height, _) = GetLineBaselines(message, lineBreaks);

        var width = 0f;
        foreach (var lineWidth in GetLineWidths(message, lineBreaks))
            width = MathF.Max(width, lineWidth);

        return new Vector2i((int)MathF.Ceiling(width), height);
    }

    /// <summary>
    /// As <see cref="Measure"/>, after the fonts and icon files of the text are loaded (at most 3 s), so the size is
    /// the one it is drawn at, as on BYOND. Runechat measures each message before it shows it; the first one was
    /// measured in the default face (Grand9K Pixel not loaded yet) and with no icons.
    /// </summary>
    public void MeasureWhenReady(string maptext, int maxWidth, Action<Vector2i> done) {
        // This first measure also asks for the fonts and icon files
        var size = Measure(maptext, maxWidth);
        var missing = new List<int>();
        if (maptext.Contains("<img", StringComparison.OrdinalIgnoreCase)) {
            var message = new FormattedMessage();
            HtmlParser.Parse(StringFormatDecoder.RemoveFormatting(maptext), message);
            foreach (var node in message) {
                if (node.Name == "img" && TryGetIconFileId(node, out var id) &&
                    _iconFiles.TryGetValue(id, out var file) && file == null && !missing.Contains(id))
                    missing.Add(id);
            }
        }

        var fontsPending = FontsPending;
        if (missing.Count == 0 && !fontsPending) {
            done(size);
            return;
        }

        var left = missing.Count + (fontsPending ? 1 : 0);
        var answered = false;
        void Answer() {
            if (answered)
                return;
            answered = true;
            done(Measure(maptext, maxWidth));
        }

        void Loaded() {
            if (--left == 0)
                Answer();
        }

        foreach (var id in missing) {
            if (!_iconWaiters.TryGetValue(id, out var waiters))
                _iconWaiters[id] = waiters = new List<Action>();
            waiters.Add(Loaded);
        }

        if (fontsPending)
            _fontWaiters.Add(Loaded);
        Robust.Shared.Timing.Timer.Spawn(3000, Answer);
    }

    /// A font family asked for and not found or loaded yet
    private bool FontsPending => _fontFamiliesRequested.Count > _fontFamilies.Count;

    private readonly List<Action> _fontWaiters = new();

    private void FontFamilyDone() {
        if (FontsPending || _fontWaiters.Count == 0)
            return;

        var waiters = _fontWaiters.ToArray();
        _fontWaiters.Clear();
        foreach (var waiter in waiters)
            waiter();
    }

    private static bool TryGetIconFileId(MarkupNode node, out int id) {
        id = 0;
        if (!node.Attributes.TryGetValue("src", out var src) || src.StringValue is not { } text)
            return false;

        var span = text.AsSpan().Trim();
        if (span.Length > 2 && span[0] == '[' && span[^1] == ']')
            span = span[1..^1];
        if (!span.StartsWith("0x".AsSpan()) ||
            !uint.TryParse(span[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var iconRef))
            return false;

        // The low 24 bits of a resource ref are its id
        id = (int)(iconRef & 0xFFFFFF);
        return iconRef != 0;
    }

    private void RequestIconFile(int id) {
        if (_iconFiles.ContainsKey(id))
            return;

        _iconFiles[id] = null;
        var generation = _generation;
        _dreamResourceManager.LoadResourceAsync<DMIResource>(id, dmi => {
            if (generation != _generation)
                return;

            _iconFiles[id] = dmi;
            DreamViewOverlay.RequestRedraw();
            if (_iconWaiters.Remove(id, out var waiters)) {
                foreach (var waiter in waiters)
                    waiter();
            }
        });
    }

    /// The icon an img node draws: its file's state (ICONSTATE, else ""), dir (ICONDIR, else south) and frame
    /// (ICONFRAME from 1, else the first). Null when there is none or the file is not loaded yet.
    private MapIcon? GetIcon(MarkupNode node) {
        if (!TryGetIconFileId(node, out var id))
            return null;
        if (!_iconFiles.TryGetValue(id, out var dmi)) {
            RequestIconFile(id);
            return null;
        }

        if (dmi?.GetState(GetAttribute(node, "iconstate") ?? string.Empty) is not { } state)
            return null;

        var dir = AtomDirection.South;
        if (GetAttribute(node, "icondir") is { } dirText)
            dir = ParseDir(dirText);

        var frames = state.GetFrames(dir);
        if (frames.Length == 0)
            return null;

        var frame = 0;
        if (GetAttribute(node, "iconframe") is { } frameText && int.TryParse(frameText, out var f))
            frame = Math.Clamp(f - 1, 0, frames.Length - 1);

        var texture = frames[frame];
        return new MapIcon(texture, (int)texture.Width, (int)texture.Height);
    }

    private static string? GetAttribute(MarkupNode node, string name) {
        return node.Attributes.TryGetValue(name, out var value) ? value.StringValue : null;
    }

    private static AtomDirection ParseDir(string text) {
        text = text.Trim();
        if (int.TryParse(text, out var number))
            return (AtomDirection)number;

        return text.ToUpperInvariant() switch {
            "NORTH" => AtomDirection.North,
            "EAST" => AtomDirection.East,
            "WEST" => AtomDirection.West,
            "NORTHEAST" => AtomDirection.Northeast,
            "NORTHWEST" => AtomDirection.Northwest,
            "SOUTHEAST" => AtomDirection.Southeast,
            "SOUTHWEST" => AtomDirection.Southwest,
            _ => AtomDirection.South
        };
    }

    // TODO: This is probably unoptimal and could cache a lot of things between frames
    public void RenderToTarget(DrawingHandleWorld handle, IRenderTexture texture, string maptext) {
        handle.RenderInRenderTarget(texture, () => {
            handle.SetTransform(DreamViewOverlay.CreateRenderTargetFlipMatrix(texture.Size, Vector2.Zero));

            var message = new FormattedMessage();
            HtmlParser.Parse(StringFormatDecoder.RemoveFormatting(maptext), message);

            var (_, lineBreaks) = ProcessWordWrap(message, texture.Size.X);
            var alignment = GetTextAlignment(message);
            var lineWidths = GetLineWidths(message, lineBreaks);
            var (height, baseLines) = GetLineBaselines(message, lineBreaks, drawing: true);
            // The text block is at the bottom of the box; valign moves it up. Whole pixels, so letters stay sharp.
            var lift = MathF.Floor((texture.Size.Y - height) * GetVerticalAlignment(message));

            // Pass 0 draws the outlines, pass 1 the letters, as BYOND does: drawn per letter, the outline of a
            // letter covered the edge of the letter before it.
            for (var pass = 0; pass < 2; pass++) {
            if (pass == 0) {
                _outlineShader ??= _prototypeManager.Index<ShaderPrototype>(OutlineShaderId).Instance();
                handle.UseShader(_outlineShader);
            } else {
                handle.UseShader(null);
            }

            var context = CreateContext();

            var currentLine = 0;
            // Y is only settled once the first span has been read, since the line height
            // is the drawing font's, not the fallback face's.
            var baseLine = new Vector2(GetAlignedX(texture.Size.X, lineWidths, currentLine, alignment), 0);
            var placedFirstLine = false;
            var lineBreakIndex = 0;
            var globalBreakCounter = 0;

            foreach (var node in message) {
                var text = ProcessNode(node, context);
                if (!context.Drawing.Color.TryPeek(out var color))
                    color = _defaultColor;
                // The engine makes a draw colour linear; the map works on sRGB bytes, as BYOND does.
                // Without this, text colours came out darker and more saturated (TGMC runechat names).
                color = Color.ToSrgb(color);
                if (!context.Drawing.Font.TryPeek(out var font))
                    font = DefaultFont;
                context.Outline.TryPeek(out var outline);
                context.Underline.TryPeek(out var underline);
                context.Strike.TryPeek(out var strike);

                foreach (var rune in text.EnumerateRunes()) {
                    if (!placedFirstLine) {
                        baseLine.Y = baseLines[0] + lift;
                        placedFirstLine = true;
                    }

                    if (lineBreakIndex < lineBreaks.Count && lineBreaks[lineBreakIndex] == globalBreakCounter) {
                        currentLine += 1;
                        var y = currentLine < baseLines.Count ? baseLines[currentLine] : baseLines[^1];
                        baseLine = new(GetAlignedX(texture.Size.X, lineWidths, currentLine, alignment), y + lift);
                        lineBreakIndex += 1;
                    }

                    // An icon stands on the baseline and takes the text's outline, as on BYOND
                    if (rune.Value == IconChar && context.Icon is { } icon) {
                        var box = new Box2(baseLine.X, baseLine.Y, baseLine.X + icon.Width, baseLine.Y + icon.Height);
                        if (pass == 1) {
                            handle.DrawTextureRect(icon.Texture, box, Color.White);
                        } else if (outline is { } iconOutline) {
                            var outlineColor = Color.ToSrgb(iconOutline.Color);
                            var cornerColor = Color.ToSrgb(iconOutline.Color.WithAlpha(iconOutline.Color.A * 0.5f));
                            for (var y = -iconOutline.Size; y <= iconOutline.Size; y++) {
                                for (var x = -iconOutline.Size; x <= iconOutline.Size; x++) {
                                    if (x == 0 && y == 0)
                                        continue;

                                    var corner = Math.Abs(x) == iconOutline.Size && Math.Abs(y) == iconOutline.Size;
                                    handle.DrawTextureRect(icon.Texture, box.Translated(new Vector2(x, y)),
                                        corner ? cornerColor : outlineColor);
                                }
                            }
                        }

                        baseLine.X += icon.Width;
                        globalBreakCounter += 1;
                        continue;
                    }

                    var metric = font.GetCharMetrics(rune, Scale);
                    Vector2 mod = new Vector2(0);
                    if (metric.HasValue)
                        mod.Y += metric.Value.BearingY - (metric.Value.Height - metric.Value.BearingY);

                    if (pass == 0) {
                        var outlineAdvance = metric?.Advance ?? 0f;
                        if (outline is { } textOutline) {
                            // The corners of the outline are at half strength, as on BYOND
                            var outlineColor = Color.ToSrgb(textOutline.Color);
                            var cornerColor = Color.ToSrgb(textOutline.Color.WithAlpha(textOutline.Color.A * 0.5f));
                            for (var y = -textOutline.Size; y <= textOutline.Size; y++) {
                                for (var x = -textOutline.Size; x <= textOutline.Size; x++) {
                                    if (x == 0 && y == 0)
                                        continue;

                                    var corner = Math.Abs(x) == textOutline.Size && Math.Abs(y) == textOutline.Size;
                                    var offset = new Vector2(x, y);
                                    outlineAdvance = font.DrawChar(handle, rune, baseLine + mod + offset, Scale, corner ? cornerColor : outlineColor);
                                    // BYOND outlines the underline too
                                    if (underline)
                                        handle.DrawRect(UnderlineBox(font, baseLine, outlineAdvance).Translated(offset), corner ? cornerColor : outlineColor);
                                    if (strike)
                                        handle.DrawRect(StrikeBox(font, baseLine, outlineAdvance).Translated(offset), corner ? cornerColor : outlineColor);
                                }
                            }
                        }

                        baseLine.X += outlineAdvance;
                        globalBreakCounter += 1;
                        continue;
                    }

                    var advance = font.DrawChar(handle, rune, baseLine + mod, Scale, color);

                    // Drawn per glyph so the rule runs unbroken through spaces
                    if (underline)
                        handle.DrawRect(UnderlineBox(font, baseLine, advance), color);
                    if (strike)
                        handle.DrawRect(StrikeBox(font, baseLine, advance), color);

                    baseLine.X += advance;

                    globalBreakCounter += 1;
                }
            }
            }
        // Clear to the premultiplied identity, not Color.Transparent - that is WHITE
        // with zero alpha, and this target is composited as a premultiplied source,
        // where a texel contributes its colour regardless of alpha.
        }, Color.Black.WithAlpha(0));
    }

    /// The underline under one glyph: a 16th of the line thick (BYOND: 1 px at Arial 12pt), half the descent below
    /// the baseline.
    private static Box2 UnderlineBox(Font font, Vector2 baseLine, float advance) {
        var thickness = MathF.Max(1f, MathF.Round(font.GetHeight(Scale) / 16f));
        var top = baseLine.Y - MathF.Max(1f, MathF.Round(font.GetDescent(Scale) / 2f));
        return new Box2(baseLine.X, top - thickness, baseLine.X + advance, top);
    }

    /// The line through one glyph: as thick as the underline, its centre 0.4 of the line height above the bottom of
    /// the line (BYOND: Arial 10pt and 12pt, Pixellari 12pt; Grand9K Pixel 6pt 1 px higher).
    private static Box2 StrikeBox(Font font, Vector2 baseLine, float advance) {
        var thickness = MathF.Max(1f, MathF.Round(font.GetHeight(Scale) / 16f));
        var centre = 0.4f * font.GetHeight(Scale) - font.GetDescent(Scale);
        var bottom = baseLine.Y + MathF.Round(centre - thickness / 2f);
        return new Box2(baseLine.X, bottom, baseLine.X + advance, bottom + thickness);
    }

    private static float GetAlignedX(float width, IReadOnlyList<float> lineWidths, int line, TextAlignment alignment) {
        if (alignment == TextAlignment.Left || line >= lineWidths.Count)
            return 0;

        return alignment switch {
            // Whole pixels, rounded down as BYOND does: at a half pixel the letters were drawn blurred
            TextAlignment.Center => MathF.Max(0, MathF.Floor((width - lineWidths[line]) / 2)),
            TextAlignment.Right => MathF.Max(0, width - lineWidths[line]),
            _ => 0
        };
    }

    private TextAlignment GetTextAlignment(FormattedMessage message) {
        var alignment = TextAlignment.Left;

        foreach (var node in message) {
            if (node.Attributes.TryGetValue("align", out var alignParameter) &&
                alignParameter.StringValue is { } align && align.Trim().ToLowerInvariant() is not ("top" or "middle" or "bottom"))
                alignment = ParseAlignment(align);

            // Runechat centres itself with `class='center'`, so a stylesheet lookup is
            // the only way to find the alignment of the most common maptext there is.
            foreach (var declarations in EnumerateDeclarations(node)) {
                foreach (var declaration in declarations.Split(';', StringSplitOptions.RemoveEmptyEntries)) {
                    var parts = declaration.Split(':', 2, StringSplitOptions.TrimEntries);
                    if (parts.Length == 2 && parts[0].Equals("text-align", StringComparison.OrdinalIgnoreCase))
                        alignment = ParseAlignment(parts[1]);
                }
            }
        }

        return alignment;
    }

    /// <summary>
    /// Where the text block sits in the maptext box: 0 at the bottom (no valign, as BYOND), 0.5 middle, 1 top.
    /// BYOND takes valign, align='top' (TGMC's nuke timer) and vertical-align.
    /// </summary>
    private float GetVerticalAlignment(FormattedMessage message) {
        var result = 0f;

        foreach (var node in message) {
            if (node.Attributes.TryGetValue("valign", out var valign) && valign.StringValue is { } v)
                result = ParseVerticalAlignment(v) ?? result;
            // align='center' is the horizontal one
            if (node.Attributes.TryGetValue("align", out var align) && align.StringValue is { } a &&
                !a.Trim().Equals("center", StringComparison.OrdinalIgnoreCase))
                result = ParseVerticalAlignment(a) ?? result;

            foreach (var declarations in EnumerateDeclarations(node)) {
                foreach (var declaration in declarations.Split(';', StringSplitOptions.RemoveEmptyEntries)) {
                    var parts = declaration.Split(':', 2, StringSplitOptions.TrimEntries);
                    if (parts.Length == 2 && parts[0].Equals("vertical-align", StringComparison.OrdinalIgnoreCase))
                        result = ParseVerticalAlignment(parts[1]) ?? result;
                }
            }
        }

        return result;
    }

    private static float? ParseVerticalAlignment(string value) {
        return value.Trim().ToLowerInvariant() switch {
            "top" => 1f,
            "middle" or "center" => 0.5f,
            "bottom" => 0f,
            _ => null
        };
    }

    private static TextAlignment ParseAlignment(string value) {
        return value.Trim().ToLowerInvariant() switch {
            "center" => TextAlignment.Center,
            "right" => TextAlignment.Right,
            _ => TextAlignment.Left
        };
    }

    private List<float> GetLineWidths(FormattedMessage message, IReadOnlyList<int> lineBreaks) {
        var context = CreateContext();

        var result = new List<float> {0};
        var lineBreakIndex = 0;
        var globalBreakCounter = 0;
        // Spaces at the end of a line do not count, as on BYOND: a wrapped line was centred a pixel to the left
        var trailing = 0f;

        foreach (var node in message) {
            var text = ProcessNode(node, context);
            if (!context.Drawing.Font.TryPeek(out var font))
                font = DefaultFont;

            foreach (var rune in text.EnumerateRunes()) {
                if (lineBreakIndex < lineBreaks.Count && lineBreaks[lineBreakIndex] == globalBreakCounter) {
                    result[^1] -= trailing;
                    trailing = 0;
                    result.Add(0);
                    lineBreakIndex += 1;
                }

                if (rune.Value == IconChar && context.Icon is { } icon) {
                    result[^1] += icon.Width;
                    trailing = 0;
                } else if (font.TryGetCharMetrics(rune, Scale, out var metric)) {
                    result[^1] += metric.Advance;
                    trailing = Rune.IsWhiteSpace(rune) ? trailing + metric.Advance : 0;
                }

                globalBreakCounter += 1;
            }
        }

        result[^1] -= trailing;
        return result;
    }

    /// <summary>
    /// The block's height and each line's baseline (up from the block's bottom). A line is as tall as the
    /// tallest text on it. The break of a &lt;br&gt; does not count: it is in the outer span, and TGMC's
    /// screen texts put the &lt;br&gt; in a 20pt span between a 12pt and a 10pt line (a 20pt gap on OD before).
    /// As BYOND: the first baseline is an ascent below the top, the next baseline is half of the two line heights
    /// below it, and the block ends a descent below the last baseline, so g, p and y are not cut.
    /// </summary>
    private (int Height, List<float> BaseLines) GetLineBaselines(FormattedMessage message, IReadOnlyList<int> lineBreaks,
        bool drawing = false) {
        var context = CreateContext();
        var lines = new List<(float Height, float Ascent, float Descent)>();
        (float Height, float Ascent, float Descent)? current = null;
        (float Height, float Ascent, float Descent)? breakFont = null; // for a line with no text
        var lineBreakIndex = 0;
        var globalBreakCounter = 0;
        // The tallest icon of each line (0: none)
        List<float>? icons = null;
        var lineIcon = 0f;

        foreach (var node in message) {
            var text = ProcessNode(node, context);
            if (!context.Drawing.Font.TryPeek(out var font))
                font = DefaultFont;
            var metrics = (Height: LineHeightOf(font, context), Ascent: (float)font.GetAscent(Scale),
                Descent: (float)font.GetDescent(Scale));

            foreach (var rune in text.EnumerateRunes()) {
                if (lineBreakIndex < lineBreaks.Count && lineBreaks[lineBreakIndex] == globalBreakCounter) {
                    // A line of icons only has no ascent or descent of a font (BYOND: an icon alone is as tall as it)
                    lines.Add(current ?? breakFont ?? (lineIcon > 0 ? (0, 0, 0) : metrics));
                    if (icons != null || lineIcon > 0) {
                        icons ??= new List<float>();
                        while (icons.Count < lines.Count - 1)
                            icons.Add(0);
                        icons.Add(lineIcon);
                    }

                    lineIcon = 0;
                    current = null;
                    breakFont = null;
                    lineBreakIndex += 1;
                }

                globalBreakCounter += 1;
                if (rune == new Rune('\n')) {
                    breakFont ??= metrics;
                    continue;
                }

                if (rune.Value == IconChar && context.Icon is { } icon) {
                    lineIcon = MathF.Max(lineIcon, icon.Height);
                    continue;
                }

                if (current is not { } line || metrics.Height > line.Height)
                    current = metrics;
            }
        }

        lines.Add(current ?? breakFont ?? (lineIcon > 0 ? (0, 0, 0) :
                  (LineHeightOf(DefaultFont, context), DefaultFont.GetAscent(Scale), DefaultFont.GetDescent(Scale))));
        if (icons != null || lineIcon > 0) {
            icons ??= new List<float>();
            while (icons.Count < lines.Count - 1)
                icons.Add(0);
            icons.Add(lineIcon);
        }

        // Breaks after the last rune (a trailing <br> that wraps nothing) still make lines
        while (lines.Count < lineBreaks.Count + 1) {
            lines.Add(lines[^1]);
            icons?.Add(0);
        }

        // Baselines down from the top, on whole pixels so the letters stay sharp
        var fromTop = new List<float>(lines.Count);
        var baseLine = lines[0].Ascent;
        if (icons != null) {
            // An icon taller than the text's ascent pushes its line down by the difference; the gap below its
            // line grows by that times the line-height (BYOND 516: Grand9K Pixel and Spess Font, line-height
            // normal, 1.0 and 1.4). Baselines go down to whole pixels.
            baseLine += IconExtra(0);
            fromTop.Add(baseLine);
            for (var i = 1; i < lines.Count; i++) {
                var above = lines[i - 1].Ascent > 0 ? lines[i - 1].Height / lines[i - 1].Ascent : 1f;
                baseLine = MathF.Floor(baseLine + (lines[i - 1].Height + lines[i].Height) / 2 + IconExtra(i) +
                                       (above - 1) * IconExtra(i - 1) + 0.01f);
                fromTop.Add(baseLine);
            }
        } else {
            fromTop.Add(baseLine);
            for (var i = 1; i < lines.Count; i++) {
                baseLine += (lines[i - 1].Height + lines[i].Height) / 2;
                fromTop.Add(MathF.Floor(baseLine + 0.5f));
            }
        }

        float IconExtra(int i) => MathF.Max(0, icons![i] - lines[i].Ascent);

        // Below the last baseline the descent, or its line's height past the ascent where that is more (BYOND 516,
        // Spess Font 6pt line-height 1.9: the text 3 px higher, 1.4 the same; /tg/'s xenobio console HUD, TG-30)
        var height = Math.Max((int)MathF.Ceiling(fromTop[^1] + lines[^1].Descent),
            (int)MathF.Floor(fromTop[^1] + lines[^1].Height - lines[^1].Ascent + 0.01f));
        // BYOND draws the gap below a last line with a tall icon too, but MeasureText leaves it out (Spess Font,
        // line-height 1.4: a 9 px icon 1 px higher, a 16 px icon 4 px)
        if (drawing && icons != null && lines[^1].Ascent > 0)
            height += (int)MathF.Floor((lines[^1].Height / lines[^1].Ascent - 1) * IconExtra(lines.Count - 1) + 0.01f);
        var baseLines = new List<float>(lines.Count);
        foreach (var y in fromTop)
            baseLines.Add(height - y);

        return (height, baseLines);
    }

    private MapTextContext CreateContext() {
        var context = new MapTextContext();
        context.Drawing.Color.Push(_defaultColor);
        context.Family.Push(null);
        context.Drawing.Font.Push(DefaultFont);
        context.Outline.Push(null);
        context.LineHeight.Push(0f); // normal
        context.Underline.Push(false);
        context.Strike.Push(false);
        context.Bold.Push(false);
        context.Italic.Push(false);
        return context;
    }

    private string ProcessNode(MarkupNode node, MapTextContext context) {
        // If a nodes name is null it's a text node.
        if (node.Name == null) {
            context.Icon = null;
            return node.Value.StringValue ?? "";
        }

        if (node.Name == "img") {
            context.Icon = node.Closing ? null : GetIcon(node);
            return context.Icon == null ? "" : IconText;
        }

        // <u> is the tag SS13 reaches for when a clickable maptext button is hovered,
        // so it has to nest and inherit like any other styled element rather than being
        // dropped as an unknown tag.
        // <font> takes the face of the text around it, as on BYOND (TGMC's cooldown numbers)
        if (node.Name is "span" or "div" or "u" or "font" or "b" or "strong" or "i" or "em" or "s" or "strike") {
            if (!node.Closing) {
                PushStyledContext(node, context);
                return "";
            }

            // A closing tag with no opening one must not empty the stacks
            if (context.Drawing.Font.Count <= 1)
                return "";

            context.Drawing.Font.Pop();
            context.Family.Pop();
            context.Drawing.Color.Pop();
            context.Outline.Pop();
            context.LineHeight.Pop();
            context.Underline.Pop();
            context.Strike.Pop();
            context.Bold.Pop();
            context.Italic.Pop();
            return "";
        }

        //Skip the node if there is no markup tag for it.
        if (!_tagManager.TryGetMarkupTagHandler(node.Name, null, out var tag))
            return "";

        if (!node.Closing) {
            tag.PushDrawContext(node, context.Drawing);
            return tag.TextBefore(node);
        }

        tag.PopDrawContext(node, context.Drawing);
        return tag.TextAfter(node);
    }

    private static readonly int[] HtmlFontPoints = { 8, 10, 12, 14, 18, 24, 36 };

    private void PushStyledContext(MarkupNode node, MapTextContext context) {
        var color = context.Drawing.Color.Peek();
        var font = context.Drawing.Font.Peek();
        var outline = context.Outline.Peek();

        // Size and family are resolved together: either one alone still has to produce
        // a whole font, and both inherit from the enclosing span when unset.
        var family = context.Family.Peek();
        var size = SizeOf(font);
        var lineHeight = context.LineHeight.Peek();
        var underline = context.Underline.Peek() || node.Name == "u";
        var strike = context.Strike.Peek() || node.Name is "s" or "strike";
        var bold = context.Bold.Peek() || node.Name is "b" or "strong";
        var italic = context.Italic.Peek() || node.Name is "i" or "em";
        var styled = bold != context.Bold.Peek() || italic != context.Italic.Peek();

        if (node.Name == "font") {
            // HTML size 1-7 in points, as browsers have them. BYOND draws size 2 at 10pt (TGMC's cooldown numbers).
            if (node.Attributes.TryGetValue("size", out var sizeParameter) && sizeParameter.LongValue is { } htmlSize) {
                size = HtmlFontPoints[(int)Math.Clamp(htmlSize, 1, 7) - 1];
                styled = true;
            }

            if (node.Attributes.TryGetValue("face", out var faceParameter) && faceParameter.StringValue is { } face) {
                family = ParseFontFamily(face) ?? family;
                styled = true;
            }

            if (node.Attributes.TryGetValue("color", out var colorParameter) && colorParameter.ColorValue is { } fontColor)
                color = fontColor;
        }

        foreach (var declarations in EnumerateDeclarations(node)) {
            foreach (var declaration in declarations.Split(';', StringSplitOptions.RemoveEmptyEntries)) {
                var parts = declaration.Split(':', 2, StringSplitOptions.TrimEntries);
                if (parts.Length != 2)
                    continue;

                switch (parts[0].ToLowerInvariant()) {
                    case "color":
                        color = ParseColor(parts[1]) ?? color;
                        break;
                    case "font-size":
                        size = ParseFontSize(parts[1]) ?? size;
                        styled = true;
                        break;
                    case "font-family":
                        family = ParseFontFamily(parts[1]) ?? family;
                        styled = true;
                        break;
                    case "font":
                        if (ParseFontShorthand(parts[1]) is not { } shorthand)
                            break;

                        size = shorthand.Size;
                        family = shorthand.Family;
                        bold = shorthand.Bold;
                        italic = shorthand.Italic;
                        lineHeight = shorthand.LineHeight ?? lineHeight;
                        styled = true;
                        break;
                    case "line-height":
                        lineHeight = ParseLineHeight(parts[1]) ?? lineHeight;
                        break;
                    case "text-decoration":
                    case "text-decoration-line":
                        underline = parts[1].Contains("underline", StringComparison.OrdinalIgnoreCase);
                        strike = parts[1].Contains("line-through", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "font-weight":
                        bold = ParseFontWeight(parts[1]) ?? bold;
                        styled = true;
                        break;
                    case "font-style":
                        italic = parts[1].Trim().ToLowerInvariant() switch {
                            "italic" or "oblique" => true,
                            "normal" => false,
                            _ => italic
                        };
                        styled = true;
                        break;
                    case "-dm-text-outline":
                        outline = ParseTextOutline(parts[1]) ?? outline;
                        break;
                }
            }
        }

        if (styled)
            font = GetFont(family, size, bold, italic);

        context.Family.Push(family);
        context.Drawing.Font.Push(font);
        context.Drawing.Color.Push(color);
        context.Outline.Push(outline);
        context.LineHeight.Push(lineHeight);
        context.Underline.Push(underline);
        context.Strike.Push(strike);
        context.Bold.Push(bold);
        context.Italic.Push(italic);
    }

    private static bool? ParseFontWeight(string value) {
        value = value.Trim().ToLowerInvariant();
        return value switch {
            "bold" or "bolder" => true,
            "normal" or "lighter" => false,
            _ => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var weight) ? weight >= 600 : null
        };
    }

    /// The height of a line drawn by a span. Normal: the font's ascent plus descent, with no line gap (Grand9K Pixel
    /// 6pt 12 px on BYOND). A line-height multiplier takes the ascent, as BYOND: line-height 1 is 10 px for
    /// Grand9K Pixel 6pt (TGMC runechat) and 13 px for Arial 10pt (TGMC's mission message).
    private static float LineHeightOf(Font font, MapTextContext context) {
        return context.LineHeight.TryPeek(out var m) && m > 0
            ? font.GetAscent(Scale) * m
            : font.GetHeight(Scale);
    }

    /// <summary>
    /// Builds a font for a family/size pair, falling back to the default face while a
    /// family is still being fetched (or if it has no matching resource).
    /// </summary>
    private Font GetFont(string? family, int size, bool bold = false, bool italic = false) {
        size = Math.Max(1, size);
        // An unstyled span inherits the map control's own font-family, the way BYOND
        // resolves it, rather than dropping to the engine's built-in face.
        family ??= _mapFontFamily;

        if (_fontCache.TryGetValue((family, size, bold, italic), out var cached))
            return cached;

        FontResource? resource = null;
        var resolved = family == null;
        if (family != null) {
            if (_fontFamilies.TryGetValue(family, out resource))
                resolved = true;
            else
                RequestFontFamily(family);
        }

        // A game font has no bold or italic file: made from the regular face, as GDI does for BYOND
        var font = resource != null
            ? NewFont(resource, size, false, Synthesis(bold, italic))
            : MakeDefaultFont(size, bold, italic);

        // Only cache a settled answer. Caching the fallback while a lookup is still in
        // flight would pin every maptext to the wrong face for the rest of the session.
        if (resolved)
            _fontCache[(family, size, bold, italic)] = font;

        return font;
    }

    private static FontSynthesis Synthesis(bool bold, bool italic) {
        return (bold ? FontSynthesis.Bold : FontSynthesis.None) | (italic ? FontSynthesis.Oblique : FontSynthesis.None);
    }

    private Font MakeDefaultFont(int size, bool bold, bool italic) {
        var fallback = NewFont(_resourceCache.GetResource<FontResource>(GlyphFallbackFontPath), size, false,
            Synthesis(bold, italic));
        // A client with no Liberation Sans file draws in NotoSans
        var path = DefaultFontPaths[(bold ? 1 : 0) + (italic ? 2 : 0)];
        if (!_resourceCache.TryGetResource<FontResource>(path, out var main))
            return fallback;

        // Full hinting, as BYOND's GDI: the advances of Arial (FreeType's default made lines 3% wider) and sharper stems
        return new StackedFont(NewFont(main, size, true, FontSynthesis.None), fallback);
    }

    private static readonly ResPath MapFontRootPath = new("/OpenDream/MapFonts");
    private MemoryContentRoot? _mapFontRoot;

    /// <summary>DM font files, readable at MapFontRootPath by the resource cache</summary>
    private MemoryContentRoot MapFontRoot {
        get {
            if (_mapFontRoot == null) {
                _mapFontRoot = new MemoryContentRoot();
                _resourceManager.AddRoot(MapFontRootPath, _mapFontRoot);
            }

            return _mapFontRoot;
        }
    }

    /// <summary>Hinting and synthesis need our engine fork: the official engine has neither</summary>
    private static VectorFont NewFont(FontResource resource, int size, bool fullHinting, FontSynthesis synthesis) {
#if OD_STOCK_ENGINE
        return new VectorFont(resource, size);
#else
        return new VectorFont(resource, size, fullHinting, synthesis);
#endif
    }

    private int SizeOf(Font font) {
        return font switch {
            VectorFont vector => vector.Size,
            StackedFont { _main: VectorFont vector } => vector.Size,
            _ => _mapFontSize
        };
    }

    /// <summary>
    /// Resolves a family name to a DM font resource. BYOND registers embedded fonts by
    /// the family name they declare, which we cannot read back here, so the name is
    /// mapped to candidate resource paths instead - "Spess Font" ships as SpessFont.ttf
    /// and "Grand9K Pixel" as Grand9K_Pixel.ttf, hence both the stripped and the
    /// underscored spellings.
    /// </summary>
    private void RequestFontFamily(string family) {
        if (!_fontFamiliesRequested.Add(family))
            return; // Already looking, or already failed

        var names = new List<string>();
        void AddName(string name) {
            if (!names.Contains(name))
                names.Add(name);
        }

        AddName(family);
        AddName(family.Replace(" ", "_"));
        AddName(family.Replace(" ", ""));

        var candidates = new List<string>();
        foreach (var dir in new[] { "interface/fonts/", "fonts/", "" }) {
            foreach (var name in names) {
                foreach (var ext in new[] { ".ttf", ".otf" })
                    candidates.Add(dir + name + ext);
            }
        }

        TryCandidate(family, candidates, 0, _generation);
    }

    private void TryCandidate(string family, List<string> candidates, int index, int generation) {
        if (generation != _generation)
            return;

        if (index >= candidates.Count) {
            _fontFamilies[family] = null; // Nothing matched; stay on the default face
            FontFamilyDone();
            Sawmill.Debug($"No font resource found for maptext font-family \"{family}\"");
            return;
        }

        var path = candidates[index];
        _dreamResourceManager.LookupResourceAsync(path,
            resourceId => _dreamResourceManager.LoadResourceAsync<DreamResource>(resourceId, resource => {
                if (generation != _generation)
                    return;

                try {
                    // FontResource only ever reads from a content root, so the DM
                    // resource's bytes are mounted into the VFS rather than written to
                    // the download cache, which lives outside it.
                    // One path per server: the resource cache keeps a font by its path
                    var fileName = new ResPath($"{generation}_{SanitizeFileName(family)}.ttf");
                    MapFontRoot.AddOrUpdateFile(fileName, resource.CopyData());
                    var mountPath = MapFontRootPath / fileName;
                    _fontFamilies[family] = _resourceCache.GetResource<FontResource>(mountPath);
                    // A family resolving mid-session invalidates every fallback font
                    // handed out while the lookup was in flight.
                    _fontCache.Clear();
                    DreamViewOverlay.RequestRedraw();
                } catch (Exception e) {
                    _fontFamilies[family] = null;
                    DreamViewOverlay.RequestRedraw();
                    Sawmill.Warning($"Failed to load maptext font \"{family}\" from {path}: {e.Message}");
                }

                FontFamilyDone();
            }),
            () => TryCandidate(family, candidates, index + 1, generation));
    }

    private static string SanitizeFileName(string name) {
        var buffer = new char[name.Length];
        for (var i = 0; i < name.Length; i++)
            buffer[i] = char.IsLetterOrDigit(name[i]) ? name[i] : '_';

        return new string(buffer);
    }

    private static Color? ParseColor(string value) {
        value = value.Trim();
        if (Color.TryFromName(value, out var color))
            return color;

        // RobustToolbox v288 changed TryFromHex to the bool/out-param form.
        return Color.TryFromHex(value, out var hexColor) ? hexColor : null;
    }

    /// <summary>
    /// font-family takes a comma-separated list of names, each optionally quoted.
    /// Only the first is used - there is no fallback chain to walk.
    /// </summary>
    private static string? ParseFontFamily(string value) {
        var first = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (first.Length == 0)
            return null;

        var name = first[0].Trim().Trim('\'', '"').Trim();
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>
    /// CSS font shorthand: [style] [weight] size[/line-height] family. A quoted family ends at its closing quote: /tg/
    /// writes "font:12pt 'TinyUnicode'text-align:right" (no ";") and BYOND uses TinyUnicode. Null if there is no size
    /// or no family.
    /// </summary>
    private static (int Size, string Family, bool Bold, bool Italic, float? LineHeight)? ParseFontShorthand(string value) {
        var rest = value.Trim();
        bool bold = false, italic = false;
        while (rest.Length > 0) {
            var end = rest.IndexOfAny(new[] { ' ', '\t' });
            var token = end < 0 ? rest : rest[..end];
            var after = end < 0 ? string.Empty : rest[end..].TrimStart();
            var lower = token.ToLowerInvariant();
            if (lower is "italic" or "oblique") {
                italic = true;
            } else if (lower is "bold" or "bolder" or "lighter" ||
                       (after.Length > 0 && int.TryParse(lower, NumberStyles.Integer, CultureInfo.InvariantCulture, out var weight) &&
                        weight % 100 == 0 && weight is >= 100 and <= 900)) {
                bold = ParseFontWeight(lower) ?? bold;
            } else if (lower is not ("normal" or "small-caps")) {
                var slash = token.IndexOf('/');
                var sizeText = slash < 0 ? token : token[..slash];
                if (ParseFontSize(sizeText) is not { } size)
                    return null;

                float? lineHeight = slash < 0 ? null : ParseLineHeight(token[(slash + 1)..]);
                string? family;
                if (after.Length > 0 && after[0] is '\'' or '"') {
                    var close = after.IndexOf(after[0], 1);
                    family = close < 0 ? after[1..] : after[1..close];
                } else {
                    family = ParseFontFamily(after);
                }

                family = family?.Trim();
                if (string.IsNullOrEmpty(family))
                    return null;
                return (size, family, bold, italic, lineHeight);
            }

            rest = after;
        }

        return null;
    }

    private static int? ParseFontSize(string value) {
        value = value.Trim().ToLowerInvariant();
        var isPixels = value.EndsWith("px");
        if (isPixels || value.EndsWith("pt"))
            value = value[..^2];

        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
            return null;

        // A bare number is points, same as the skin's own font-size param.
        return isPixels ? PixelsToPoints(result) : Math.Max(1, (int)MathF.Round(result));
    }

    /// <summary>
    /// line-height as a plain multiplier. A length is resolved against the size it was
    /// declared alongside, which is all SS13 ever uses it for.
    /// </summary>
    private static float? ParseLineHeight(string value) {
        value = value.Trim().ToLowerInvariant();
        if (value is "normal" or "")
            return 0f;

        if (value.EndsWith("%"))
            return float.TryParse(value[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)
                ? percent / 100f
                : null;

        if (value.EndsWith("px") || value.EndsWith("pt"))
            value = value[..^2];

        return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && result > 0
            ? result
            : null;
    }

    private static TextOutline? ParseTextOutline(string value) {
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return null;

        var sizePart = parts[0].ToLowerInvariant();
        if (sizePart.EndsWith("px"))
            sizePart = sizePart[..^2];

        if (!int.TryParse(sizePart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) || size <= 0)
            return null;

        var color = parts.Length > 1
            ? ParseColor(string.Join(' ', parts[1..])) ?? Color.Black
            : Color.Black;

        return new(color, size);
    }

    private (int, List<int>) ProcessWordWrap(FormattedMessage message, float maxSizeX) {
        // This method is gonna suck due to complexity.
        // Bear with me here.
        // I am so deeply sorry for the person adding stuff to this in the future.

        var lineBreaks = new List<int>();
        // The first line's height is whichever span actually draws it, so it is
        // discovered rather than assumed; subsequent lines are added as breaks land.
        float? firstLineHeight = null;
        var height = 0f;

        int? breakLine;
        var wordWrap = new WordWrap(maxSizeX);
        var context = CreateContext();

        // Go over every node.
        // Nodes can change the markup drawing context and return additional text.
        // It's also possible for nodes to return inline controls. They get treated as one large rune.
        foreach (var node in message) {
            var text = ProcessNode(node, context);

            if (!context.Drawing.Font.TryPeek(out var font))
                font = DefaultFont;

            // And go over every character.
            foreach (var rune in text.EnumerateRunes()) {
                firstLineHeight ??= LineHeightOf(font, context);

                if (ProcessRune(rune, out breakLine))
                    continue;

                // An icon is a letter of its word: no break next to it but at a space
                if (rune.Value == IconChar && context.Icon is { } icon) {
                    if (ProcessMetric(new CharMetrics(0, icon.Height, icon.Width, icon.Width, icon.Height), out breakLine))
                        return (TotalHeight(), lineBreaks);
                    continue;
                }

                // Uh just skip unknown characters I guess.
                if (!font.TryGetCharMetrics(rune, Scale, out var metrics))
                    continue;

                if (ProcessMetric(metrics, out breakLine))
                    return (TotalHeight(), lineBreaks);
            }
        }

        breakLine = wordWrap.FinalizeText();
        CheckLineBreak(breakLine);
        return (TotalHeight(), lineBreaks);

        int TotalHeight() =>
            (int)MathF.Ceiling(height + (firstLineHeight ?? DefaultFont.GetHeight(Scale)));

        bool ProcessRune(Rune rune, out int? outBreakLine) {
            wordWrap.NextRune(rune, out breakLine, out var breakNewLine, out var skip);
            CheckLineBreak(breakLine);
            CheckLineBreak(breakNewLine);
            outBreakLine = breakLine;
            return skip;
        }

        bool ProcessMetric(CharMetrics metrics, out int? outBreakLine) {
            wordWrap.NextMetrics(metrics, out breakLine, out var abort);
            CheckLineBreak(breakLine);
            outBreakLine = breakLine;
            return abort;
        }

        void CheckLineBreak(int? line) {
            if (line is { } l) {
                lineBreaks.Add(l);
                if (!context.Drawing.Font.TryPeek(out var font))
                    font = DefaultFont;

                height += LineHeightOf(font, context);
            }
        }
    }

    /// <summary>
    /// Helper utility struct for word-wrapping calculations.
    /// </summary>
    private struct WordWrap {
        private readonly float _maxSizeX;

        private float _maxUsedWidth;
        private Rune _lastRune;

        // Index we put into the LineBreaks list when a line break should occur.
        private int _breakIndexCounter;

        private int _nextBreakIndexCounter;

        // If the CURRENT processing word ends up too long, this is the index to put a line break.
        private (int index, float lineSize)? _wordStartBreakIndex;

        // Word size in pixels.
        private int _wordSizePixels;

        // The horizontal position of the text cursor.
        private int _posX;

        // If a word is larger than maxSizeX, we split it.
        // We need to keep track of some data to split it into two words.
        private (int breakIndex, int wordSizePixels)? _forceSplitData = null;

        public WordWrap(float maxSizeX) {
            this = default;
            _maxSizeX = maxSizeX;
            _lastRune = new Rune('A');
        }

        public void NextRune(Rune rune, out int? breakLine, out int? breakNewLine, out bool skip) {
            _breakIndexCounter = _nextBreakIndexCounter;
            _nextBreakIndexCounter += rune.Utf16SequenceLength;

            breakLine = null;
            breakNewLine = null;
            skip = false;

            if (IsWordBoundary(_lastRune, rune) || rune == new Rune('\n')) {
                // Word boundary means we know where the word ends.
                if (_posX > _maxSizeX && _lastRune != new Rune(' ')) {
                    DebugTools.Assert(_wordStartBreakIndex.HasValue,
                        "wordStartBreakIndex can only be null if the word begins at a new line, in which case this branch shouldn't be reached as the word would be split due to being longer than a single line.");
                    //Ensure the assert had a chance to run and then just return
                    if (!_wordStartBreakIndex.HasValue)
                        return;

                    // We ran into a word boundary and the word is too big to fit the previous line.
                    // So we insert the line break BEFORE the last word.
                    breakLine = _wordStartBreakIndex!.Value.index;
                    _maxUsedWidth = Math.Max(_maxUsedWidth, _wordStartBreakIndex.Value.lineSize);
                    _posX = _wordSizePixels;
                }

                // Start a new word since we hit a word boundary.
                //wordSize = 0;
                _wordSizePixels = 0;
                _wordStartBreakIndex = (_breakIndexCounter, _posX);
                _forceSplitData = null;

                // Just manually handle newlines.
                if (rune == new Rune('\n')) {
                    _maxUsedWidth = Math.Max(_maxUsedWidth, _posX);
                    _posX = 0;
                    _wordStartBreakIndex = null;
                    skip = true;
                    breakNewLine = _breakIndexCounter;
                }
            }

            _lastRune = rune;
        }

        public void NextMetrics(in CharMetrics metrics, out int? breakLine, out bool abort) {
            abort = false;
            breakLine = null;

            // Increase word size and such with the current character.
            var oldWordSizePixels = _wordSizePixels;
            _wordSizePixels += metrics.Advance;
            // TODO: Theoretically, does it make sense to break after the glyph's width instead of its advance?
            //   It might result in some more tight packing but I doubt it'd be noticeable.
            //   Also definitely even more complex to implement.
            _posX += metrics.Advance;

            if (_posX <= _maxSizeX)
                return;

            _forceSplitData ??= (_breakIndexCounter, oldWordSizePixels);

            // Oh hey we get to break a word that doesn't fit on a single line.
            if (_wordSizePixels > _maxSizeX) {
                var (breakIndex, splitWordSize) = _forceSplitData.Value;
                if (splitWordSize == 0) {
                    // Happens if there's literally not enough space for a single character so uh...
                    // Yeah just don't.
                    abort = true;
                    return;
                }

                // Reset forceSplitData so that we can split again if necessary.
                _forceSplitData = null;
                breakLine = breakIndex;
                _wordSizePixels -= splitWordSize;
                _wordStartBreakIndex = null;
                _maxUsedWidth = Math.Max(_maxUsedWidth, _maxSizeX);
                _posX = _wordSizePixels;
            }
        }

        public int? FinalizeText() {
            // This needs to happen because word wrapping doesn't get checked for the last word.
            if (_posX > _maxSizeX) {
                if (!_wordStartBreakIndex.HasValue) {
                    throw new Exception(
                        "wordStartBreakIndex can only be null if the word begins at a new line," +
                        "in which case this branch shouldn't be reached as" +
                        "the word would be split due to being longer than a single line.");
                }

                return _wordStartBreakIndex.Value.index;
            } else {
                return null;
            }
        }

        [Pure]
        private static bool IsWordBoundary(Rune a, Rune b) {
            return a == new Rune(' ') || b == new Rune(' ') || a == new Rune('-') || b == new Rune('-');
        }
    }
}
