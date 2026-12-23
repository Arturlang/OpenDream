namespace OpenDreamClient.Rendering;

/// <summary>Helpers for updating sorted lists. The item comparison has to be a total order.</summary>
public static class SortedLists {
    /// <summary>
    /// Moves the items matching <paramref name="gone"/> to <paramref name="removed"/> and merges in
    /// <paramref name="added"/>, which has to be sorted as well
    /// </summary>
    public static void Patch<T>(List<T> list, List<T> added, Func<T, bool>? gone, List<T> removed, List<T> scratch)
        where T : class, IComparable<T> {
        if (gone != null) {
            var w = 0;
            for (var r = 0; r < list.Count; r++) {
                var item = list[r];
                if (gone(item)) {
                    removed.Add(item);
                    continue;
                }

                if (w != r)
                    list[w] = item;
                w++;
            }

            list.RemoveRange(w, list.Count - w);
        }

        if (added.Count == 0)
            return;

        scratch.Clear();
        scratch.AddRange(list);
        Merge(scratch, added, list);
        scratch.Clear();
    }

    /// <summary>Merges two sorted lists. Fastest when <paramref name="few"/> is the shorter one.</summary>
    public static void Merge<T>(List<T> many, List<T> few, List<T> into) where T : class, IComparable<T> {
        into.Clear();
        into.EnsureCapacity(many.Count + few.Count);
        var at = 0;
        foreach (var item in few) {
            var place = PlaceOf(many, at, item);
            while (at < place)
                into.Add(many[at++]);
            into.Add(item);
        }

        while (at < many.Count)
            into.Add(many[at++]);
    }

    /// <summary>Finds the first index, starting at <paramref name="from"/>, where the item can be inserted</summary>
    private static int PlaceOf<T>(List<T> list, int from, T item) where T : class, IComparable<T> {
        // Galloping search, since the position is usually close to the last one
        var lo = from;
        var hi = from;
        var step = 1;
        while (hi < list.Count && list[hi].CompareTo(item) < 0) {
            lo = hi + 1;
            hi += step;
            step *= 2;
        }

        hi = Math.Min(hi, list.Count);
        while (lo < hi) {
            var mid = (lo + hi) / 2;
            if (list[mid].CompareTo(item) < 0)
                lo = mid + 1;
            else
                hi = mid;
        }

        return lo;
    }
}
