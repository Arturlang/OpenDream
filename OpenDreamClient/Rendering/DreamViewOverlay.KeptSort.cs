namespace OpenDreamClient.Rendering;

// PERF-16 kept sort (cvar opendream.kept_sort). The sprite compare is a total order (SortIndex is new for each
// sprite of a frame), so a list in order is THE sorted list, made any way. Sprites copied from kept lists
// (KeptFrom) take the places their copies had in the last sorted list; that run is checked pair by pair and mended
// by insertion (a moved side-map row, a GridRank or a SortIndex order of two lists that changed); the other sprites
// (made this frame: screen, areas, lists made again) are sorted alone and merged in. Too many of those: full sort.
internal sealed partial class DreamViewOverlay {
    private uint _keptSortStamp = 1;
    private int _keptSortCount;
    private RendererMetaData?[] _keptSortSlots = Array.Empty<RendererMetaData?>();
    private RendererMetaData[] _keptSortRun = Array.Empty<RendererMetaData>();
    private readonly List<RendererMetaData> _keptSortLoose = new();
    private readonly List<RendererMetaData> _keptSortCheck = new();

    /// <summary>Since start: kept sorts, full sorts in their place, sprites placed from the last order, sprites
    /// merged in, sprites moved to mend the run (test probe)</summary>
    public static long KeptSortFrames, KeptSortFull, KeptSortPlaced, KeptSortLoose, KeptSortMoved;

    /// <summary>Verify mode: sorts compared with a full sort, those that differ, the last difference (test probe)</summary>
    public static bool KeptSortVerify;
    public static long KeptSortVerified, KeptSortDiffer;
    public static string? KeptSortLastDiffer;

    private void SortSprites(bool main) {
        var list = _spriteContainer;
        if (!main || !_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.KeptSort)) {
            if (main)
                _keptSortStamp++; // No order kept from this frame
            list.Sort();
            return;
        }

        var verify = KeptSortVerify || _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.KeptSortVerify);
        if (verify) {
            _keptSortCheck.Clear();
            _keptSortCheck.AddRange(list);
        }

        KeptSortFrames++;
        if (!KeptOrder(list)) {
            KeptSortFull++;
            list.Sort();
        }

        var stamp = ++_keptSortStamp;
        for (var i = 0; i < list.Count; i++) {
            if (list[i].KeptFrom is { } k) {
                k.LastRank = i;
                k.RankStamp = stamp;
            }
        }

        _keptSortCount = list.Count;
        if (verify)
            VerifyKeptSort(list);
    }

    /// <summary>Sorts the list from the last order; false (list not changed): a full sort is cheaper</summary>
    private bool KeptOrder(List<RendererMetaData> list) {
        var n = list.Count;
        var prevN = _keptSortCount;
        if (_keptSortSlots.Length < prevN)
            _keptSortSlots = new RendererMetaData?[Math.Max(prevN, _keptSortSlots.Length * 2)];
        if (_keptSortRun.Length < n)
            _keptSortRun = new RendererMetaData[Math.Max(n, _keptSortRun.Length * 2)];

        var slots = _keptSortSlots;
        Array.Clear(slots, 0, prevN);
        var loose = _keptSortLoose;
        loose.Clear();
        var stamp = _keptSortStamp;
        foreach (var s in list) {
            var k = s.KeptFrom;
            if (k != null && k.RankStamp == stamp && k.LastRank < prevN && slots[k.LastRank] == null)
                slots[k.LastRank] = s;
            else
                loose.Add(s);
        }

        if (loose.Count * 2 > n) {
            loose.Clear();
            return false;
        }

        var run = _keptSortRun;
        var m = 0;
        for (var r = 0; r < prevN; r++) {
            if (slots[r] is { } s)
                run[m++] = s;
        }

        // Mend the run: each sprite out of order goes back to its place (searched from its old place backwards)
        long moved = 0;
        for (var i = 1; i < m; i++) {
            var x = run[i];
            if (run[i - 1].CompareTo(x) < 0)
                continue;

            var hi = i - 1;
            var lo = 0;
            for (var step = 1; ; step <<= 1) {
                var probe = hi - step;
                if (probe < 0)
                    break;
                if (run[probe].CompareTo(x) < 0) {
                    lo = probe + 1;
                    break;
                }

                hi = probe;
            }

            while (lo < hi) {
                var mid = (lo + hi) >> 1;
                if (run[mid].CompareTo(x) < 0)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            Array.Copy(run, lo, run, lo + 1, i - lo);
            run[lo] = x;
            moved += i - lo;
            if (moved > 4L * n) {
                Array.Clear(run, 0, m);
                loose.Clear();
                return false;
            }
        }

        loose.Sort();

        // Merge: each new sprite's place in the run, searched forward from the last one
        var w = 0;
        var a = 0;
        foreach (var y in loose) {
            var lo = a;
            var hi = a;
            for (var bound = 1; hi < m && run[hi].CompareTo(y) < 0; ) {
                lo = hi + 1;
                bound <<= 1;
                hi = a + bound - 1;
            }

            if (hi > m)
                hi = m;
            while (lo < hi) {
                var mid = (lo + hi) >> 1;
                if (run[mid].CompareTo(y) < 0)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            while (a < lo)
                list[w++] = run[a++];
            list[w++] = y;
        }

        while (a < m)
            list[w++] = run[a++];

        KeptSortPlaced += m;
        KeptSortLoose += loose.Count;
        KeptSortMoved += moved;
        Array.Clear(run, 0, m);
        loose.Clear();
        return true;
    }

    private void VerifyKeptSort(List<RendererMetaData> list) {
        _keptSortCheck.Sort();
        KeptSortVerified++;
        string? why = _keptSortCheck.Count != list.Count ? $"count {list.Count} full {_keptSortCheck.Count}" : null;
        for (var i = 0; why == null && i < list.Count; i++) {
            if (ReferenceEquals(list[i], _keptSortCheck[i]))
                continue;
            var a = list[i];
            var b = _keptSortCheck[i];
            why = $"at {i} of {list.Count}: kept {SortWhat(a)}, full {SortWhat(b)}, kept vs full {a.CompareTo(b)}, " +
                  $"full vs kept {b.CompareTo(a)}";
        }

        _keptSortCheck.Clear();
        if (why == null)
            return;

        KeptSortDiffer++;
        KeptSortLastDiffer = why;
        if (KeptSortDiffer % 100 == 1)
            _sawmill.Warning($"KEPTSORT DIFFER {KeptSortDiffer}: {why}");
    }

    private static string SortWhat(RendererMetaData s) =>
        $"{s.MainIcon?.Appearance?.IconState} plane {s.Plane} layer {s.Layer} row {s.SortRow} net {s.NetId} " +
        $"tie {s.TieBreaker} index {s.SortIndex} rt '{s.RenderTarget}' rs '{s.RenderSource}' screen {s.IsScreen}";
}
