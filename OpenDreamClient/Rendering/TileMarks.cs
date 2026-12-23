namespace OpenDreamClient.Rendering;

/// <summary>
/// A change count for each 8x8 chunk of turfs of a level: a new turf look, a flick, an animate() or a client image on
/// a turf. The map's kept sprite list looks at a chunk's turfs again when its count changed.
/// </summary>
public sealed class TileMarks {
    public const int ChunkBits = 3, ChunkSize = 1 << ChunkBits;

    /// <summary>The marks of the client's levels</summary>
    public static readonly TileMarks Shared = new();

    private readonly Dictionary<(Vector2i Chunk, int Z), int> _counts = new();

    public static Vector2i ChunkOf(Vector2i tile) => new(tile.X >> ChunkBits, tile.Y >> ChunkBits);

    /// <summary>The tile's index in its chunk, 0 to 63</summary>
    public static int IndexOf(Vector2i tile) => (tile.Y & (ChunkSize - 1)) << ChunkBits | (tile.X & (ChunkSize - 1));

    public void Mark(Vector2i tile, int z) {
        var key = (ChunkOf(tile), z);
        _counts[key] = _counts.GetValueOrDefault(key) + 1;
    }

    public int Count(Vector2i chunk, int z) => _counts.GetValueOrDefault((chunk, z));
}
