namespace OpenDreamClient.Rendering;

/// <summary>
/// Counts the changes to the turfs in each 8x8 chunk, so that the kept sprite list knows which chunks to check again
/// </summary>
public sealed class TileMarks {
    public const int ChunkBits = 3, ChunkSize = 1 << ChunkBits;

    public static readonly TileMarks Shared = new();

    private readonly Dictionary<(Vector2i Chunk, int Z), int> _counts = new();

    public static Vector2i ChunkOf(Vector2i tile) => new(tile.X >> ChunkBits, tile.Y >> ChunkBits);

    public static int IndexOf(Vector2i tile) => (tile.Y & (ChunkSize - 1)) << ChunkBits | (tile.X & (ChunkSize - 1));

    public void Mark(Vector2i tile, int z) {
        SpriteChanges.Tile(tile, z);
        var key = (ChunkOf(tile), z);
        _counts[key] = _counts.GetValueOrDefault(key) + 1;
    }

    public int Count(Vector2i chunk, int z) => _counts.GetValueOrDefault((chunk, z));
}
