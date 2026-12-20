using System.Threading;
using OpenDreamRuntime.Map;
using OpenDreamShared.Dream;

namespace OpenDreamRuntime.Procs.Native;

/// <summary>
/// The visible tiles of an eye, for viewers() and hearers(). These ask for the view of each mob in range, and
/// TGMC asks for the same mob views many times in a tick (a visible_message() for each attack).
/// The view algorithm uses only the opacity of each tile and if the tile exists. So a result stays correct
/// until a tile's opacity changes: a turf or movable appearance with a different opacity, an opaque movable
/// that goes on or off a turf, or a change of map size. Each of these calls <see cref="OpacityChanged"/>,
/// and the next look empties the cache.
/// </summary>
public static class ViewCache {
    private sealed class Entry {
        /// <summary>Ring of the square part that was calculated; -1 for the full view</summary>
        public int Window;
        public int Width, Height;
        public bool[] Visible = [];
    }

    private const int MaxEntries = 4096;

    private static readonly Lock CacheLock = new();
    private static readonly Dictionary<(int X, int Y, int Z, int Width, int Height, bool IgnoreLight), Entry> Entries = new();
    private static readonly Stack<Entry> FreeEntries = new();
    private static int _stamp;
    private static int _cacheStamp;

    /// <summary>Counts opacity changes: a value kept with this stamp is good while it stays the same</summary>
    public static int Stamp => Volatile.Read(ref _stamp);

    /// <summary>Call when the opacity of a tile can have changed</summary>
    public static void OpacityChanged() {
        Interlocked.Increment(ref _stamp);
    }

    /// <summary>
    /// True if the cell's turf or a movable in it is opaque. Kept on the cell until the next
    /// <see cref="OpacityChanged"/>, so a cell with many movables is not looked at each time.
    /// </summary>
    public static bool IsOpaque(AtomManager atomManager, IDreamMapManager.Cell cell) {
        // One field, so it is read and written in one step: bit 0 opaque, bit 1 set, the stamp above
        long kept = Volatile.Read(ref cell.ViewOpacity);
        long stampBits = (long)(uint)Volatile.Read(ref _stamp) << 2;
        if ((kept & ~1L) == (stampBits | 2))
            return (kept & 1) != 0;

        bool opaque = atomManager.MustGetAppearance(cell.Turf)?.Opacity ?? false;
        if (!opaque) {
            foreach (var movable in cell.Movables) {
                if (atomManager.MustGetAppearance(movable)?.Opacity ?? false) {
                    opaque = true;
                    break;
                }
            }
        }

        Volatile.Write(ref cell.ViewOpacity, stampBits | 2 | (opaque ? 1L : 0L));
        return opaque;
    }

    /// <summary>
    /// True if the tile at (dx, dy) from the eye is visible in a view of width x height around the eye.
    /// The tile must be in that view.
    /// </summary>
    public static bool IsVisible(AtomManager atomManager, IDreamMapManager mapManager, (int X, int Y, int Z) eye,
        int width, int height, int dx, int dy, bool ignoreLight) {
        // In a square view of odd width, a tile at ring R (max of the x and y distances from the eye) gets the
        // same result from any square view that has ring R + 1. The shadow loops go from the inside out, and the
        // wall and corner checks look only at the 8 neighbours. So a smaller view is sufficient.
        int needed = -1;
        if (width == height && (width & 1) == 1) {
            int ring = Math.Max(Math.Abs(dx), Math.Abs(dy));
            if (ring + 1 < width / 2)
                needed = ring + 1;
        }

        lock (CacheLock) {
            int stamp = Volatile.Read(ref _stamp);
            if (stamp != _cacheStamp) {
                Clear();
                _cacheStamp = stamp;
            }

            var key = (eye.X, eye.Y, eye.Z, width, height, ignoreLight);
            if (!Entries.TryGetValue(key, out var entry)) {
                if (Entries.Count >= MaxEntries)
                    Clear();

                entry = FreeEntries.Count > 0 ? FreeEntries.Pop() : new Entry();
                Calculate(atomManager, mapManager, eye, width, height, needed, ignoreLight, entry);
                Entries.Add(key, entry);
            } else if (entry.Window != -1 && (needed == -1 || entry.Window < needed)) {
                // A tile farther out: calculate the full view, so later looks need nothing more
                Calculate(atomManager, mapManager, eye, width, height, -1, ignoreLight, entry);
            }

            return entry.Visible[(dx + entry.Width / 2) * entry.Height + dy + entry.Height / 2];
        }
    }

    private static void Calculate(AtomManager atomManager, IDreamMapManager mapManager, (int X, int Y, int Z) eye,
        int width, int height, int window, bool ignoreLight, Entry entry) {
        if (window != -1)
            width = height = window * 2 + 1;

        var buffer = DreamProcNativeHelpers.RentViewBuffer(width, height);
        try {
            DreamProcNativeHelpers.CollectViewData(atomManager, mapManager, eye, buffer);
            SightRule.Calculate(buffer.Tiles, DreamMapManager.SightRays, ignoreLight);

            if (entry.Visible.Length < width * height)
                entry.Visible = new bool[width * height];

            var tiles = buffer.Tiles;
            int i = 0;
            for (int x = 0; x < width; x++)
                for (int y = 0; y < height; y++)
                    entry.Visible[i++] = tiles[x, y] is { IsVisible: true };

            entry.Window = window;
            entry.Width = width;
            entry.Height = height;
        } finally {
            DreamProcNativeHelpers.ReturnViewBuffer(buffer);
        }
    }

    private static void Clear() {
        foreach (var entry in Entries.Values)
            FreeEntries.Push(entry);
        Entries.Clear();
    }
}
