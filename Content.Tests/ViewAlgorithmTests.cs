using System;
using NUnit.Framework;
using OpenDreamShared.Dream;

namespace Content.Tests;

/// <summary>
/// ViewAlgorithm on seeded random grids: walls, and null tiles past a map edge.
/// </summary>
[TestFixture]
public sealed class ViewAlgorithmTests {
    private static ViewAlgorithm.Tile?[,] MakeGrid(int width, int height, Random rand, int wallPercent, int edgeX, int edgeY) {
        var tiles = new ViewAlgorithm.Tile?[width, height];
        for (int x = 0; x < width; x++) {
            for (int y = 0; y < height; y++) {
                // Past a map edge there is no tile
                if ((edgeX > 0 && x >= edgeX) || (edgeX < 0 && x < -edgeX) || (edgeY > 0 && y >= edgeY) || (edgeY < 0 && y < -edgeY))
                    continue;

                tiles[x, y] = new ViewAlgorithm.Tile {
                    Opaque = rand.Next(100) < wallPercent,
                    DeltaX = x - width / 2,
                    DeltaY = y - height / 2
                };
            }
        }

        return tiles;
    }

    private static ViewAlgorithm.Tile?[,] Copy(ViewAlgorithm.Tile?[,] tiles, int fromX, int fromY, int width, int height) {
        var copy = new ViewAlgorithm.Tile?[width, height];
        for (int x = 0; x < width; x++) {
            for (int y = 0; y < height; y++) {
                if (tiles[fromX + x, fromY + y] is not { } tile)
                    continue;

                copy[x, y] = new ViewAlgorithm.Tile {
                    Opaque = tile.Opaque,
                    DeltaX = x - width / 2,
                    DeltaY = y - height / 2
                };
            }
        }

        return copy;
    }

    private static bool[,] Visible(ViewAlgorithm.Tile?[,] tiles) {
        ViewAlgorithm.CalculateVisibility(tiles);
        var visible = new bool[tiles.GetLength(0), tiles.GetLength(1)];
        for (int x = 0; x < tiles.GetLength(0); x++)
            for (int y = 0; y < tiles.GetLength(1); y++)
                visible[x, y] = tiles[x, y] is { IsVisible: true };
        return visible;
    }

    /// <summary>
    /// MobSeesPosition looks at one tile in a smaller view: a tile at ring R gets the same result
    /// in a square view of ring R + 1 as in the full view.
    /// </summary>
    [Test]
    public void SmallerSquareViewGivesSameTileResult() {
        var rand = new Random(1234);
        int compared = 0;
        for (int run = 0; run < 400; run++) {
            int radius = 1 + rand.Next(12);
            int size = radius * 2 + 1;
            int edgeX = rand.Next(4) == 0 ? (rand.Next(2) == 0 ? 1 : -1) * rand.Next(1, size) : 0;
            int edgeY = rand.Next(4) == 0 ? (rand.Next(2) == 0 ? 1 : -1) * rand.Next(1, size) : 0;
            var full = MakeGrid(size, size, rand, new[] { 0, 5, 15, 30, 50, 70 }[rand.Next(6)], edgeX, edgeY);
            var fullVisible = Visible(Copy(full, 0, 0, size, size));

            for (int ring = 0; ring < radius; ring++) {
                int window = ring + 1;
                int from = radius - window;
                int windowSize = window * 2 + 1;
                var windowVisible = Visible(Copy(full, from, from, windowSize, windowSize));
                for (int x = 0; x < windowSize; x++) {
                    for (int y = 0; y < windowSize; y++) {
                        if (Math.Max(Math.Abs(x - window), Math.Abs(y - window)) != ring)
                            continue;

                        Assert.That(windowVisible[x, y], Is.EqualTo(fullVisible[from + x, from + y]),
                            $"run {run}, radius {radius}, tile ({x - window}, {y - window})");
                        compared++;
                    }
                }
            }
        }

        Assert.That(compared, Is.GreaterThan(10000));
    }
}
