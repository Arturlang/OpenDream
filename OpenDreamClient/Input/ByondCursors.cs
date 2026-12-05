using Robust.Client.Graphics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Input;

/// <summary>
/// The pointers DreamSeeker shows while an atom is dragged (recorded on BYOND 516, scenes/dragptr): an arrow over a
/// dotted box; over a drop zone the box has a plus in a second box. '#' black, 'o' white, '.' clear.
/// </summary>
public static class ByondCursors {
    private static readonly Vector2i HotSpot = new(12, 4);

    private static readonly string[] DropMap = {
        "................................",
        "................................",
        "................................",
        "................................",
        "............##.........#########",
        "............#o#........#ooooooo#",
        "............#oo#.......#ooo#ooo#",
        "............#ooo#......#ooo#ooo#",
        "............#oooo#.....#o#####o#",
        "............#ooooo#....#ooo#ooo#",
        "............#oooooo#...#ooo#ooo#",
        "............#ooooooo#..#ooooooo#",
        "............#oooooooo#.#########",
        "............#ooooooooo#.........",
        "............#oooooo#####........",
        "............#oooooo#............",
        "............#oo##oo#............",
        "............#o#..#oo#...........",
        "............##...#oo#...........",
        "............#..#..#oo#.#.#.#....",
        "................#.#oo#..#.#.....",
        "...............#...#oo#....#....",
        "................#..#o##...#.....",
        "...............#....#......#....",
        "................#.........#.....",
        "...............#...........#....",
        "................#.#.#.#.#.#.....",
        "...............#.#.#.#.#.#.#....",
        "................................",
        "................................",
        "................................",
        "................................"
    };

    private static ICursor? _drag, _drop;

    public static ICursor Drag(IClyde clyde) => _drag ??= Make(clyde, false);

    public static ICursor Drop(IClyde clyde) => _drop ??= Make(clyde, true);

    private static ICursor Make(IClyde clyde, bool plus) {
        var image = new Image<Rgba32>(32, 32);
        for (var y = 0; y < 32; y++) {
            for (var x = 0; x < 32; x++) {
                // The drag pointer is the drop pointer without the box with the plus
                if (!plus && y <= 12 && x >= 23)
                    continue;

                var c = DropMap[y][x];
                if (c == '#')
                    image[x, y] = new Rgba32(0, 0, 0, 255);
                else if (c == 'o')
                    image[x, y] = new Rgba32(255, 255, 255, 255);
            }
        }

        return clyde.CreateCursor(image, HotSpot);
    }
}
