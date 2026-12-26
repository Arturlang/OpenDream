namespace OpenDreamClient.Rendering;

/// <summary>
/// Tiles of level grids where an opaque movable came or went (PERF-19). Sight and each light layer look only at the
/// marks in the tiles they read (x/y on any level: a level's light takes sources of the levels above and below), so a
/// far move (the server's PVS takes far doors out of view and back many times a second) makes no scan. Each reader
/// keeps the sequence number it read up to; a reader behind the cut log takes it as changed.
/// </summary>
internal static class OpacityMarks {
    private const int MaxMarks = 32768;
    private static readonly List<Vector2i> Tiles = new();
    private static long _base;

    /// <summary>The sequence number after the last mark</summary>
    public static long End => _base + Tiles.Count;

    /// <summary>Test probe "opmarks area off": every mark counts everywhere (as before)</summary>
    public static bool AreaOff;

    /// <summary>Test probe "opmarks tiles off": tile changes mark everything (as before)</summary>
    public static bool TilesOff;

    /// <summary>Test probe "opmarks looks off": changing a turf's look marks it even if its opacity is the same</summary>
    public static bool LooksOff;

    /// <summary>Test probe "opmarks break on": marks are dropped (shows the cases find a stale picture)</summary>
    public static bool Break;

    /// <summary>Marks since start (test probe)</summary>
    public static long Added;

    public static void Add(Vector2i tile) {
        if (Break)
            return;
        Added++;
        if (Tiles.Count >= MaxMarks) {
            _base += Tiles.Count;
            Tiles.Clear();
        }

        Tiles.Add(tile);
    }

    /// <summary>A mark after <paramref name="seen"/> in the box (inclusive, tile indices), or the log was cut</summary>
    public static bool AnyIn(long seen, Box2i box) {
        if (seen < _base)
            return true;
        for (var i = (int)(seen - _base); i < Tiles.Count; i++) {
            var t = Tiles[i];
            if (AreaOff || (t.X >= box.Left && t.X <= box.Right && t.Y >= box.Bottom && t.Y <= box.Top))
                return true;
        }

        return false;
    }

    /// <summary>The last marks, up to <paramref name="count"/> (test probe)</summary>
    public static List<Vector2i> Recent(int count) {
        var from = Math.Max(0, Tiles.Count - count);
        return Tiles.GetRange(from, Tiles.Count - from);
    }

    /// <summary>The log was cut past <paramref name="seen"/>: the marks after it are not all there</summary>
    public static bool Cut(long seen) => seen < _base;

    /// <summary>The mark with sequence number <paramref name="seq"/> (not cut, before End)</summary>
    public static Vector2i At(long seq) => Tiles[(int)(seq - _base)];

    /// <summary>Any mark after <paramref name="seen"/> (a reader that is not a level grid's)</summary>
    public static bool Any(long seen) => seen < End;
}
