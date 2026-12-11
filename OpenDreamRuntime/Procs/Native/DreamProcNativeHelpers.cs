using OpenDreamRuntime.Objects;
using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using System.Linq;
using System.Text.RegularExpressions;
using OpenDreamRuntime.Objects.Types;
using System.Globalization;
using System.Text;
using System.Threading;
using OpenDreamRuntime.Map;

namespace OpenDreamRuntime.Procs.Native;

/// <summary>
/// A container of procs that act as helpers for a few native procs.
/// </summary>
internal static partial class DreamProcNativeHelpers {
    private static readonly char[] RadixArray = [
        '0', '1', '2', '3', '4', '5', '6', '7',
        '8', '9', 'a', 'b', 'c', 'd', 'e', 'f',
        'g', 'h', 'i', 'j', 'k', 'l', 'm', 'n',
        'o', 'p', 'q', 'r', 's', 't', 'u', 'v',
        'w', 'x', 'y', 'z'
    ];

    private static readonly AtomDirection[] AtomDirs = [
        AtomDirection.North, AtomDirection.South, AtomDirection.East, AtomDirection.West, AtomDirection.Northeast,
        AtomDirection.Northwest, AtomDirection.Southeast, AtomDirection.Southwest
    ];

    /// <summary>
    /// This is a helper proc for oview, view, orange, and range to do their strange iteration with.<br/>
    /// BYOND has a very strange, kinda-spiralling iteration pattern for the above procs, <br/>
    /// pretty much like this: <br/>
    /// 13 15 17 19 24 <br/>
    /// 12 03 05 08 23 <br/>
    /// 11 02 00 07 22 <br/>
    /// 10 01 04 06 21 <br/>
    /// 09 14 16 18 20 <br/>
    /// <br/>
    /// This helper attempts to mimic this iteration pattern.
    /// NOTE: THIS DOES NOT ITERATE OVER THE CENTRE. THAT'S THE PROC'S JOB.
    /// </summary>
    /// <remarks>
    /// This proc tries to handle the rectangular case, but I am not totally confident that it's up to parity.
    /// </remarks>
    /// <returns>Turfs, in the correct, parity order for the above procs.</returns>
    public static IEnumerable<DreamObjectTurf> MakeViewSpiral(DreamObjectAtom center, ViewRange distance) {
        var mapMgr = IoCManager.Resolve<IDreamMapManager>();
        var atomMgr = IoCManager.Resolve<AtomManager>();
        var centerPos = atomMgr.GetAtomPosition(center);

        int widthRange = (distance.Width - 1) >> 1; // TODO: Make rectangles work.
        int heightRange = (distance.Height - 1) >> 1;
        int donutCount = Math.Max(widthRange, heightRange);
        for(int d = 1; d <= donutCount; d++) { // for each donut
            int sideLength = d + d + 1;
            //The left column
            {
                int leftColumnX = centerPos.X - d;
                int startingLeftColumnY = centerPos.Y - d;
                for (int i = 0; i < sideLength; ++i) {
                    if (mapMgr.TryGetTurfAt((leftColumnX, startingLeftColumnY + i), centerPos.Z, out var turf)) {
                        yield return turf;
                    }
                }
            }
            //The criss-cross-apple-sauce
            {
                int crissCrossLength = sideLength - 2;
                int startingCrossX = centerPos.X - d + 1;
                for(int i = 0; i < crissCrossLength; ++i) {
                    //the criss
                    if (mapMgr.TryGetTurfAt((startingCrossX+i, centerPos.Y - d), centerPos.Z, out var crissTurf)) {
                        yield return crissTurf;
                    }
                    //the cross
                    if (mapMgr.TryGetTurfAt((startingCrossX + i, centerPos.Y + d), centerPos.Z, out var crossTurf)) {
                        yield return crossTurf;
                    }
                }
            }
            //The right column
            {
                int rightColumnX = centerPos.X + d;
                int startingRightColumnY = centerPos.Y - d;
                for (int i = 0; i < sideLength; ++i) {
                    if (mapMgr.TryGetTurfAt((rightColumnX, startingRightColumnY + i), centerPos.Z, out var turf)) {
                        yield return turf;
                    }
                }
            }
        }
    }

    /// <summary>
    /// A variation of <see cref="MakeViewSpiral(OpenDreamRuntime.Objects.Types.DreamObjectAtom,OpenDreamShared.Dream.ViewRange)"/>
    /// that works on the view algorithm's collection of tiles
    /// </summary>
    public static IEnumerable<ViewAlgorithm.Tile?> MakeViewSpiral(ViewAlgorithm.Tile?[,] tiles, bool includeCenter) {
        var width = tiles.GetLength(0);
        var height = tiles.GetLength(1);
        var centerPos = (X: width / 2, Y: height / 2);

        if (includeCenter)
            yield return tiles[centerPos.X, centerPos.Y];

        int widthRange = (width - 1) >> 1; // TODO: Make rectangles work.
        int heightRange = (height - 1) >> 1;
        int donutCount = Math.Max(widthRange, heightRange);
        for(int d = 1; d <= donutCount; d++) { // for each donut
            int sideLength = d + d + 1;

            //The left column
            int leftColumnX = centerPos.X - d;
            int startingLeftColumnY = centerPos.Y - d;
            for (int i = 0; i < sideLength; ++i) {
                var y = startingLeftColumnY + i;
                if (leftColumnX >= 0 && leftColumnX < width && y >= 0 && y < height)
                    yield return tiles[leftColumnX, y];
            }

            //The criss-cross-apple-sauce
            int crissCrossLength = sideLength - 2;
            int startingCrossX = centerPos.X - d + 1;
            for(int i = 0; i < crissCrossLength; ++i) {
                //the criss
                var x = startingCrossX + i;
                var crissY = centerPos.Y - d;
                if (x >= 0 && x < width && crissY >= 0 && crissY < height)
                    yield return tiles[x, crissY];

                //the cross
                var crossY = centerPos.Y + d;
                if (x >= 0 && x < width && crossY >= 0 && crossY < height)
                    yield return tiles[x, crossY];
            }

            //The right column
            int rightColumnX = centerPos.X + d;
            int startingRightColumnY = centerPos.Y - d;
            for (int i = 0; i < sideLength; ++i) {
                var y = startingRightColumnY + i;
                if (rightColumnX >= 0 && rightColumnX < width && y >= 0 && y < height)
                    yield return tiles[rightColumnX, y];
            }
        }
    }

    /// <summary>
    /// Resolves the arguments of view, oview, orange, and range procs, <br/>
    /// Since it's rather convoluted for a few reasons.
    /// </summary>
    /// <remarks>
    /// Arguments are optional and can be passed in any order.
    /// If a range argument is passed, like "11x4", then THAT is what we have to deal with.
    /// </remarks>
    /// <returns>The center (which may not be the turf), the distance along the x-axis, and the distance along the y-axis to iterate.</returns>
    public static (DreamObjectAtom?, ViewRange) ResolveViewArguments(DreamManager dreamMan, DreamObjectAtom? usr, ReadOnlySpan<DreamValue> arguments) {
        return ResolveViewArguments(dreamMan, usr, arguments, out _);
    }

    /// <param name="client">A client given as the center. The center is then its eye (its mob when no eye).</param>
    public static (DreamObjectAtom?, ViewRange) ResolveViewArguments(DreamManager dreamMan, DreamObjectAtom? usr,
        ReadOnlySpan<DreamValue> arguments, out DreamObjectClient? client) {
        ViewRange range = dreamMan.WorldInstance.DefaultView;
        client = null;

        if(arguments.Length == 0) {
            return (usr, range);
        }

        DreamObjectAtom? center = usr;

        foreach (var arg in arguments) {
            if(arg.TryGetValueAsDreamObject<DreamObjectAtom>(out var centerObject)) {
                center = centerObject;
                client = null;
            } else if (arg.TryGetValueAsDreamObject<DreamObjectClient>(out var clientObject) && clientObject != null) {
                client = clientObject;
                center = clientObject.Connection.Eye ?? clientObject.Connection.Mob;
            } else if(arg.TryGetValueAsInteger(out int distValue)) {
                range = new ViewRange(distValue);
            } else if (arg.TryGetValueAsString(out var distString)) {
                range = new ViewRange(distString);
            } else if (!arg.IsNull) { // null range arg is handled by DefaultView above
                throw new DMException($"Invalid argument: {arg}");
            }
        }

        return (center, range);
    }

    public static ViewAlgorithm.Tile?[,] CollectViewData(AtomManager atomManager, IDreamMapManager mapManager, (int X, int Y, int Z) eyePos, ViewRange range) {
        var tiles = new ViewAlgorithm.Tile?[range.Width, range.Height];

        for (int viewX = 0; viewX < range.Width; viewX++) {
            for (int viewY = 0; viewY < range.Height; viewY++) {
                int deltaX = -(range.Width / 2) + viewX;
                int deltaY = -(range.Height / 2) + viewY;

                if (!mapManager.TryGetCellAt((eyePos.X + deltaX, eyePos.Y + deltaY), eyePos.Z, out var cell))
                    continue;

                var appearance = atomManager.MustGetAppearance(cell.Turf);
                var tile = new ViewAlgorithm.Tile() {
                    Opaque = appearance?.Opacity ?? false,
                    Luminosity = 0,
                    DeltaX = deltaX,
                    DeltaY = deltaY
                };

                foreach (var movable in cell.Movables) {
                    appearance = atomManager.MustGetAppearance(movable);

                    tile.Opaque |= appearance?.Opacity ?? false;
                }

                tiles[viewX, viewY] = tile;
            }
        }

        return tiles;
    }

    /// <summary>
    /// Tiles and cells for one view() call. view() uses them again on the next call, so it does not make new tiles each time.
    /// </summary>
    public sealed class ViewBuffer(int width, int height) {
        public readonly int Width = width, Height = height;

        /// <summary>The tiles for the view algorithm. Null where there is no cell.</summary>
        public readonly ViewAlgorithm.Tile?[,] Tiles = new ViewAlgorithm.Tile?[width, height];

        /// <summary>The cell of each tile, so the caller does not find it again</summary>
        public readonly IDreamMapManager.Cell?[,] Cells = new IDreamMapManager.Cell?[width, height];

        public readonly ViewAlgorithm.Tile[,] TileObjects = new ViewAlgorithm.Tile[width, height];
    }

    // Larger buffers are not kept
    private const int MaxKeptViewBufferTiles = 4096;
    private static ViewBuffer? _keptViewBuffer;
    // One kept square buffer for each width, because MobSeesPosition uses many sizes
    private static readonly ViewBuffer?[] KeptSquareBuffers = new ViewBuffer?[65];

    public static ViewBuffer RentViewBuffer(int width, int height) {
        // Exchange, so that a second user at the same time gets a new buffer
        var buffer = width == height && width < KeptSquareBuffers.Length
            ? Interlocked.Exchange(ref KeptSquareBuffers[width], null)
            : Interlocked.Exchange(ref _keptViewBuffer, null);
        if (buffer == null || buffer.Width != width || buffer.Height != height)
            buffer = new ViewBuffer(width, height);
        return buffer;
    }

    public static void ReturnViewBuffer(ViewBuffer buffer) {
        if (buffer.Width == buffer.Height && buffer.Width < KeptSquareBuffers.Length)
            KeptSquareBuffers[buffer.Width] = buffer;
        else if (buffer.Width * buffer.Height <= MaxKeptViewBufferTiles)
            _keptViewBuffer = buffer;
    }

    /// <summary>
    /// Same as the other CollectViewData, but fills a buffer. It also keeps the cell of each tile.
    /// </summary>
    public static void CollectViewData(AtomManager atomManager, IDreamMapManager mapManager, (int X, int Y, int Z) eyePos, ViewBuffer buffer) {
        var tiles = buffer.Tiles;
        var cells = buffer.Cells;
        var tileObjects = buffer.TileObjects;
        int width = buffer.Width, height = buffer.Height;

        for (int viewX = 0; viewX < width; viewX++) {
            for (int viewY = 0; viewY < height; viewY++) {
                int deltaX = -(width / 2) + viewX;
                int deltaY = -(height / 2) + viewY;

                if (!mapManager.TryGetCellAt((eyePos.X + deltaX, eyePos.Y + deltaY), eyePos.Z, out var cell)) {
                    tiles[viewX, viewY] = null;
                    cells[viewX, viewY] = null;
                    continue;
                }

                var tile = tileObjects[viewX, viewY] ??= new ViewAlgorithm.Tile();
                tile.Opaque = ViewCache.IsOpaque(atomManager, cell);
                tile.Luminosity = 0;
                tile.InfraredLuminosity = 0;
                tile.DeltaX = deltaX;
                tile.DeltaY = deltaY;
                tile.Vis = 0;
                tile.Vis2 = 0;
                tile.Visibility = 0;

                tiles[viewX, viewY] = tile;
                cells[viewX, viewY] = cell;
            }
        }
    }

    public static DreamValue HandleViewersHearers(NativeProc.Bundle bundle, DreamObject? usr, bool ignoreLight) {
        DreamValue? depthValue = null;
        DreamObjectAtom? center = null;

        //Arguments are optional and can be passed in any order
        if (bundle.Arguments.Length > 0) {
            DreamValue firstArgument = bundle.GetArgument(0, "Depth");

            if (firstArgument.TryGetValueAsDreamObject(out center)) {
                if (bundle.Arguments.Length > 1) {
                    depthValue = bundle.GetArgument(1, "Center");
                }
            } else {
                depthValue = firstArgument;

                if (bundle.Arguments.Length > 1) {
                    bundle.GetArgument(1, "Center").TryGetValueAsDreamObject(out center);
                }
            }
        }

        center ??= usr as DreamObjectAtom;

        DreamList view = bundle.ObjectTree.CreateList();
        if (center == null)
            return new(view);

        var centerPos = bundle.AtomManager.GetAtomPosition(center);
        if (depthValue is null || !depthValue.Value.TryGetValueAsInteger(out var depth))
            depth = bundle.DreamManager.WorldInstance.DefaultView.Range;

        if (WorldViewers(bundle, center, centerPos, depth, ignoreLight, false, view))
            return new DreamValue(view);

        var mobs = bundle.MapManager.GetMobsInRange(centerPos, depth);
        WarmCenterView(bundle, center, centerPos, mobs, ignoreLight);
        foreach (var mob in mobs) {
            if (MobSeesPosition(bundle, mob, center, centerPos, ignoreLight))
                view.AddValue(new DreamValue(mob));
        }

        return new DreamValue(view);
    }

    private static readonly List<DreamObjectMob> WorldMobs = new();

    /// <summary>
    /// SHUTTLE-7: viewers() / hearers() while a ship flies near the center: the mobs on the places in world space
    /// within depth, by the rules of <see cref="MobSeesPosition"/>. False when no ship is near.
    /// </summary>
    private static bool WorldViewers(NativeProc.Bundle bundle, DreamObjectAtom center, (int X, int Y, int Z) centerPos,
        int depth, bool ignoreLight, bool excludeCenter, DreamList view) {
        var (_, range) = ResolveViewArguments(bundle.DreamManager, center, bundle.Arguments);
        if (bundle.MapManager.GetWorldSight(centerPos, range.Width, range.Height, true, ignoreLight) is not { } world)
            return false;

        int halfW = range.Width / 2, halfH = range.Height / 2;
        for (int x = 0; x < range.Width; x++) {
            for (int y = 0; y < range.Height; y++) {
                if (Math.Max(Math.Abs(x - halfW), Math.Abs(y - halfH)) > depth)
                    continue;

                if (world.OwnCells[x, y] is { } own)
                    AddMobs(own, world.Seen(x, y));
                if (world.Others[x, y] is { } others) {
                    foreach (var i in others)
                        AddMobs(world.OtherTurfs[i].Cell, world.OtherTurfs[i].Seen);
                }
            }
        }

        WorldMobs.Clear();
        bundle.MapManager.ReturnWorldSight(world);
        return true;

        void AddMobs(IDreamMapManager.Cell cell, bool seen) {
            WorldMobs.Clear();
            foreach (var movable in cell.Movables) {
                if (movable is DreamObjectMob mob)
                    WorldMobs.Add(mob);
                movable.CollectContainedMobs(WorldMobs);
            }

            foreach (var mob in WorldMobs) {
                if (excludeCenter && (mob == center || mob.Loc == center))
                    continue;

                var sight = ignoreLight ? default : mob.Sight;
                if ((sight & SightFlags.Blind) != 0)
                    continue;
                var seesAll = sight != 0 && center switch {
                    DreamObjectMob => (sight & SightFlags.SeeMobs) != 0,
                    DreamObjectTurf => (sight & SightFlags.SeeTurfs) != 0,
                    DreamObjectMovable => (sight & SightFlags.SeeObjs) != 0,
                    _ => false
                };
                if (seesAll || seen)
                    view.AddValue(new DreamValue(mob));
            }
        }
    }

    /// <summary>
    /// Makes the center's view in <see cref="ViewCache"/> as far out as the farthest mob, in one go. Asked tile by
    /// tile from the nearest mob out, the view would be made again for each larger ring.
    /// </summary>
    private static void WarmCenterView(NativeProc.Bundle bundle, DreamObjectAtom center, (int X, int Y, int Z) centerPos,
        IEnumerable<DreamObjectMob> mobs, bool ignoreLight) {
        var (_, range) = ResolveViewArguments(bundle.DreamManager, center, bundle.Arguments);
        int maxRing = -1;
        foreach (var mob in mobs) {
            var pos = bundle.AtomManager.GetAtomPosition(mob);
            maxRing = Math.Max(maxRing, Math.Max(Math.Abs(pos.X - centerPos.X), Math.Abs(pos.Y - centerPos.Y)));
        }

        maxRing = Math.Min(maxRing, Math.Min(range.Width / 2, range.Height / 2));
        if (maxRing > 0)
            ViewCache.IsVisible(bundle.AtomManager, bundle.MapManager, centerPos, range.Width, range.Height,
                -maxRing, 0, ignoreLight);
    }

    /// <summary>
    /// viewers() and hearers(), as BYOND 516 does them (headless checks, PARITY-6): a mob counts when its tile is in
    /// view(Depth, Center), seen from the center (not from the mob: a view is not the same both ways). For
    /// viewers(), a BLIND mob never counts, and a mob with SEE_MOBS, SEE_OBJS or SEE_TURFS counts for a center of
    /// that kind anywhere in the rect. The center's own sight does not matter. All mobs share one view of the
    /// center, kept in <see cref="ViewCache"/>.
    /// </summary>
    private static bool MobSeesPosition(NativeProc.Bundle bundle, DreamObjectMob mob, DreamObjectAtom center, (int X, int Y, int Z) centerPos, bool ignoreLight) {
        var sight = ignoreLight ? default : mob.Sight;
        if ((sight & SightFlags.Blind) != 0)
            return false;

        var (_, range) = ResolveViewArguments(bundle.DreamManager, center, bundle.Arguments);
        var mobPos = bundle.AtomManager.GetAtomPosition(mob);
        int dx = mobPos.X - centerPos.X, dy = mobPos.Y - centerPos.Y;
        int viewX = dx + range.Width / 2;
        int viewY = dy + range.Height / 2;
        if (viewX < 0 || viewY < 0 || viewX >= range.Width || viewY >= range.Height)
            return false; // Outside the center's view rect

        if (sight != 0 && center switch {
                DreamObjectMob => (sight & SightFlags.SeeMobs) != 0,
                DreamObjectTurf => (sight & SightFlags.SeeTurfs) != 0,
                DreamObjectMovable => (sight & SightFlags.SeeObjs) != 0,
                _ => false
            })
            return true;

        return ViewCache.IsVisible(bundle.AtomManager, bundle.MapManager, centerPos, range.Width, range.Height,
            dx, dy, ignoreLight);
    }

    public static DreamValue HandleOviewersOhearers(NativeProc.Bundle bundle, DreamObject? usr, bool ignoreLight) {
        DreamValue? depthValue = null;
        DreamObjectAtom? center = null;

        //Arguments are optional and can be passed in any order
        if (bundle.Arguments.Length > 0) {
            DreamValue firstArgument = bundle.GetArgument(0, "Depth");

            if (firstArgument.TryGetValueAsDreamObject(out center)) {
                if (bundle.Arguments.Length > 1) {
                    depthValue = bundle.GetArgument(1, "Center");
                }
            } else {
                depthValue = firstArgument;

                if (bundle.Arguments.Length > 1) {
                    bundle.GetArgument(1, "Center").TryGetValueAsDreamObject(out center);
                }
            }
        }

        center ??= usr as DreamObjectAtom;

        DreamList view = bundle.ObjectTree.CreateList();
        if (center == null)
            return new(view);

        var centerPos = bundle.AtomManager.GetAtomPosition(center);
        if (depthValue is null || !depthValue.Value.TryGetValueAsInteger(out var depth))
            depth = bundle.DreamManager.WorldInstance.DefaultView.Range;

        // As hearers(), without the center and its contents (BYOND keeps a mob on the same turf as an obj center)
        if (WorldViewers(bundle, center, centerPos, depth, ignoreLight, true, view))
            return new DreamValue(view);

        var mobs = bundle.MapManager.GetMobsInRange(centerPos, depth);
        WarmCenterView(bundle, center, centerPos, mobs, ignoreLight);
        foreach (var mob in mobs) {
            if (mob == center || mob.Loc == center)
                continue;

            if (MobSeesPosition(bundle, mob, center, centerPos, ignoreLight))
                view.AddValue(new DreamValue(mob));
        }

        return new DreamValue(view);
    }

    /// <summary>
    /// replacetext() and its variants. start and end are BYOND positions (bytes, or code points when codePoints):
    /// 0 for Start replaces nothing, negative values count from the end, End 0 is the end of the text and End past
    /// the end clamps. A case-insensitive match passes its capitalisation on to a text replacement. A proc
    /// replacement is called with each match.
    /// </summary>
    public static DreamValue HandleReplaceText(DreamValue haystackValue, DreamValue needleValue, DreamValue replacementValue,
        int start, int end, bool exact, bool codePoints = false) {
        if(!haystackValue.TryGetValueAsString(out var haystack))
            return DreamValue.Null;

        var units = new TextUnits(haystack, codePoints);
        if (start == 0)
            return new(haystack);
        if (needleValue.TryGetValueAsDreamObject<DreamObjectRegex>(out var regexObject)) {
            // Equivalent to regex.Replace according to spec
            return new(regexObject.Replace(haystack, replacementValue, DreamProcNativeRegex.NormalizeStart(start, units.Length),
                DreamProcNativeRegex.NormalizeEnd(end, units.Length), codePoints));
        }

        if (start < 0)
            start = Math.Max(start + units.Length + 1, 1);
        if (end <= 0)
            end += units.Length + 1;
        end = Math.Min(end, units.Length + 1);
        needleValue.TryGetValueAsString(out var needle);
        if (start > units.Length || end < start || (end == start && !string.IsNullOrEmpty(needle)))
            return new(haystack);

        int startChar = units.ToCharIndex(start - 1), endChar = units.ToCharIndexFloor(end - 1);
        replacementValue.TryGetValueAsProc(out var replacementProc);
        string replacementText = replacementProc == null ? (replacementValue.IsNull ? string.Empty : replacementValue.Stringify()) : string.Empty;

        if (string.IsNullOrEmpty(needle)) {
            if (replacementProc == null && replacementText.Length == 0)
                return new DreamValue(haystack);

            // An empty needle inserts between whole characters, never at either end of the text
            StringBuilder inserted = new(haystack.Length * 2);
            for (int i = 0; i < haystack.Length; i += char.IsSurrogatePair(haystack, i) ? 2 : 1) {
                if (i > 0 && i >= startChar && i <= endChar)
                    inserted.Append(replacementProc != null ? CallReplacementProc(replacementProc, string.Empty) : replacementText);
                inserted.Append(haystack, i, char.IsSurrogatePair(haystack, i) ? 2 : 1);
            }

            return new DreamValue(inserted.ToString());
        }

        var comparison = exact ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        bool matchCase = !exact && !needle.Any(char.IsUpper);
        StringBuilder result = new(haystack.Length);
        result.Append(haystack, 0, startChar);
        int position = startChar;
        while (position <= endChar - needle.Length) {
            int found = haystack.IndexOf(needle, position, endChar - position, comparison);
            if (found < 0)
                break;

            result.Append(haystack, position, found - position);
            string match = haystack.Substring(found, needle.Length);
            if (replacementProc != null)
                result.Append(CallReplacementProc(replacementProc, match));
            else
                result.Append(matchCase ? MatchCase(match, replacementText) : replacementText);
            position = found + needle.Length;
        }

        result.Append(haystack, position, haystack.Length - position);
        return new DreamValue(result.ToString());
    }

    /// <summary>
    /// The capitalisation BYOND's replacetext() passes on when the needle has no capitals: a match whose first two
    /// characters are capitals upper-cases the replacement, and a match that starts with a capital capitalises its
    /// first character. Only ASCII letters of the replacement change.
    /// </summary>
    private static string MatchCase(string match, string replacement) {
        if (replacement.Length == 0 || !char.IsUpper(match[0]))
            return replacement;
        if (match.Length >= 2 && char.IsUpper(match[1]))
            return string.Create(replacement.Length, replacement, (span, text) => {
                for (int i = 0; i < text.Length; i++)
                    span[i] = UpperAscii(text[i]);
            });

        return UpperAscii(replacement[0]) + replacement.Substring(1);
    }

    private static char UpperAscii(char c) => char.IsAsciiLetterLower(c) ? (char)(c - 32) : c;

    private static string CallReplacementProc(DreamProc proc, string match) {
        using var result = proc.Spawn(null, new DreamProcArguments([new DreamValue(match)]));
        return result.IsNull ? string.Empty : result.Stringify();
    }

    public static bool TryParseColor(DreamValue value, out Color color) {
        value.TryGetValueAsString(out var str);
        return TryParseColor(str, out color);
    }

    public static bool TryParseColor(string? value, out Color color) {
        if(string.IsNullOrEmpty(value)) {
            value = ColorHelpers.Transparent;
        }

        if(!ColorHelpers.TryParseColor(value, out var maybeColor)) {
            color = default;
            return false;
        }

        color = maybeColor;
        return true;
    }

    /// <summary>
    /// Takes in a DreamList and tries to interpret it as representing a color matrix, for use in filters and /atom.color.
    /// </summary>
    /// <remarks>
    /// There are MANY different ways to initialize a color matrix, only some of which even appear in our targets: <br/>
    /// list(rr,rg,rb, gr,gg,gb, br,bg,bb) <br/>
    /// list(rr, rg, rb, gr, gg, gb, br, bg, bb, cr, cg, cb) <br/>
    /// list(rr, rg, rb, ra, gr, gg, gb, ga, br, bg, bb, ba, ar, ag, ab, aa) <br/>
    /// list(rr, rg, rb, ra, gr, gg, gb, ga, br, bg, bb, ba, ar, ag, ab, aa, cr, cg, cb, ca) <br/>
    /// list(rgb() or null, rgb() or null, rgb() or null, rgb() or null, rgb() or null) <br/>
    /// </remarks>
    /// <returns>True if the list was successfully parsed, false if not.</returns>
    public static bool TryParseColorMatrix(DreamList list, out ColorMatrix matrix) {
        matrix = ColorMatrix.Identity;
        var listArray = list.EnumerateValues().ToList();
        try {
            switch (list.GetLength()) {
                case 0:
                    return true; // Just return the identity matrix. NOTE: Not sure if *exactly* parity.
                case 1: // 0 to 5 is the rgb() string spam:
                case 2: // list(rgb() or null, rgb() or null, rgb() or null, rgb() or null, rgb() or null)
                case 3:
                case 4:
                case 5:
                    // BYOND 516: list(r, g, b) of numbers is the matrix with r/255, g/255, b/255 on its diagonal
                    if (listArray.Count == 3 && listArray.TrueForAll(v => v.Type == DreamValue.DreamValueType.Float)) {
                        for (var i = 0; i < 3; ++i)
                            matrix.SetRow(i, i == 0 ? listArray[0].MustGetValueAsFloat() / 255f : 0f,
                                i == 1 ? listArray[1].MustGetValueAsFloat() / 255f : 0f,
                                i == 2 ? listArray[2].MustGetValueAsFloat() / 255f : 0f, 0f);
                        return true;
                    }

                    if (listArray.Count == 1 && !listArray[0].TryGetValueAsString(out _))
                        return false;

                    // Rows r, g, b, a, constant. A color with no alpha part has alpha 0, but 1 in the alpha row
                    // (BYOND 516: list("#f00", "#0f0", "#00f", "#123") has the alpha row 0.07, 0.13, 0.2, 1)
                    for (var i = 0; i < listArray.Count && i < 5; ++i) {
                        var listValue = listArray[i];
                        if (listValue.TryGetValueAsString(out var RGBString)) {
                            if (ColorHelpers.TryParseColor(RGBString, out var color, defaultAlpha: i == 3 ? "ff" : "00")) {
                                matrix.SetRow(i, color);
                            }
                        }
                    }
                    return true;
                case 9: // list(rr,rg,rb, gr,gg,gb, br,bg,bb)
                    for (var row = 0; row < listArray.Count && row < 3; ++row) {
                        var offset = row * 3;
                        matrix.SetRow(row, listArray[offset].MustGetValueAsFloat(),
                                           listArray[offset + 1].MustGetValueAsFloat(),
                                           listArray[offset + 2].MustGetValueAsFloat(),
                                           0f);
                    }
                    return true;
                case 10: // BYOND 516: 10 and 11 numbers are 12 with the missing constants 0
                case 11:
                    while (listArray.Count < 12)
                        listArray.Add(new DreamValue(0));
                    goto case 12;
                case 12: // list(rr,rg,rb, gr,gg,gb, br,bg,bb, cr,cg,cb)
                    for (var row = 0; row < listArray.Count && row < 3; ++row) {
                        var offset = row * 3;
                        matrix.SetRow(row, listArray[offset].MustGetValueAsFloat(),
                                           listArray[offset + 1].MustGetValueAsFloat(),
                                           listArray[offset + 2].MustGetValueAsFloat(),
                                           0f);
                    }
                    //We skip over the alpha row in this one. It's kinda wonky.
                    matrix.SetRow(4, listArray[9].MustGetValueAsFloat(),
                                     listArray[10].MustGetValueAsFloat(),
                                     listArray[11].MustGetValueAsFloat(),
                                     0f);
                    return true;

                case 16: // list(rr, rg, rb, ra, gr, gg, gb, ga, br, bg, bb, ba, ar, ag, ab, aa)
                    for (var row = 0; row < listArray.Count && row < 4; ++row) {
                        var offset = row * 4;
                        matrix.SetRow(row, listArray[offset].MustGetValueAsFloat(),
                                           listArray[offset + 1].MustGetValueAsFloat(),
                                           listArray[offset + 2].MustGetValueAsFloat(),
                                           listArray[offset + 3].MustGetValueAsFloat());
                    }
                    return true;
                case 20: // list(rr, rg, rb, ra, gr, gg, gb, ga, br, bg, bb, ba, ar, ag, ab, aa, cr, cg, cb, ca)
                    for (var row = 0; row < listArray.Count && row < 5; ++row) {
                        var offset = row * 4;
                        matrix.SetRow(row, listArray[offset].MustGetValueAsFloat(),
                                           listArray[offset + 1].MustGetValueAsFloat(),
                                           listArray[offset + 2].MustGetValueAsFloat(),
                                           listArray[offset + 3].MustGetValueAsFloat());
                    }
                    return true;
                default:
                    return false;
            }
        } catch(InvalidCastException) { // Lets us use MustGet more liberally in here.
            return false;
        } catch(IndexOutOfRangeException) { // Trying to access stuff that should be there but isn't is also pretty catchable for us, here.
            return false;
        }
    }

    /// <remarks>
    /// It's a very BYONDish converter. Probably, you don't want to reuse it somewhere aside from the text2num implementation
    /// </remarks>
    private const string AsciiWhitespace = " \t\n\r\v\f";

    /// <summary>The value of c as a digit, or -1 when it is not a digit of radix.</summary>
    private static int DigitValue(char c, int radix) {
        int digit = c switch {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'z' => c - 'a' + 10,
            >= 'A' and <= 'Z' => c - 'A' + 10,
            _ => -1
        };

        return digit < radix ? digit : -1;
    }

    /// <summary>Reads ".digits" at value[i] in radix and returns its value, or 0 when absent.</summary>
    private static double ReadFraction(ReadOnlySpan<char> value, ref int i, int radix, ref bool anyDigit) {
        if (i >= value.Length || value[i] != '.')
            return 0;

        i++;
        double fraction = 0, scale = 1;
        int digit;
        while (i < value.Length && (digit = DigitValue(value[i], radix)) >= 0) {
            scale /= radix;
            fraction += digit * scale;
            anyDigit = true;
            i++;
        }

        return fraction;
    }

    /// <summary>Reads an exponent ([eE][+-]digits) at value[i] when 'e' is not a digit of radix. Returns 0 when absent.</summary>
    private static int ReadExponent(ReadOnlySpan<char> value, ref int i, int radix) {
        if (radix >= 15 || i >= value.Length || (value[i] != 'e' && value[i] != 'E'))
            return 0;

        int j = i + 1;
        bool negative = false;
        if (j < value.Length && (value[j] == '-' || value[j] == '+'))
            negative = value[j++] == '-';
        if (j >= value.Length || !char.IsAsciiDigit(value[j]))
            return 0;

        int exponent = 0;
        while (j < value.Length && char.IsAsciiDigit(value[j]))
            exponent = Math.Min(exponent * 10 + (value[j++] - '0'), 10000);

        i = j;
        return negative ? -exponent : exponent;
    }

    /// <summary>
    /// text2num() with the default radix 10: an optional sign, an optional 0x/0X hex prefix, digits, a fraction
    /// and an exponent. The result is float32, and a value too large for float32 gives null, as in BYOND.
    /// </summary>
    public static double? ParseDecimalNumber(string text) {
        ReadOnlySpan<char> value = text.AsSpan().Trim(AsciiWhitespace);
        int i = 0;
        bool negative = false;
        if (i < value.Length && (value[i] == '-' || value[i] == '+'))
            negative = value[i++] == '-';

        int radix = 10;
        bool anyDigit = false;
        if (value.Length - i >= 2 && value[i] == '0' && (value[i + 1] == 'x' || value[i + 1] == 'X')) {
            radix = 16;
            i += 2;
            anyDigit = true; // "0x" with no hex digit is still the number 0
        }

        double result = 0;
        int digit;
        while (i < value.Length && (digit = DigitValue(value[i], radix)) >= 0) {
            result = result * radix + digit;
            anyDigit = true;
            i++;
        }

        result += ReadFraction(value, ref i, radix, ref anyDigit);
        if (!anyDigit)
            return null;

        int exponent = ReadExponent(value, ref i, radix);
        if (exponent != 0)
            result *= Math.Pow(radix, exponent);

        float asFloat = (float)(negative ? -result : result);
        return float.IsInfinity(asFloat) ? null : asFloat;
    }

    /// <summary>
    /// text2num() with an explicit radix other than 10. BYOND takes one leading '-' itself and gives the rest to
    /// C strtoul: it skips whitespace, takes another sign, wraps a negative as unsigned 32-bit and saturates at
    /// 2^32. Only the integer part counts. An exponent scales by the radix when 'e' is not one of its digits.
    /// </summary>
    public static double? ParseRadixNumber(string text, int radix) {
        ReadOnlySpan<char> value = text;
        int i = 0;
        bool negative = false;
        if (i < value.Length && value[i] == '-') {
            negative = true;
            i++;
        }

        while (i < value.Length && AsciiWhitespace.Contains(value[i]))
            i++;

        bool innerNegative = false;
        if (i < value.Length && (value[i] == '-' || value[i] == '+'))
            innerNegative = value[i++] == '-';
        if (radix == 16 && value.Length - i >= 2 && value[i] == '0' && (value[i + 1] == 'x' || value[i + 1] == 'X'))
            i += 2;

        ulong result = 0;
        bool anyDigit = false, saturated = false;
        int digit;
        while (i < value.Length && (digit = DigitValue(value[i], radix)) >= 0) {
            anyDigit = true;
            if (!saturated) {
                result = result * (ulong)radix + (ulong)digit;
                if (result > uint.MaxValue) {
                    result = uint.MaxValue;
                    saturated = true;
                }
            }

            i++;
        }

        // A fraction counts only after an integer digit: ".8" in a radix gives null
        if (!anyDigit)
            return null;

        double magnitude = saturated ? 4294967296.0 : innerNegative ? (uint)-(long)result : result;
        magnitude += ReadFraction(value, ref i, radix, ref anyDigit);
        int exponent = ReadExponent(value, ref i, radix);
        if (exponent != 0)
            magnitude *= Math.Pow(radix, exponent);

        float asFloat = (float)(negative ? -magnitude : magnitude);
        if (float.IsInfinity(asFloat))
            return null;
        return asFloat == 0 ? 0 : asFloat; // never -0
    }

    /// <summary>
    /// num2text(N, Digits, Radix). The magnitude saturates to an unsigned 32-bit integer (NaN is the maximum) and gets
    /// at least Digits digits, at most 32. Digits 0 writes nothing for 0, except in base 10 and 16. There, negative
    /// Digits pads on the right. The sign goes before the padding.
    /// </summary>
    public static string FormatRadix(float value, int digits, int radix) {

        double magnitude = Math.Abs((double)value);
        uint integer = double.IsNaN(magnitude) || magnitude >= uint.MaxValue ? uint.MaxValue : (uint)magnitude;
        var builder = new StringBuilder(32);
        for (; integer > 0; integer /= (uint)radix)
            builder.Insert(0, RadixArray[integer % (uint)radix]);

        string text = builder.ToString();
        if (text.Length == 0 && radix is 10 or 16)
            text = "0";
        // BYOND crashes on a huge width (num2text(x, -inf, 16)). The cap keeps a stray width from using gigabytes.
        if (radix is 10 or 16 && digits < 0)
            text = text.PadRight(Math.Min(-digits, 4096));
        else
            text = text.PadLeft(Math.Clamp(digits, 0, 32), '0');
        return value < 0 ? "-" + text : text;
    }

    /// <summary>
    /// A number as C's printf("%.*g") writes it, which num2text() uses: precision significant digits (0 counts as 1),
    /// trailing zeros removed, exponent form below 1e-4 or at 10^precision and above.
    /// </summary>
    public static string FormatSignificant(double value, int precision) {
        if (double.IsNaN(value))
            return double.IsNegative(value) ? "-nan(ind)" : "nan";
        if (double.IsInfinity(value))
            return value < 0 ? "-inf" : "inf";
        if (value == 0)
            return double.IsNegative(value) ? "-0" : "0";

        precision = Math.Clamp(precision, 1, 100);
        // On the stack: num2text runs often, and the string steps made seven strings for each number
        var format = SignificantFormats[precision] ??= "E" + (precision - 1);
        Span<char> scientific = stackalloc char[precision + 16];
        Math.Abs(value).TryFormat(scientific, out var written, format, CultureInfo.InvariantCulture);
        int exponentAt = scientific[..written].IndexOf('E');
        int exponent = int.Parse(scientific[(exponentAt + 1)..written], CultureInfo.InvariantCulture);

        Span<char> mantissaBuffer = stackalloc char[precision + 1];
        var mantissaLength = 0;
        foreach (var c in scientific[..exponentAt]) {
            if (c != '.')
                mantissaBuffer[mantissaLength++] = c;
        }

        ReadOnlySpan<char> mantissa = mantissaBuffer[..mantissaLength];
        Span<char> output = stackalloc char[precision + 16];
        var length = 0;
        if (value < 0)
            output[length++] = '-';
        if (exponent < -4 || exponent >= precision) {
            output[length++] = mantissa[0];
            var fraction = mantissa[1..].TrimEnd('0');
            if (fraction.Length > 0) {
                output[length++] = '.';
                fraction.CopyTo(output[length..]);
                length += fraction.Length;
            }

            output[length++] = 'e';
            output[length++] = exponent < 0 ? '-' : '+';
            Math.Abs(exponent).TryFormat(output[length..], out var exponentWritten, "00", CultureInfo.InvariantCulture);
            length += exponentWritten;
        } else if (exponent >= 0) {
            mantissa[..(exponent + 1)].CopyTo(output[length..]);
            length += exponent + 1;
            var fraction = mantissa[(exponent + 1)..].TrimEnd('0');
            if (fraction.Length > 0) {
                output[length++] = '.';
                fraction.CopyTo(output[length..]);
                length += fraction.Length;
            }
        } else {
            output[length++] = '0';
            output[length++] = '.';
            output.Slice(length, -exponent - 1).Fill('0');
            length += -exponent - 1;
            var digits = mantissa.TrimEnd('0');
            digits.CopyTo(output[length..]);
            length += digits.Length;
        }

        return new string(output[..length]);
    }

    private static readonly string?[] SignificantFormats = new string?[101];

    /// <summary>
    /// Returns the string with all non-alphanumeric characters (except @) removed, and all letters converted to lowercase.
    /// Mirrors the behaviour of BYOND's ckey() proc.
    /// </summary>
    /// <param name="input">The string to canonicalize</param>
    /// <returns></returns>
    public static string Ckey(string input) {
        return CkeyRegex().Replace(input, "").ToLowerInvariant();
    }

    /// <summary>
    /// Gets the direction from loc1 to loc2
    /// </summary>
    public static AtomDirection GetDir(AtomManager atomManager, DreamObjectAtom loc1, DreamObjectAtom loc2) {
        var loc1Pos = atomManager.GetAtomPosition(loc1);
        var loc2Pos = atomManager.GetAtomPosition(loc2);

        return GetDir(loc1Pos, loc2Pos);
    }

    /// <summary>get_dir(): across a flying ship's hull in the frame of loc1's level (SHUTTLE-10)</summary>
    public static AtomDirection GetDir(AtomManager atomManager, IDreamMapManager mapManager, DreamObjectAtom loc1, DreamObjectAtom loc2) {
        var loc1Pos = atomManager.GetAtomPosition(loc1);
        var loc2Pos = atomManager.GetAtomPosition(loc2);
        mapManager.InFrameOf(loc1Pos, ref loc2Pos);
        return GetDir(loc1Pos, loc2Pos);
    }

    /// <inheritdoc cref="GetDir(OpenDreamRuntime.AtomManager,OpenDreamRuntime.Objects.Types.DreamObjectAtom,OpenDreamRuntime.Objects.Types.DreamObjectAtom)"/>
    public static AtomDirection GetDir((int X, int Y, int Z) loc1, (int X, int Y, int Z) loc2) {
        // The z-level does not count
        AtomDirection direction = AtomDirection.None;

        // East or West
        if (loc2.X < loc1.X)
            direction |= AtomDirection.West;
        else if (loc2.X > loc1.X)
            direction |= AtomDirection.East;

        // North or South
        if (loc2.Y < loc1.Y)
            direction |= AtomDirection.South;
        else if (loc2.Y > loc1.Y)
            direction |= AtomDirection.North;

        return direction;
    }

    /// <summary>
    /// Gets the turf 1 step away from an atom in the given direction
    /// </summary>
    public static DreamObjectTurf? GetStep(AtomManager atomManager, IDreamMapManager mapManager, DreamObjectAtom loc,
        AtomDirection dir) {
        if (loc.Deleted)
            return null;

        var dirInt = (int)dir;
        var locPos = atomManager.GetAtomPosition(loc);

        if ((dirInt & (int) AtomDirection.North) != 0)
            locPos.Y += 1;
        if ((dirInt & (int) AtomDirection.South) != 0) // A dir of NORTH | SOUTH will cancel out
            locPos.Y -= 1;

        if ((dirInt & (int) AtomDirection.East) != 0)
            locPos.X += 1;
        if ((dirInt & (int) AtomDirection.West) != 0) // A dir of EAST | WEST will cancel out
            locPos.X -= 1;

        if ((dirInt & (int) AtomDirection.Up) != 0)
            locPos.Z += 1;
        if ((dirInt & (int) AtomDirection.Down) != 0) // A dir of UP | DOWN will cancel out
            locPos.Z -= 1;

        // A movable's step on or off a flying ship's hull (SHUTTLE-4). From a turf it stays on the level: game code
        // that walks turfs (lighting corners, atmos) expects get_step(turf) on the same z. No step (dir 0) is the
        // movable's own turf: /tg/'s get_turf(A) is get_step(A, 0), and a thing under a hull got the hull turf.
        if (loc is DreamObjectMovable && (dirInt & 15) != 0 && (dirInt & (int)(AtomDirection.Up | AtomDirection.Down)) == 0 && mapManager.HasMovingGrids)
            return mapManager.StepAcrossHull(locPos.Z, (locPos.X, locPos.Y), (DreamObjectMovable)loc);

        mapManager.TryGetTurfAt((locPos.X, locPos.Y), locPos.Z, out var turf);
        return turf;
    }

    /// <summary>get_step_world() (SHUTTLE-10): the step in the frame of loc's level, from a turf too, to the turf at that
    /// place in the world (a flying ship's hull there, else the host turf). No speed limit. UP / DOWN: as get_step().</summary>
    public static DreamObjectTurf? GetStepWorld(AtomManager atomManager, IDreamMapManager mapManager, DreamObjectAtom loc,
        AtomDirection dir) {
        if (loc.Deleted || ((int)dir & (int)(AtomDirection.Up | AtomDirection.Down)) != 0 || !mapManager.HasMovingGrids)
            return GetStep(atomManager, mapManager, loc, dir);

        var pos = atomManager.GetAtomPosition(loc);
        if (pos.Z == 0)
            return null;

        var d = (int)dir;
        var x = pos.X + ((d & (int)AtomDirection.East) != 0 ? 1 : 0) - ((d & (int)AtomDirection.West) != 0 ? 1 : 0);
        var y = pos.Y + ((d & (int)AtomDirection.North) != 0 ? 1 : 0) - ((d & (int)AtomDirection.South) != 0 ? 1 : 0);
        return mapManager.LocateWorld(pos.Z, (x, y));
    }

    [GeneratedRegex("[^A-Za-z0-9@]")]
    private static partial Regex CkeyRegex();

    /// <summary>
    /// Returns one of NORTH, SOUTH, EAST, WEST, NORTHEAST, NORTHWEST, SOUTHEAST, or SOUTHWEST
    /// </summary>
    public static AtomDirection GetRandomDirection(DreamManager dreamManager) {
        var index = dreamManager.Random.Next(0, 8); // [0, 8). There's 8 options but arrays start at 0.
        return AtomDirs[index];
    }
}
