using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Resources;
using OpenDreamShared.Dream;
using OpenDreamShared.Resources;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Png.Chunks;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Color = Robust.Shared.Maths.Color;
using ParsedDMIDescription = OpenDreamShared.Resources.DMIParser.ParsedDMIDescription;
using ParsedDMIState = OpenDreamShared.Resources.DMIParser.ParsedDMIState;
using ParsedDMIFrame = OpenDreamShared.Resources.DMIParser.ParsedDMIFrame;

namespace OpenDreamRuntime.Objects;

public sealed class DreamIcon(DreamManager dreamManager, DreamResourceManager resourceManager) {
    // Always encode the description in a zTXt chunk. Fastest level: the default one took most of the time of an icon
    // made at runtime (TGMC makes many for each equipped mob), for files a little smaller.
    private static readonly PngEncoder PngEncoder = new() { TextCompressionThreshold = 0, CompressionLevel = PngCompressionLevel.BestSpeed };

    // Atlas arrays are large: new ones go on the large object heap, and its collections were most of the time
    private static readonly ArrayPool<Rgba32> PixelArrayPool = ArrayPool<Rgba32>.Shared;

    // Under the large object heap limit (85,000 bytes)
    private const int ManagedImageMaxPixels = 20000;

    /// <summary>
    /// A new clear image. A small one uses a plain array: ImageSharp gives each of its own buffers an object with
    /// a finalizer, and the icons made at runtime are not disposed (RW: 800 MB of these in 25 s of init).
    /// A large one keeps ImageSharp's buffers, which are not on the managed heap.
    /// </summary>
    internal static Image<Rgba32> NewImage(int width, int height) {
        if (width * height > ManagedImageMaxPixels)
            return new Image<Rgba32>(width, height);

        return Image.WrapMemory<Rgba32>(new Rgba32[width * height].AsMemory(), width, height);
    }

    public int Width, Height;
    public readonly Dictionary<string, IconState> States = new();

    private IconResource? _cachedDMI;
    private IconResource? _cachedPixels;
    private IconResource? _cachedBlendSource;
    [ThreadStatic] private static Rgba32[]? _frameScratch;

    private int FrameCount => States.Values.Sum(state => state.Frames * DMIParser.GetExportedDirectionCount(state.Directions));

    /// <summary>
    /// A list of operations to be applied when generating the DMI, along with what frames to apply them on
    /// </summary>
    private readonly List<(int AppliedFrames, IDreamIconOperation Operation)> _operations = new();

    // Where this icon's states came from, as long as only new /icon(file) or Scale() were used
    private object? _origin;

    /// <summary>The part of a file used by new /icon(file, state, dir, frame). Null means all of them.</summary>
    private sealed record FileStates(IconResource File, string? State, AtomDirection? Dir, int? Frame);

    private sealed record ScaledIcon(IconRecipe From, int Width, int Height);

    /// <summary>
    /// What the icon is made of: its file and its operations. Equal recipes give equal pixels, so a made icon is
    /// found again with no work (tg makes the same husk icon for each limb). Null when not known.
    /// </summary>
    public IconRecipe? Recipe {
        get {
            if (_origin is not { } source)
                return null;

            var operations = new (int, object)[_operations.Count];
            for (int i = 0; i < operations.Length; i++) {
                if (_operations[i].Operation.Key is not { } key)
                    return null;
                operations[i] = (_operations[i].AppliedFrames, key);
            }

            return new IconRecipe(source, Width, Height, operations);
        }
    }

    /// <summary>A file's pixels come from its bytes, so the file is enough: no decoded image is kept for this</summary>
    public sealed class IconRecipe(object source, int width, int height, (int, object)[] operations) {
        private readonly int _hash = HashCode.Combine(source, width, height, operations.Length,
            operations.Length > 0 ? operations[^1].GetHashCode() : 0);

        public override int GetHashCode() => _hash;

        public override bool Equals(object? obj) {
            return obj is IconRecipe other && _hash == other._hash && source.Equals(other.Source) &&
                   width == other.Width && height == other.Height &&
                   operations.AsSpan().SequenceEqual(other.Operations);
        }

        private object Source => source;
        private int Width => width;
        private int Height => height;
        private (int, object)[] Operations => operations;
    }

    /// <summary>
    /// Represents one of the icon states an icon is made of.
    /// </summary>
    public sealed class IconState {
        public int Frames;
        public readonly Dictionary<AtomDirection, List<IconFrame>> Directions = new();

        public IconState Copy() {
            var copy = new IconState { Frames = Frames };

            copy.Directions.EnsureCapacity(Directions.Count);
            foreach (var pair in Directions) {
                copy.Directions.Add(pair.Key, pair.Value);
            }

            return copy;
        }
    }

    /// <summary>
    /// Represents one of the icon frames an icon is made of.<br/>
    /// Contains everything needed to create a new DMI in <see cref="DreamIcon.GenerateDMI()"/>
    /// </summary>
    public sealed class IconFrame {
        private Image<Rgba32>? _image;
        // A frame of a file's state: the file's pixels are decoded when first read, not when icon(file) is made.
        // tg makes many icons only to read their size (get_icon_dimensions) or to copy them (spritesheets).
        private IconResource? _source;
        private ParsedDMIFrame _dmiFrame;
        private LazyTransform? _lazy;

        public IconFrame(Image<Rgba32>? image, ParsedDMIFrame dmiFrame, int width, int height) {
            _image = image;
            _dmiFrame = dmiFrame;
            Width = width;
            Height = height;
        }

        public IconFrame(IconResource source, ParsedDMIFrame dmiFrame, int width, int height) {
            _source = source;
            _dmiFrame = dmiFrame;
            Width = width;
            Height = height;
        }

        /// <summary>A frame of a transformed state that is made the first time its pixels are read</summary>
        internal IconFrame(LazyTransform lazy, TimeSpan delay, int width, int height) {
            _lazy = lazy;
            _dmiFrame = new ParsedDMIFrame { Delay = delay };
            Width = width;
            Height = height;
        }

        /// <summary>
        /// The image this icon frame originally comes from<br/>
        /// Null if empty
        /// </summary>
        public Image<Rgba32>? Image {
            get {
                _lazy?.Run();
                return _image ?? _source?.Texture;
            }
        }

        /// <summary>What the pixels come from (the file or the image), with no decode: frames of one sheet share it</summary>
        public object? PixelSource {
            get {
                _lazy?.Run();
                return (object?)_source ?? _image;
            }
        }

        /// <summary>
        /// The DMI information about this icon frame
        /// </summary>
        public ParsedDMIFrame DMIFrame {
            get {
                _lazy?.Run();
                return _dmiFrame;
            }
        }

        /// <summary>The frame's delay. It does not make a lazy frame.</summary>
        public TimeSpan Delay => _dmiFrame.Delay;

        /// <summary>
        /// The size of the original icon frame
        /// </summary>
        public readonly int Width, Height;

        internal void SetMade(Image<Rgba32> image, int x, int y) {
            _image = image;
            _source = null;
            _dmiFrame = new ParsedDMIFrame { X = x, Y = y, Delay = _dmiFrame.Delay };
            _lazy = null;
        }
    }

    /// <summary>
    /// One state of an icon after Scale(), Crop() or another transform, made when its pixels are first read.
    /// BYOND also does the work only for what is read: RW scales item sheets of up to 300 states at init
    /// (an in-hand icon each), and reads one state of each.
    /// </summary>
    internal sealed class LazyTransform(DreamIcon source, string state, FrameTransform transform, int width, int height) {
        private DreamIcon? _source = source;
        public readonly List<(AtomDirection Dir, int Index, IconFrame Frame)> Frames = new();

        public void Run() {
            var source = _source;
            if (source == null)
                return;

            _source = null;
            // The old state's pixels go in a pooled array: no image and no resource for them
            var layout = source.GetAtlasLayout(state);
            int textureSpan = layout.Span;
            int textureSize = layout.Span * layout.ImageHeight;
            Rgba32[] texture = PixelArrayPool.Rent(textureSize);
            Array.Clear(texture, 0, textureSize);
            var generatedState = source.DrawStates(texture.AsSpan(0, textureSize), state, layout).States[state];

            int count = Frames.Count;
            int columns = Math.Max((int)Math.Ceiling(Math.Sqrt(count)), 1);
            int rows = Math.Max((int)Math.Ceiling(count / (double)columns), 1);
            int atlasSpan = columns * width;
            int atlasSize = atlasSpan * rows * height;
            var atlasImage = NewImage(atlasSpan, rows * height);
            Rgba32[]? rentedAtlas = null;
            Span<Rgba32> atlas;
            if (atlasImage.DangerousTryGetSinglePixelMemory(out var atlasMemory)) {
                atlas = atlasMemory.Span;
            } else {
                rentedAtlas = PixelArrayPool.Rent(atlasSize);
                atlas = rentedAtlas.AsSpan(0, atlasSize);
                atlas.Clear();
            }

            int sourceWidth = source.Width, sourceHeight = source.Height;
            Rgba32[] sourcePixels = PixelArrayPool.Rent(sourceWidth * sourceHeight);
            Rgba32[] target = PixelArrayPool.Rent(width * height);

            for (int slot = 0; slot < count; slot++) {
                var (dir, index, frame) = Frames[slot];
                var generatedFrame = generatedState.GetFrames(dir)[index];
                for (int row = 0; row < sourceHeight; row++) {
                    texture.AsSpan((generatedFrame.Y + row) * textureSpan + generatedFrame.X, sourceWidth)
                        .CopyTo(sourcePixels.AsSpan(row * sourceWidth, sourceWidth));
                }

                Array.Clear(target, 0, width * height);
                transform(sourcePixels, target);

                int x = slot % columns * width;
                int y = slot / columns * height;
                for (int row = 0; row < height; row++) {
                    target.AsSpan(row * width, width).CopyTo(atlas.Slice((y + row) * atlasSpan + x, width));
                }

                frame.SetMade(atlasImage, x, y);
            }

            if (rentedAtlas != null) {
                CopyIntoImage(atlasImage, rentedAtlas);
                PixelArrayPool.Return(rentedAtlas);
            }

            PixelArrayPool.Return(texture);
            PixelArrayPool.Return(sourcePixels);
            PixelArrayPool.Return(target);
        }
    }

    public void CopyFrom(DreamIcon other) {
        Width = other.Width;
        Height = other.Height;

        States.Clear();
        States.EnsureCapacity(other.States.Count);
        foreach (var pair in other.States) {
            States.Add(pair.Key, pair.Value.Copy());
        }

        _operations.Clear();
        _operations.EnsureCapacity(other._operations.Count);
        foreach (var operation in other._operations) {
            _operations.Add(operation);
        }

        _cachedDMI = other._cachedDMI;
        _cachedPixels = other._cachedPixels;
        _cachedBlendSource = other._cachedBlendSource;
        _origin = other._origin;
    }

    /// <summary>
    /// Generate a DMI using all the inserted icon states
    /// </summary>
    /// <remarks>The resulting DMI will be packed into a BYOND-style near-square atlas</remarks>
    /// <returns>The DreamResource containing the DMI and the ParsedDMIDescription used to construct it</returns>
    /// <exception cref="NotImplementedException">Using icon states of various sizes is unimplemented</exception>
    public IconResource GenerateDMI() {
        if (_cachedDMI != null)
            return _cachedDMI;

        var recipe = Recipe;
        if (recipe != null && resourceManager.TryGetIconByRecipe(recipe, out var made))
            return _cachedDMI = made;

        _cachedDMI = GenerateDMINew();
        if (recipe != null)
            resourceManager.AddIconRecipe(recipe, _cachedDMI);
        return _cachedDMI;
    }

    private IconResource GenerateDMINew() {
        var pixels = GeneratePixels();
        var dmiImage = pixels.Texture;
        var description = pixels.DMI.ExportAsText();
        // An icon made before with the same pixels has the same PNG: no need to make it again
        if (resourceManager.TryGetGeneratedIcon(dmiImage, description, out var pixelKey, out var known))
            return known;

        // Found by its pixels: the PNG is made when a client or a file first needs it (most are only shown)
        if (pixelKey != 0) {
            return resourceManager.CreateLazyIconResource(dmiImage, pixels.DMI, pixelKey, description,
                () => EncodePng(dmiImage, description));
        }

        return resourceManager.CreateIconResource(EncodePng(dmiImage, description), dmiImage, pixels.DMI, pixelKey, description);
    }

    private static byte[] EncodePng(Image<Rgba32> dmiImage, string description) {
        using var dmiImageStream = new MemoryStream();
        var pngMetadata = dmiImage.Metadata.GetPngMetadata();
        pngMetadata.TextData.Clear();
        pngMetadata.TextData.Add(new PngTextData("Description", description, string.Empty, string.Empty));

        dmiImage.SaveAsPng(dmiImageStream, PngEncoder);
        return dmiImageStream.ToArray();
    }

    /// <summary>
    /// The icon's atlas and description with no PNG and no resource: an icon that is only read by the server (a
    /// blend source, GetPixel(), a transform) is never sent, and the PNG was most of the cost.
    /// </summary>
    /// <returns>An unregistered resource: use only Texture and DMI</returns>
    public IconResource GeneratePixels() {
        if (_cachedPixels != null)
            return _cachedPixels;
        if (_cachedDMI != null)
            return _cachedDMI;

        _cachedPixels = BuildPixels(null);
        return _cachedPixels;
    }

    /// <summary>
    /// As <see cref="GeneratePixels"/> for a Blend() source, which reads only its default ("") state, else its first
    /// state. With more states only that one is drawn (TGMC blends icons of a 30 state file onto its mobs).
    /// </summary>
    public IconResource GenerateBlendSource() {
        if (_cachedPixels != null)
            return _cachedPixels;
        if (_cachedDMI != null)
            return _cachedDMI;
        if (_cachedBlendSource != null)
            return _cachedBlendSource;

        string? state = States.Count <= 1 ? null : States.ContainsKey(string.Empty) ? string.Empty : States.Keys.First();
        if (TryGetFrameView(state ?? States.Keys.FirstOrDefault(), out var view))
            return _cachedBlendSource = view;
        if (state == null)
            return GeneratePixels();

        return _cachedBlendSource = BuildPixels(state);
    }

    /// <summary>
    /// The frames of one state as they are, with no copy: when there are no operations and all its frames are
    /// whole frames of one image (a state of a file, or a transform's atlas). RW blends a mask
    /// icon(file, dir) for each in-hand icon, about 140,000 times at init: each made a new atlas.
    /// It has the same directions and frames as <see cref="BuildPixels"/> would give.
    /// </summary>
    private bool TryGetFrameView(string? stateName, [NotNullWhen(true)] out IconResource? view) {
        view = null;
        if (stateName == null || _operations.Count != 0 || !States.TryGetValue(stateName, out var iconState) ||
            iconState.Frames == 0)
            return false;

        int exportedDirectionCount = DMIParser.GetExportedDirectionCount(iconState.Directions);
        if (iconState.Directions.Count != exportedDirectionCount)
            return false; // BuildPixels gives blank frames for the missing dirs

        Image<Rgba32>? image = null;
        ParsedDMIState viewState = new(stateName) { Rewind = false };
        for (int directionIndex = 0; directionIndex < exportedDirectionCount; directionIndex++) {
            if (!iconState.Directions.TryGetValue(DMIParser.DMIFrameDirections[directionIndex], out var frames))
                return false;

            var viewFrames = new ParsedDMIFrame[frames.Count];
            for (int i = 0; i < frames.Count; i++) {
                var frame = frames[i];
                var frameImage = frame.Image;
                if (frameImage == null || frame.Width != Width || frame.Height != Height || (image != null && frameImage != image))
                    return false;

                image = frameImage;
                var dmiFrame = frame.DMIFrame;
                if (dmiFrame.X < 0 || dmiFrame.Y < 0 || dmiFrame.X + Width > image.Width || dmiFrame.Y + Height > image.Height)
                    return false;

                viewFrames[i] = dmiFrame;
            }

            viewState.Directions.Add(DMIParser.DMIFrameDirections[directionIndex], viewFrames);
        }

        if (image == null)
            return false;

        ParsedDMIDescription description = new() { Width = Width, Height = Height };
        description.States.Add(stateName, viewState);
        view = new IconResource(image, description);
        return true;
    }

    /// <param name="onlyState">Draw only this state. Its frames keep their place in the whole icon for operations.</param>
    private IconResource BuildPixels(string? onlyState) {
        var layout = GetAtlasLayout(onlyState);
        int span = layout.Span, imageHeight = layout.ImageHeight;
        // Draw in the image's own clear memory when it is one block: no array to clear two times and copy
        Image<Rgba32> dmiImage = NewImage(span, imageHeight);
        Rgba32[]? rented = null;
        Span<Rgba32> pixels;
        if (dmiImage.DangerousTryGetSinglePixelMemory(out var imageMemory)) {
            pixels = imageMemory.Span;
        } else {
            rented = PixelArrayPool.Rent(span * imageHeight);
            pixels = rented.AsSpan(0, span * imageHeight);
            pixels.Clear();
        }

        var newDescription = DrawStates(pixels, onlyState, layout);

        // Transparent pixels must stay (0,0,0,0). This used to write (192,192,192,0), and
        // blend operations that read RGB regardless of alpha (ICON_OR, ICON_ADD, ...) then
        // OR'd 0xC0 into every channel whenever a generated icon was used as a blend
        // source - washing composited icons out into pastel smears. Bubberstation's antag
        // preference previews were the visible casualty.
        if (rented != null) {
            CopyIntoImage(dmiImage, rented);
            PixelArrayPool.Return(rented);
        }

        return new IconResource(dmiImage, newDescription);
    }

    internal readonly record struct AtlasLayout(int FrameWidth, int FrameHeight, int Columns, int Span, int ImageHeight);

    /// <summary>The size of the atlas of the whole icon, or of one state</summary>
    private AtlasLayout GetAtlasLayout(string? onlyState) {
        if(Width == 0 && Height == 0)
           Width = Height = dreamManager.WorldInstance.IconSize;

        int frameCount = onlyState == null
            ? FrameCount
            : States[onlyState].Frames * DMIParser.GetExportedDirectionCount(States[onlyState].Directions);

        int frameWidth = Width, frameHeight = Height;
        if (frameCount == 0) { // No frames creates a blank world.icon_size square image
            frameWidth = dreamManager.WorldInstance.IconSize;
            frameHeight = dreamManager.WorldInstance.IconSize;
        }

        int frameColumns = Math.Max((int)Math.Ceiling(Math.Sqrt(frameCount)), 1);
        int frameRows = Math.Max((int)Math.Ceiling(frameCount / (double)frameColumns), 1);
        return new AtlasLayout(frameWidth, frameHeight, frameColumns, frameWidth * frameColumns, frameHeight * frameRows);
    }

    /// <summary>Draws the frames of the icon (or of one state) in clear atlas pixels and gives their description</summary>
    private ParsedDMIDescription DrawStates(Span<Rgba32> pixels, string? onlyState, AtlasLayout layout) {
        ParsedDMIDescription newDescription = new() {Width = layout.FrameWidth, Height = layout.FrameHeight};
        newDescription.States.EnsureCapacity(onlyState == null ? States.Count : 1);
        int frameColumns = layout.Columns, span = layout.Span;

        int currentFrame = 0; // Index in the whole icon, for operations
        int currentSlot = 0; // Index in this atlas
        foreach (var iconStatePair in States) {
            var iconState = iconStatePair.Value;
            int exportedDirectionCount = DMIParser.GetExportedDirectionCount(iconState.Directions);
            if (onlyState != null && iconStatePair.Key != onlyState) {
                currentFrame += iconState.Frames * exportedDirectionCount;
                continue;
            }

            ParsedDMIState newState = new(iconStatePair.Key) { Rewind = false };

            newDescription.States.Add(newState.Name, newState);

            for (int directionIndex = 0; directionIndex < exportedDirectionCount; directionIndex++) {
                AtomDirection direction = DMIParser.DMIFrameDirections[directionIndex];
                int firstFrame = currentFrame;
                int firstSlot = currentSlot;

                currentFrame += iconState.Frames;
                currentSlot += iconState.Frames;
                if (!iconState.Directions.TryGetValue(direction, out var frames)) {
                    // A dir with no frames is blank, not a fallback to south. Its atlas cells stay clear.
                    var other = iconState.Directions.Values.FirstOrDefault(f => f.Count > 0);
                    var blank = new ParsedDMIFrame[iconState.Frames];
                    for (int i = 0; i < blank.Length; i++) {
                        int atlasFrame = firstSlot + i;
                        blank[i] = new ParsedDMIFrame {
                            X = atlasFrame % frameColumns * Width, Y = atlasFrame / frameColumns * Height,
                            Delay = other != null && i < other.Count ? other[i].Delay : TimeSpan.FromMilliseconds(100)
                        };
                    }

                    newState.Directions.Add(direction, blank);
                    continue;
                }

                var newFrames = DrawFrames(pixels, firstFrame, firstSlot, frames, direction, span, frameColumns);
                newState.Directions.Add(direction, newFrames);
            }
        }

        return newDescription;
    }

    public void ApplyOperation(IDreamIconOperation operation) {
        operation.OnApply(this);

        // The operation gets applied to every current frame, but not any inserted after this
        _operations.Add( (FrameCount, operation) );
        _cachedDMI = null;
        _cachedPixels = null;
        _cachedBlendSource = null;
    }

    public void MutateFrames(Action<Image<Rgba32>> mutate) {
        int width = Width, height = Height;
        TransformFrames((source, target) => {
            source.AsSpan(0, width * height).CopyTo(target);
            using var frameImage = Image.WrapMemory<Rgba32>(target.AsMemory(0, width * height), width, height);
            mutate(frameImage);
        });
    }

    public void Crop(int x1, int y1, int x2, int y2) {
        int cropWidth = Math.Max(1, Math.Abs(x2 - x1) + 1);
        int cropHeight = Math.Max(1, Math.Abs(y2 - y1) + 1);
        int left = Math.Min(x1, x2) - 1;
        int bottom = Math.Min(y1, y2) - 1;
        int width = Width, height = Height;

        TransformFrames((source, target) => {
            for (int y = 0; y < cropHeight; y++) {
                int sourceY = height - 1 - (bottom + y);
                if (sourceY < 0 || sourceY >= height)
                    continue;

                for (int x = 0; x < cropWidth; x++) {
                    int sourceX = left + x;
                    if (sourceX >= 0 && sourceX < width)
                        target[(cropHeight - 1 - y) * cropWidth + x] = source[sourceY * width + sourceX];
                }
            }
        }, cropWidth, cropHeight);
    }

    /// <summary>
    /// Resizes every frame like BYOND: nearest pixel on an axis that grows,
    /// area average (alpha-weighted, truncated) on an axis that shrinks
    /// </summary>
    public void Scale(int width, int height) {
        if (width == Width && height == Height)
            return;

        var xTaps = GetScaleTaps(Width, width);
        var yTaps = GetScaleTaps(Height, height);
        var recipe = Recipe;

        int sourceSpan = Width;
        bool onlyGrows = width >= Width && height >= Height;
        TransformFrames((source, scaled) => {
            if (onlyGrows) {
                CopyNearestPixels(source, sourceSpan, scaled, width, xTaps, yTaps);
                return;
            }

            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    double r = 0, g = 0, b = 0, a = 0, total = 0;

                    foreach (var (sourceY, weightY) in yTaps[y]) {
                        foreach (var (sourceX, weightX) in xTaps[x]) {
                            double weight = weightX * weightY;
                            Rgba32 pixel = source[sourceY * sourceSpan + sourceX];
                            double alphaWeight = pixel.A * weight;

                            r += pixel.R * alphaWeight;
                            g += pixel.G * alphaWeight;
                            b += pixel.B * alphaWeight;
                            a += alphaWeight;
                            total += weight;
                        }
                    }

                    if (a <= 0)
                        continue;

                    scaled[y * width + x] = new Rgba32(TruncateChannel(r / a), TruncateChannel(g / a),
                        TruncateChannel(b / a), TruncateChannel(a / total));
                }
            }
        }, width, height);

        if (recipe != null)
            _origin = new ScaledIcon(recipe, width, height);
    }

    /// <summary>Scales up on both axes by repeating pixels</summary>
    private static void CopyNearestPixels(Rgba32[] source, int sourceSpan, Rgba32[] scaled, int width,
        (int Index, double Weight)[][] xTaps, (int Index, double Weight)[][] yTaps) {
        for (int y = 0; y < yTaps.Length; y++) {
            int sourceY = yTaps[y][0].Index;
            var row = scaled.AsSpan(y * width, width);
            if (y > 0 && yTaps[y - 1][0].Index == sourceY) {
                scaled.AsSpan((y - 1) * width, width).CopyTo(row);
                continue;
            }

            var sourceRow = source.AsSpan(sourceY * sourceSpan, sourceSpan);
            for (int x = 0; x < width; x++) {
                Rgba32 pixel = sourceRow[xTaps[x][0].Index];
                if (pixel.A != 0)
                    row[x] = pixel;
            }
        }
    }

    // The taps depend only on the two sizes, and games use few sizes. They are only read.
    [ThreadStatic] private static Dictionary<(int, int), (int Index, double Weight)[][]>? _scaleTaps;

    private static (int Index, double Weight)[][] GetScaleTaps(int sourceSize, int targetSize) {
        _scaleTaps ??= new();
        if (_scaleTaps.TryGetValue((sourceSize, targetSize), out var known))
            return known;

        var taps = MakeScaleTaps(sourceSize, targetSize);
        if (_scaleTaps.Count < 4096)
            _scaleTaps[(sourceSize, targetSize)] = taps;
        return taps;
    }

    private static (int Index, double Weight)[][] MakeScaleTaps(int sourceSize, int targetSize) {
        var taps = new (int, double)[targetSize][];

        if (targetSize >= sourceSize) {
            for (int i = 0; i < targetSize; i++)
                taps[i] = [((int)((long)i * sourceSize / targetSize), 1.0)];

            return taps;
        }

        double step = (double)sourceSize / targetSize;
        for (int i = 0; i < targetSize; i++) {
            double start = i * step, end = (i + 1) * step;
            List<(int, double)> list = new();

            for (int s = (int)start; s < end && s < sourceSize; s++) {
                double weight = Math.Min(end, s + 1) - Math.Max(start, s);
                if (weight > 0)
                    list.Add((s, weight));
            }

            taps[i] = list.ToArray();
        }

        return taps;
    }

    private static byte TruncateChannel(double value) {
        return (byte)Math.Clamp((int)(value + 1e-6), byte.MinValue, byte.MaxValue);
    }

    public void Shift(AtomDirection dir, int offset, bool wrap) {
        if (offset == 0)
            return;

        int width = Width, height = Height;
        TransformFrames((source, shifted) => {
            int dx = 0, dy = 0;

            if ((dir & AtomDirection.East) != 0)
                dx += offset;
            if ((dir & AtomDirection.West) != 0)
                dx -= offset;
            if ((dir & AtomDirection.North) != 0)
                dy -= offset;
            if ((dir & AtomDirection.South) != 0)
                dy += offset;

            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    int targetX = x + dx;
                    int targetY = y + dy;

                    if (wrap) {
                        targetX = Mod(targetX, width);
                        targetY = Mod(targetY, height);
                    } else if (targetX < 0 || targetX >= width || targetY < 0 || targetY >= height) {
                        continue;
                    }

                    shifted[targetY * width + targetX] = source[y * width + x];
                }
            }
        });
    }

    public void DrawBox(Rgba32 color, int x1, int y1, int x2, int y2) {
        int left = Math.Min(x1, x2) - 1;
        int right = Math.Max(x1, x2) - 1;
        int bottom = Math.Min(y1, y2) - 1;
        int top = Math.Max(y1, y2) - 1;

        MutateFrames(frameImage => {
            frameImage.ProcessPixelRows(accessor => {
                for (int y = bottom; y <= top; y++) {
                    int imageY = frameImage.Height - 1 - y;
                    if (imageY < 0 || imageY >= frameImage.Height)
                        continue;

                    var row = accessor.GetRowSpan(imageY);
                    for (int x = left; x <= right; x++) {
                        if (x >= 0 && x < frameImage.Width)
                            row[x] = color;
                    }
                }
            });
        });
    }

    public void SwapColor(Rgba32 oldColor, Rgba32 newColor) {
        MutateFrames(frameImage => {
            frameImage.ProcessPixelRows(accessor => {
                for (int y = 0; y < frameImage.Height; y++) {
                    var row = accessor.GetRowSpan(y);
                    for (int x = 0; x < frameImage.Width; x++) {
                        if (row[x].Equals(oldColor))
                            row[x] = newColor;
                    }
                }
            });
        });
    }

    public void SetIntensity(float r, float g, float b) {
        MutateFrames(frameImage => {
            frameImage.ProcessPixelRows(accessor => {
                for (int y = 0; y < frameImage.Height; y++) {
                    var row = accessor.GetRowSpan(y);
                    for (int x = 0; x < frameImage.Width; x++) {
                        ref Rgba32 pixel = ref row[x];
                        pixel.R = MultiplyChannel(pixel.R, r);
                        pixel.G = MultiplyChannel(pixel.G, g);
                        pixel.B = MultiplyChannel(pixel.B, b);
                    }
                }
            });
        });
    }

    public void MapColors(Dictionary<Rgba32, Rgba32> colorMap) {
        if (colorMap.Count == 0)
            return;

        MutateFrames(frameImage => {
            frameImage.ProcessPixelRows(accessor => {
                for (int y = 0; y < frameImage.Height; y++) {
                    var row = accessor.GetRowSpan(y);
                    for (int x = 0; x < frameImage.Width; x++) {
                        if (colorMap.TryGetValue(row[x], out var replacement))
                            row[x] = replacement;
                    }
                }
            });
        });
    }

    public DreamValue GetPixel(int x, int y, DreamValue stateArg, DreamValue dirArg, DreamValue frameArg) {
        if (x < 1 || y < 1)
            return DreamValue.Null;

        var resource = GeneratePixels();
        string? stateName = null;
        if (stateArg.TryGetValueAsString(out var state))
            stateName = state;

        AtomDirection dir = AtomDirection.South;
        if (dirArg.TryGetValueAsInteger(out var dirInt) && Enum.IsDefined((AtomDirection)dirInt))
            dir = (AtomDirection)dirInt;

        int frameIndex = 0;
        if (frameArg.TryGetValueAsInteger(out var frameInt) && frameInt > 0)
            frameIndex = frameInt - 1;

        var dmiState = resource.DMI.GetStateOrDefault(stateName);
        if (dmiState == null)
            return DreamValue.Null;

        var frames = dmiState.GetFrames(dir);
        if (frames.Length <= frameIndex)
            return DreamValue.Null;

        var frame = frames[frameIndex];
        int pixelX = frame.X + x - 1;
        int pixelY = frame.Y + Height - y;
        if (pixelX < 0 || pixelX >= resource.Texture.Width || pixelY < 0 || pixelY >= resource.Texture.Height)
            return DreamValue.Null;

        Rgba32 pixel = resource.Texture[pixelX, pixelY];
        if (pixel.A == 0)
            return DreamValue.Null;

        return new DreamValue(pixel.A == byte.MaxValue
            ? $"#{pixel.R:x2}{pixel.G:x2}{pixel.B:x2}"
            : $"#{pixel.R:x2}{pixel.G:x2}{pixel.B:x2}{pixel.A:x2}");
    }

    /// <summary>Makes one frame: source is the old frame (Width x Height), target the new one, clear. Rows go top down.</summary>
    internal delegate void FrameTransform(Rgba32[] source, Rgba32[] target);

    /// <summary>
    /// Transforms every frame. The work is done for each state when its pixels are first read (see
    /// <see cref="LazyTransform"/>): the old states and operations are kept in a copy of the icon for that.
    /// </summary>
    private void TransformFrames(FrameTransform transform, int? newWidth = null, int? newHeight = null) {
        int transformedWidth = newWidth ?? Width;
        int transformedHeight = newHeight ?? Height;
        if (Width == 0 && Height == 0)
            Width = Height = dreamManager.WorldInstance.IconSize;

        var source = new DreamIcon(dreamManager, resourceManager) { Width = Width, Height = Height };
        source._operations.AddRange(_operations);
        Dictionary<string, IconState> transformedStates = new(States.Count);

        foreach (var statePair in States) {
            source.States.Add(statePair.Key, statePair.Value);
            IconState transformedState = new() { Frames = statePair.Value.Frames };
            transformedStates.Add(statePair.Key, transformedState);
            var lazy = new LazyTransform(source, statePair.Key, transform, transformedWidth, transformedHeight);

            foreach (var directionPair in statePair.Value.Directions) {
                List<IconFrame> transformedFrames = new(directionPair.Value.Count);
                for (int i = 0; i < directionPair.Value.Count; i++) {
                    var frame = new IconFrame(lazy, directionPair.Value[i].Delay, transformedWidth, transformedHeight);
                    lazy.Frames.Add((directionPair.Key, i, frame));
                    transformedFrames.Add(frame);
                }

                transformedState.Directions.Add(directionPair.Key, transformedFrames);
            }
        }

        States.Clear();
        foreach (var statePair in transformedStates)
            States.Add(statePair.Key, statePair.Value);

        Width = transformedWidth;
        Height = transformedHeight;
        _operations.Clear();
        _origin = null;
        _cachedDMI = null;
        _cachedPixels = null;
        _cachedBlendSource = null;
    }

    /// <summary>Copies rows of pixels (the image's size, rows top down) into the image</summary>
    private static void CopyIntoImage(Image<Rgba32> image, Rgba32[] pixels) {
        if (image.DangerousTryGetSinglePixelMemory(out var memory)) {
            pixels.AsSpan(0, image.Width * image.Height).CopyTo(memory.Span);
            return;
        }

        image.ProcessPixelRows(accessor => {
            for (int row = 0; row < accessor.Height; row++)
                pixels.AsSpan(row * accessor.Width, accessor.Width).CopyTo(accessor.GetRowSpan(row));
        });
    }

    private static int Mod(int value, int divisor) {
        int result = value % divisor;
        return result < 0 ? result + divisor : result;
    }

    private static byte MultiplyChannel(byte channel, float multiplier) {
        return (byte)Math.Clamp(Math.Round(channel * multiplier), byte.MinValue, byte.MaxValue);
    }

    public void InsertStates(IconResource icon, DreamValue state, DreamValue dir, DreamValue frame,
        bool isConstructor = false, bool useDefaultStateAsSource = false) {
        bool copyingAllDirs = !dir.TryGetValueAsInteger(out var dirVal);
        bool copyingAllStates = !state.TryGetValueAsString(out var copyingState);
        // icon(file, state) with a state not in the file keeps every state (BYOND)
        if (isConstructor && !copyingAllStates && !icon.DMI.States.ContainsKey(copyingState!))
            copyingAllStates = true;
        bool copyingAllFrames = !frame.TryGetValueAsInteger(out var copyingFrame);
        // TODO: Copy movement states?

        AtomDirection copyingDirection = (AtomDirection) dirVal;
        if (!Enum.IsDefined(copyingDirection) || copyingDirection == AtomDirection.None) {
            copyingAllDirs = true;
        }

        // new /icon(file): the file and the operations after are all the icon is made of
        _origin = null;
        if (isConstructor && icon.Id >= 0 && States.Count == 0 && _operations.Count == 0 && Width == 0 && Height == 0) {
            _origin = new FileStates(icon, copyingAllStates ? null : copyingState,
                copyingAllDirs ? null : copyingDirection, copyingAllFrames ? null : copyingFrame);
        }

        // The size of every state will be resized to match the largest state
        Width = Math.Max(Width, icon.DMI.Width);
        Height = Math.Max(Height, icon.DMI.Height);

        if (copyingAllStates) {
            foreach (var copyStateName in icon.DMI.States.Keys) {
                InsertState(icon, copyStateName, copyStateName,
                    copyingAllDirs ? null : copyingDirection, copyingAllFrames ? null : copyingFrame,
                    forceSouth: isConstructor);
            }
        } else {
            var sourceState = copyingState!;
            if (useDefaultStateAsSource && !icon.DMI.States.ContainsKey(copyingState!)) {
                if (icon.DMI.States.ContainsKey(string.Empty)) {
                    sourceState = string.Empty;
                } else if (icon.DMI.States.Count == 1) {
                    sourceState = icon.DMI.States.Keys.Single();
                }
            }

            InsertState(icon, isConstructor ? string.Empty : copyingState!, sourceState,
                copyingAllDirs ? null : copyingDirection, copyingAllFrames ? null : copyingFrame,
                forceSouth: isConstructor);
        }
    }

    private void InsertState(IconResource icon, string stateName, string copyingState, AtomDirection? dir = null,
        int? frame = null, bool forceSouth = false) {
        ParsedDMIState? inserting = icon.DMI.GetStateOrDefault(copyingState);
        if (inserting == null)
            return;

        var insertingDirections = inserting.GetFrames(dir, frame - 1, asSouth: forceSouth);

        if (!States.TryGetValue(stateName, out var iconState)) {
            iconState = new IconState();
        }

        foreach (var insertingPair in insertingDirections) {
            if (insertingPair.Value.Length == 0)
                continue;

            List<IconFrame> iconFrames = new(insertingPair.Value.Length);

            foreach (var dmiFrame in insertingPair.Value) {
                iconFrames.Add(new IconFrame(icon, dmiFrame, icon.DMI.Width, icon.DMI.Height));
            }

            iconState.Directions[insertingPair.Key] = iconFrames;
            iconState.Frames = Math.Max(iconState.Frames, iconFrames.Count);
        }

        // Only add the state if it contains any frames
        if (!States.ContainsKey(stateName) && iconState.Frames > 0) {
            States.Add(stateName, iconState);
        }

        _cachedDMI = null;
        _cachedPixels = null;
        _cachedBlendSource = null;
    }

    private static void CopyRows(Image<Rgba32> image, Rgba32[] framePixels, int srcX, int srcTop, int dstTop, int copyWidth, int copyHeight, int width) {
        image.ProcessPixelRows(accessor => {
            for (int row = 0; row < copyHeight; row++) {
                var rowSpan = accessor.GetRowSpan(srcTop + row).Slice(srcX, copyWidth);

                rowSpan.CopyTo(framePixels.AsSpan((dstTop + row) * width, copyWidth));
            }
        });
    }

    private ParsedDMIFrame[] DrawFrames(Span<Rgba32> pixels, int firstFrameIndex, int firstSlot, List<IconFrame> frames, AtomDirection dir, int imageSpan, int frameColumns) {
        ParsedDMIFrame[] newFrames = new ParsedDMIFrame[frames.Count];

        // Operations work on one frame at a time, in frame coordinates (0,0 is the top left of the frame).
        // The scratch frame is kept: a new one for each state and direction was 120 arrays for one mob sheet.
        // It is only made larger: icons of 32 and 64 pixels one after the other made a new one each time.
        int frameSize = Width * Height;
        if (_frameScratch == null || _frameScratch.Length < frameSize)
            _frameScratch = new Rgba32[frameSize];
        Rgba32[] framePixels = _frameScratch;
        var frameBounds = UIBox2i.FromDimensions(0, 0, Width, Height);

        for (var frameIndex = 0; frameIndex < frames.Count; frameIndex++) {
            var frame = frames[frameIndex];
            int atlasFrame = firstSlot + frameIndex;
            int x = atlasFrame % frameColumns * Width;
            int y = atlasFrame / frameColumns * Height;

            newFrames[frameIndex] = new ParsedDMIFrame {X = x, Y = y, Delay = frame.Delay};
            // First: a lazy frame is made here, and that draws frames of another icon in the scratch
            Image<Rgba32>? image = frame.Image;

            // No operation on this frame: copy it straight into the atlas, which is clear
            if (_operations.Count == 0 || _operations[0].AppliedFrames <= firstFrameIndex + frameIndex) {
                if (image == null)
                    continue;
                if (image.DangerousTryGetSinglePixelMemory(out var direct)) {
                    int width = Math.Min(frame.Width, Width);
                    int height = Math.Min(frame.Height, Height);
                    int top = frame.DMIFrame.Y + frame.Height - height;
                    int left = frame.DMIFrame.X;
                    var source = direct.Span;
                    for (int row = 0; row < height; row++) {
                        source.Slice((top + row) * image.Width + left, width)
                            .CopyTo(pixels.Slice((y + Height - height + row) * imageSpan + x, width));
                    }

                    continue;
                }
            }

            if (image == null) {
                Array.Clear(framePixels, 0, frameSize);
            } else {
                // BYOND does not resize a frame of a different size.
                // It keeps the bottom left corner and clips what is outside.
                int srcX = frame.DMIFrame.X;
                int copyWidth = Math.Min(frame.Width, Width);
                int copyHeight = Math.Min(frame.Height, Height);
                int srcTop = frame.DMIFrame.Y + frame.Height - copyHeight;
                int dstTop = Height - copyHeight;
                // A frame that covers all of the scratch needs no clear
                if (copyWidth != Width || copyHeight != Height)
                    Array.Clear(framePixels, 0, frameSize);

                if (image.DangerousTryGetSinglePixelMemory(out var memory)) {
                    var source = memory.Span;
                    for (int row = 0; row < copyHeight; row++) {
                        source.Slice((srcTop + row) * image.Width + srcX, copyWidth)
                            .CopyTo(framePixels.AsSpan((dstTop + row) * Width, copyWidth));
                    }
                } else {
                    CopyRows(image, framePixels, srcX, srcTop, dstTop, copyWidth, copyHeight, Width);
                }
            }

            foreach (var operation in _operations) {
                if (operation.AppliedFrames <= firstFrameIndex + frameIndex)
                    break; // operation.AppliedFrames should be in ascending order; we can quit now

                operation.Operation.ApplyToFrame(framePixels, Width, frameIndex, dir, frameBounds);
            }

            for (int row = 0; row < Height; row++) {
                framePixels.AsSpan(row * Width, Width).CopyTo(pixels.Slice((y + row) * imageSpan + x, Width));
            }
        }

        return newFrames;
    }
}

public interface IDreamIconOperation {
    /// <summary>
    /// Called before icon operations are processed.
    /// </summary>
    /// <param name="icon">The icon that's being operated on.</param>
    public void OnApply(DreamIcon icon);

    /// <summary>
    /// For every frame, in every direction, do this.
    /// </summary>
    /// <param name="pixels">A span of every pixel in the image sequence.</param>
    /// <param name="imageSpan">The width of the entire image sequence, in pixels.</param>
    /// <param name="frame">The index of the current frame.</param>
    /// <param name="dir">The current direction of the frame.</param>
    /// <param name="bounds">The width and height of a given frame.</param>
    public void ApplyToFrame(Rgba32[] pixels, int imageSpan, int frame, AtomDirection dir, UIBox2i bounds);

    /// <summary>Equal for operations that give the same pixels (see <see cref="DreamIcon.Recipe"/>); null: unknown</summary>
    public object? Key => null;
}

public abstract class DreamIconOperationBlend : IDreamIconOperation {
    // With the same values as the ICON_* defines in DMStandard
    public enum BlendType {
        Add = 0,
        Subtract = 1,
        Multiply = 2,
        Overlay = 3,
        And = 4,
        Or = 5,
        Underlay = 6
    }

    private readonly BlendType _type;
    protected readonly int XOffset, YOffset;

    protected DreamIconOperationBlend(BlendType type, int xOffset, int yOffset) {
        _type = type;
        XOffset = xOffset;
        YOffset = yOffset;
    }

    public virtual void OnApply(DreamIcon icon) { }

    public virtual object? Key => null;

    protected BlendType Type => _type;

    public virtual void ApplyToFrame(Rgba32[] pixels, int imageSpan, int frame, AtomDirection dir, UIBox2i bounds) {
        throw new NotImplementedException();
    }

    /// <summary>n / 255 rounded to the nearest integer, for n >= 0. It is never a half, so it is the same as Math.Round().</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Div255(int n) => (n * 2 + 255) / 510;

    protected void BlendPixel(Rgba32[] pixels, int dstPixelPosition, Rgba32 src) {
        BlendPixel(ref pixels[dstPixelPosition], src);
    }

    protected void BlendPixel(ref Rgba32 pixel, Rgba32 src) {
        Rgba32 dst = pixel;

        switch (_type) {
            case BlendType.And: // Byond for reasons known only to God does And as a copy of Add.
            case BlendType.Add: {
                pixel.R = (byte)Math.Min(dst.R + src.R, byte.MaxValue);
                pixel.G = (byte)Math.Min(dst.G + src.G, byte.MaxValue);
                pixel.B = (byte)Math.Min(dst.B + src.B, byte.MaxValue);

                pixel.A = (byte)Div255(dst.A * src.A);
                break;
            }
            case BlendType.Subtract: {
                pixel.R = (byte)Math.Max(dst.R - src.R, byte.MinValue);
                pixel.G = (byte)Math.Max(dst.G - src.G, byte.MinValue);
                pixel.B = (byte)Math.Max(dst.B - src.B, byte.MinValue);

                pixel.A = (byte)Div255(dst.A * src.A);
                break;
            }

            case BlendType.Multiply: {
                pixel.R = (byte)Div255(dst.R * src.R); // It rounds!
                pixel.G = (byte)Div255(dst.G * src.G);
                pixel.B = (byte)Div255(dst.B * src.B);

                pixel.A = (byte)Div255(dst.A * src.A);
                break;
            }

            case BlendType.Overlay: {
                // When overlaying onto 0 alpha, don't multiply the RGB values by alpha.
                if (dst.A == 0) {
                    pixel = src;
                    break;
                }

                // dst + (src - dst) * a / 255, rounded
                pixel.R = (byte)Div255(dst.R * 255 + (src.R - dst.R) * src.A);
                pixel.G = (byte)Div255(dst.G * 255 + (src.G - dst.G) * src.A);
                pixel.B = (byte)Div255(dst.B * 255 + (src.B - dst.B) * src.A);

                pixel.A = (byte)Div255(255 * (dst.A + src.A) - dst.A * src.A);
                break;
            }
            case BlendType.Underlay: {
                // Opposite of overlay
                (dst, src) = (src, dst);
                goto case BlendType.Overlay;
            }
            case BlendType.Or: {
                // BYOND adds the colors where both pixels show, else it keeps the pixel that shows
                if (src.A == 0)
                    break;
                if (dst.A == 0) {
                    pixel = src;
                    break;
                }

                pixel.R = (byte)Math.Min(dst.R + src.R, byte.MaxValue);
                pixel.G = (byte)Math.Min(dst.G + src.G, byte.MaxValue);
                pixel.B = (byte)Math.Min(dst.B + src.B, byte.MaxValue);

                pixel.A = (byte)Div255(255 * (dst.A + src.A) - dst.A * src.A);
                break;
            }
            default:
                throw new NotImplementedException($"Blend type {_type} not implemented");
        }
    }
}

public sealed class DreamIconOperationBlendImage : DreamIconOperationBlend {
    private readonly Image<Rgba32> _blending;
    private readonly Memory<Rgba32> _blendingPixels;
    private readonly bool _singleBlock;
    private readonly ParsedDMIState? _blendingState;
    private readonly int _blendingWidth, _blendingHeight;

    public override object? Key { get; }

    public DreamIconOperationBlendImage(BlendType type, int xOffset, int yOffset, DreamValue blending) : base(type, xOffset, yOffset) {
        //TODO: Find a way to get rid of this!
        var resourceManager = IoCManager.Resolve<DreamResourceManager>();

        IconResource? blendingIcon;
        object? source;
        if (blending.TryGetValueAsDreamObject<DreamObjectIcon>(out var blendingObject)) {
            source = blendingObject.Icon.Recipe;
            blendingIcon = blendingObject.Icon.GenerateBlendSource(); // read here only: no PNG, no resource
        } else if (!resourceManager.TryLoadIcon(blending, out blendingIcon)) {
            throw new DMException($"Value {blending} is not a valid icon to blend");
        } else {
            source = blendingIcon;
        }

        _blending = blendingIcon.Texture;
        if (source != null)
            Key = (nameof(DreamIconOperationBlendImage), Type, XOffset, YOffset, source, source is IconResource ? _blending : null);
        // One block of pixels for row reads. An image in more blocks (a large file) is read a row at a time: a copy
        // of all of it for each blend was 5-11 MB and 1.5-11 ms for one 1100x1100 state (TGMC mob sheets)
        _singleBlock = _blending.DangerousTryGetSinglePixelMemory(out _blendingPixels);

        // The default ("") state when there is one, as BYOND
        _blendingState = blendingIcon.DMI.GetStateOrDefault(null) ?? blendingIcon.DMI.States.Values.FirstOrDefault();
        _blendingWidth = blendingIcon.DMI.Width;
        _blendingHeight = blendingIcon.DMI.Height;
    }

    public override void OnApply(DreamIcon icon) {
        if (_blendingState == null)
            return;

        // A state with fewer directions than the blend icon gets the missing directions.
        // As BYOND, a new direction is a copy of the state's south frames (T65: TGMC's 1-dir hair gradient
        // blended with 4-dir hair was empty on north, east and west).
        foreach (var state in icon.States.Values) {
            foreach (var dir in _blendingState.Directions.Keys) {
                if (state.Directions.ContainsKey(dir))
                    continue;

                if (!state.Directions.TryGetValue(AtomDirection.South, out var southFrames))
                    southFrames = state.Directions.Values.FirstOrDefault();

                List<DreamIcon.IconFrame> newFrames;
                if (southFrames != null) {
                    newFrames = new List<DreamIcon.IconFrame>(southFrames);
                } else {
                    newFrames = new List<DreamIcon.IconFrame>(state.Frames);
                    for (int i = 0; i < state.Frames; i++)
                        newFrames.Add(new((Image<Rgba32>?)null, new ParsedDMIFrame(), icon.Width, icon.Height));
                }

                state.Directions.Add(dir, newFrames);
            }
        }

        // TODO: We add frames too
    }

    public override void ApplyToFrame(Rgba32[] pixels, int imageSpan, int frame, AtomDirection dir, UIBox2i bounds) {
        if (_blendingState == null)
            return;

        // A blend icon with one dir or one frame applies to every dir or frame
        if (!_blendingState.Directions.TryGetValue(dir, out var blendingDirFrames) &&
            !_blendingState.Directions.TryGetValue(AtomDirection.South, out blendingDirFrames))
            return;
        if (blendingDirFrames.Length == 0)
            return;

        var blendingFrame = blendingDirFrames[Math.Min(frame, blendingDirFrames.Length - 1)];
        int blendWidth = Math.Min(_blendingWidth, _blending.Width - blendingFrame.X);
        int blendHeight = Math.Min(_blendingHeight, _blending.Height - blendingFrame.Y);
        if (blendWidth <= 0 || blendHeight <= 0)
            return;

        // x,y is where the bottom left pixel of the blend icon goes, 1,1 is the bottom left of this icon
        int left = bounds.Left + XOffset - 1;
        int top = bounds.Bottom - (YOffset - 1) - _blendingHeight;

        // The part of the blend frame that is inside this frame
        int y0 = Math.Max(0, bounds.Top - top), y1 = Math.Min(blendHeight, bounds.Bottom - top);
        int x0 = Math.Max(0, bounds.Left - left), x1 = Math.Min(blendWidth, bounds.Right - left);
        int width = x1 - x0;
        if (width <= 0)
            return;

        var source = _blendingPixels.Span;
        int sourceSpan = _blending.Width;
        for (int y = y0; y < y1; y++) {
            var srcRow = _singleBlock
                ? source.Slice((blendingFrame.Y + y) * sourceSpan + blendingFrame.X + x0, width)
                : _blending.DangerousGetPixelRowMemory(blendingFrame.Y + y).Span.Slice(blendingFrame.X + x0, width);
            var dstRow = pixels.AsSpan((top + y) * imageSpan + left + x0, width);
            for (int x = 0; x < width; x++)
                BlendPixel(ref dstRow[x], srcRow[x]);
        }
    }
}

public sealed class DreamIconOperationBlendColor(DreamIconOperationBlend.BlendType type, int xOffset, int yOffset, Color color) : DreamIconOperationBlend(type, xOffset, yOffset) {
    private readonly Rgba32 _color = new(color.RByte, color.GByte, color.BByte, color.AByte);

    public override object? Key => (nameof(DreamIconOperationBlendColor), Type, XOffset, YOffset, _color);

    public override void ApplyToFrame(Rgba32[] pixels, int imageSpan, int frame, AtomDirection dir, UIBox2i bounds) {
        // TODO: x & y offsets

        for (int y = bounds.Top; y < bounds.Bottom; y++) {
            var row = pixels.AsSpan(y * imageSpan + bounds.Left, bounds.Right - bounds.Left);
            for (int x = 0; x < row.Length; x++)
                BlendPixel(ref row[x], _color);
        }
    }
}

public sealed class DreamIconOperationDrawBox(Color rgb, Vector2i startPixel, Vector2i endPixel) : IDreamIconOperation {
    private readonly Rgba32 _color = new(rgb.RByte, rgb.GByte, rgb.BByte, rgb.AByte);
    private readonly Vector2i _bottomLeft = Vector2i.ComponentMin(startPixel, endPixel) - 1;
    private readonly Vector2i _topRight = Vector2i.ComponentMax(startPixel, endPixel);

    public void OnApply(DreamIcon icon) { }

    public void ApplyToFrame(Rgba32[] pixels, int imageSpan, int frame, AtomDirection dir, UIBox2i bounds) {
        // FIXME: This stuff can definitely be calculated once/ahead of time but we can't guarantee this in OnApply
        var left = Math.Max(_bottomLeft.X, bounds.Left);
        var top = Math.Max(bounds.Bottom - (_topRight.Y - bounds.Top), bounds.Top);
        var right = Math.Min(_topRight.X, bounds.Right);
        var bottom = Math.Min(bounds.Bottom - (_bottomLeft.Y - bounds.Top), bounds.Bottom);

        if (left > right || top > bottom)
            return; // The box is entirely outside this frame's bounds; nothing to draw

        var workingBounds = new UIBox2i(left, top, right, bottom);

        var endPosY = Math.Min(bounds.Bottom, workingBounds.Bottom);
        var endPosX = Math.Min(bounds.Right, workingBounds.Right);

        for (int y = workingBounds.Top; y < endPosY; y++) {
            for (int x = workingBounds.Left; x < endPosX; x++) {
                int dstPixelPosition = (y * imageSpan) + x;

                pixels[dstPixelPosition].FromRgba32(_color);
            }
        }
    }
}

public sealed class DreamIconOperationFlip(bool flipVertical, bool flipHorizontal) : IDreamIconOperation {
    public void OnApply(DreamIcon icon) { }

    public void ApplyToFrame(Rgba32[] pixels, int imageSpan, int frame, AtomDirection dir, UIBox2i bounds) {
        //copy step
        Rgba32[] referencePixels = new Rgba32[bounds.Width * bounds.Height];
        int i = 0;
        for (int y = bounds.Top; y < bounds.Bottom; y++) {
            for (int x = bounds.Left; x < bounds.Right; x++) {
                int dstPixelPosition = (y * imageSpan) + x;

                referencePixels[i++] = pixels[dstPixelPosition];
            }
        }

        // flip step
        for (int y = bounds.Top; y < bounds.Bottom; y++) {
            var relativeY = y - bounds.Top;
            int verticalIndex = !flipVertical ? relativeY : (bounds.Height - 1) - relativeY;

            for (int x = bounds.Left; x < bounds.Right; x++) {
                var relativeX = x - bounds.Left;
                int horizontalIndex = !flipHorizontal ? relativeX : (bounds.Width - 1) - relativeX;

                int dstPixelPosition = (y * imageSpan) + x;
                int refPixelPosition = verticalIndex * bounds.Width + horizontalIndex;
                pixels[dstPixelPosition] = referencePixels[refPixelPosition];
            }
        }
    }
}

/// <summary>
/// Flip across a diagonal of a square frame.
/// NORTHEAST and SOUTHWEST use the top-left to bottom-right line, NORTHWEST and SOUTHEAST the other line.
/// </summary>
public sealed class DreamIconOperationFlipDiagonal(bool northEast) : IDreamIconOperation {
    public void OnApply(DreamIcon icon) { }

    public void ApplyToFrame(Rgba32[] pixels, int imageSpan, int frame, AtomDirection dir, UIBox2i bounds) {
        int size = Math.Min(bounds.Width, bounds.Height);
        var copy = new Rgba32[size * size];
        for (int y = 0; y < size; y++) {
            for (int x = 0; x < size; x++) {
                copy[y * size + x] = pixels[(bounds.Top + y) * imageSpan + bounds.Left + x];
            }
        }

        for (int y = 0; y < size; y++) {
            for (int x = 0; x < size; x++) {
                int sourceIndex = northEast
                    ? x * size + y
                    : (size - 1 - x) * size + (size - 1 - y);

                pixels[(bounds.Top + y) * imageSpan + bounds.Left + x] = copy[sourceIndex];
            }
        }
    }
}

public sealed class DreamIconOperationMapColors(Matrix4x4 colorMatrix, Vector4 vec0, bool calculateTransparency) : IDreamIconOperation {
    private readonly Vector4 _maxBytes = new(byte.MaxValue);
    private readonly Vector4 _vecR = colorMatrix[0];
    private readonly Vector4 _vecG = colorMatrix[1];
    private readonly Vector4 _vecB = colorMatrix[2];
    private readonly Vector4 _vecA = colorMatrix[3];

    private static Vector4 GenerateColor(Vector4 vec, byte strength) => vec * strength / byte.MaxValue;

    public object? Key => (nameof(DreamIconOperationMapColors), colorMatrix, vec0, calculateTransparency);

    public void OnApply(DreamIcon icon) { }

    public void ApplyToFrame(Rgba32[] pixels, int imageSpan, int frame, AtomDirection dir, UIBox2i bounds) {
        for (int y = bounds.Top; y < bounds.Bottom; y++) {
            for (int x = bounds.Left; x < bounds.Right; x++) {
                int dstPixelPosition = (y * imageSpan) + x;
                var pixelData = pixels[dstPixelPosition];

                Vector4 finalVec = new(0);

                finalVec += GenerateColor(_vecR, pixelData.R);
                finalVec += GenerateColor(_vecG, pixelData.G);
                finalVec += GenerateColor(_vecB, pixelData.B);
                finalVec += GenerateColor(_vecA, pixelData.A);
                finalVec += vec0;

                // Noting that MapColors preserves pixel color even if the pixel becomes transparent (this is probably a BYOND bug)
                Rgba32 finalPixel = new(Vector4.Clamp(finalVec, Vector4.Zero, _maxBytes));
                if(!calculateTransparency)
                    finalPixel.A = pixelData.A;

                pixels[dstPixelPosition] = finalPixel;
            }
        }
    }
}

public sealed class DreamIconOperationSetIntensity(float intensityR, float intensityG, float intensityB) : IDreamIconOperation {
    public object? Key => (nameof(DreamIconOperationSetIntensity), intensityR, intensityG, intensityB);

    public void OnApply(DreamIcon icon) { }

    public void ApplyToFrame(Rgba32[] pixels, int imageSpan, int frame, AtomDirection dir, UIBox2i bounds) {
        for (int y = bounds.Top; y < bounds.Bottom; y++) {
            for (int x = bounds.Left; x < bounds.Right; x++) {
                int dstPixelPosition = (y * imageSpan) + x;

                // Assumes that RGB are positive floats
                ref var pixelData = ref pixels[dstPixelPosition];
                pixelData.R = (byte)Math.Min(MathF.Round(pixelData.R * intensityR), byte.MaxValue);
                pixelData.G = (byte)Math.Min(MathF.Round(pixelData.G * intensityG), byte.MaxValue);
                pixelData.B = (byte)Math.Min(MathF.Round(pixelData.B * intensityB), byte.MaxValue);
            }
        }
    }
}

public sealed class DreamIconOperationShift(Vector2i shift, bool wrap) : IDreamIconOperation {
    public void OnApply(DreamIcon icon) { }

    public void ApplyToFrame(Rgba32[] pixels, int imageSpan, int frame, AtomDirection dir, UIBox2i bounds) {
        //copy step
        Rgba32[] referencePixels = new Rgba32[bounds.Width * bounds.Height];
        int i = 0;
        for (int y = bounds.Top; y < bounds.Bottom; y++) {
            for (int x = bounds.Left; x < bounds.Right; x++) {
                int dstPixelPosition = (y * imageSpan) + x;

                referencePixels[i++] = pixels[dstPixelPosition];
            }
        }

        // shift step
        int shiftY = wrap ? shift.Y % bounds.Height : Math.Clamp(shift.Y, -bounds.Height, bounds.Height);
        int shiftX = wrap ? shift.X % bounds.Width : Math.Clamp(shift.X, -bounds.Width, bounds.Width);

        for (int y = bounds.Top; y < bounds.Bottom; y++) {
            bool wrappingY = false;
            var relativeY = y - bounds.Top + shiftY; // this one is backwards because icons are top to bottom in RT
            if(relativeY < bounds.Top) {
                relativeY += bounds.Height;
                wrappingY = true;
            } else if (relativeY >= bounds.Bottom) {
                relativeY -= bounds.Height;
                wrappingY = true;
            }

            for (int x = bounds.Left; x < bounds.Right; x++) {
                bool wrappingX = false;
                var relativeX = x - bounds.Left - shiftX;
                if(relativeX < bounds.Left) {
                    relativeX += bounds.Width;
                    wrappingX = true;
                } else if (relativeX >= bounds.Right) {
                    relativeX -= bounds.Width;
                    wrappingX = true;
                }

                Rgba32 pickedColor;

                if(!wrap && (wrappingY || wrappingX)) {
                    pickedColor = default; // transparent
                } else {
                    int refPixelPosition = relativeY * bounds.Width + relativeX;
                    pickedColor = referencePixels[refPixelPosition];
                }

                int dstPixelPosition = (y * imageSpan) + x;
                pixels[dstPixelPosition] = pickedColor;
            }
        }
    }
}

public sealed class DreamIconOperationSwapColor(Color oldColor, Color newColor, bool considerAlpha) : IDreamIconOperation {
    private readonly bool _onlyTransparency = oldColor.A <= 0;
    private readonly Rgba32 _searchValue = new(oldColor.RByte, oldColor.GByte, oldColor.BByte, oldColor.AByte);
    private readonly Rgba32 _replaceValue = newColor.A > 0 ? new(newColor.RByte, newColor.GByte, newColor.BByte, newColor.AByte) : default;

    public void OnApply(DreamIcon icon) { }

    public void ApplyToFrame(Rgba32[] pixels, int imageSpan, int frame, AtomDirection dir, UIBox2i bounds) {
        for (int y = bounds.Top; y < bounds.Bottom; y++) {
            for (int x = bounds.Left; x < bounds.Right; x++) {
                int dstPixelPosition = (y * imageSpan) + x;
                ref var pixelData = ref pixels[dstPixelPosition];

                if(_onlyTransparency) {
                    if(pixelData.A != 0)
                        continue;
                } else if(pixelData.Rgb != _searchValue.Rgb || (considerAlpha && pixelData.A != _searchValue.A))
                    continue;

                pixelData.R = _replaceValue.R;
                pixelData.G = _replaceValue.G;
                pixelData.B = _replaceValue.B;
                if(considerAlpha || _replaceValue.A == 0) {
                    pixelData.A = _replaceValue.A;
                }
            }
        }
    }
}

/// <summary>
/// Turns each frame clockwise around its centre. The size stays the same.
/// Angles that are not a multiple of 90 use the nearest pixel; corners become transparent.
/// </summary>
public sealed class DreamIconOperationTurn(float angle) : IDreamIconOperation {
    private double _degrees;

    public void OnApply(DreamIcon icon) {
        // BYOND uses whole degrees: 89.5 and 90.4 both give a 90 degree turn
        _degrees = double.IsFinite(angle) ? Math.Round(angle % 360, MidpointRounding.AwayFromZero) : double.NaN;
        if (_degrees < 0)
            _degrees += 360;
    }

    public void ApplyToFrame(Rgba32[] pixels, int imageSpan, int frame, AtomDirection dir, UIBox2i bounds) {
        int width = bounds.Width, height = bounds.Height;
        var copy = new Rgba32[width * height];
        for (int y = 0; y < height; y++) {
            for (int x = 0; x < width; x++) {
                copy[y * width + x] = pixels[(bounds.Top + y) * imageSpan + bounds.Left + x];
            }
        }

        // NaN and infinity clear the icon, as in BYOND
        int quarterTurns = (_degrees % 90 == 0) ? (int)(_degrees / 90) % 4 : -1;
        double radians = _degrees * Math.PI / 180;
        double cos = Math.Cos(radians), sin = Math.Sin(radians);
        double centerX = width / 2.0, centerY = height / 2.0;

        for (int y = 0; y < height; y++) {
            for (int x = 0; x < width; x++) {
                int sourceX, sourceY;

                switch (quarterTurns) {
                    case 0: sourceX = x; sourceY = y; break;
                    case 1: sourceX = y; sourceY = width - 1 - x; break;
                    case 2: sourceX = width - 1 - x; sourceY = height - 1 - y; break;
                    case 3: sourceX = height - 1 - y; sourceY = x; break;
                    default: {
                        if (double.IsNaN(_degrees)) {
                            sourceX = sourceY = -1;
                            break;
                        }

                        // Inverse turn of the pixel centre, then take the nearest source pixel
                        double offsetX = x + 0.5 - centerX, offsetY = y + 0.5 - centerY;
                        sourceX = (int)Math.Floor(cos * offsetX + sin * offsetY + centerX);
                        sourceY = (int)Math.Floor(-sin * offsetX + cos * offsetY + centerY);
                        break;
                    }
                }

                Rgba32 value = default;
                if (sourceX >= 0 && sourceX < width && sourceY >= 0 && sourceY < height)
                    value = copy[sourceY * width + sourceX];

                pixels[(bounds.Top + y) * imageSpan + bounds.Left + x] = value;
            }
        }
    }
}
