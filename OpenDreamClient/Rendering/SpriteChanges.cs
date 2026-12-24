namespace OpenDreamClient.Rendering;

/// <summary>
/// Collects what changed on the map between two drawn frames, so that the renderer only has to look at those atoms and
/// tiles again (see DreamViewOverlay.ChangeCollect)
/// </summary>
internal static class SpriteChanges {
    public enum Source : byte { Look, Move, State, Removed, Image, Flick, Particles, Mob, Tile, SharedLook }

    private const int Max = 50000;

    public static readonly HashSet<EntityUid> Entities = new();
    public static readonly HashSet<(Vector2i Tile, int Z)> Tiles = new();

    /// <summary>Incremented when an icon that belongs to no single atom changes, like the ones turfs share</summary>
    public static int SharedLooks { get; private set; }

    /// <summary>Changes were dropped, so everything has to be looked at again</summary>
    public static bool Overflow { get; private set; } = true;

    /// <summary>Changes noted since start, by source (test probe)</summary>
    public static readonly long[] Counts = new long[10];

    /// <summary>One bit for each source to ignore, to test that the verify pass catches it (test probe)</summary>
    public static int Dropped;

    public static void Entity(EntityUid uid, Source source) {
        if (!Note(source) || !uid.IsValid())
            return;
        Entities.Add(uid);
        CheckSize();
    }

    public static void Tile(Vector2i tile, int z) {
        if (!Note(Source.Tile))
            return;
        Tiles.Add((tile, z));
        CheckSize();
    }

    public static void SharedLook() {
        if (Note(Source.SharedLook))
            SharedLooks++;
    }

    private static bool Note(Source source) {
        Counts[(int)source]++;
        return (Dropped & 1 << (int)source) == 0;
    }

    // Nobody reads them while the map isn't drawn
    private static void CheckSize() {
        if (Entities.Count + Tiles.Count <= Max)
            return;
        Clear();
        Overflow = true;
    }

    public static void Clear() {
        Entities.Clear();
        Tiles.Clear();
        Overflow = false;
    }

    public static void Reset() {
        Clear();
        Overflow = true;
    }
}
