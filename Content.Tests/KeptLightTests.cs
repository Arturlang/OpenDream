using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using OpenDreamClient.Rendering;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;

namespace Content.Tests;

[TestFixture]
public sealed class KeptLightTests {
    private static readonly Box2i View = new(100, 50, 122, 68);
    private readonly List<Box2i> _bad = new();

    private static KeptLightCells Cells(Box2i area) {
        var cells = new KeptLightCells();
        cells.Reset(new Vector2i(area.Width, area.Height));
        cells.Move(area);
        cells.TakeBad(new List<Box2i>());
        return cells;
    }

    private HashSet<Vector2i> Bad(KeptLightCells cells) {
        cells.TakeBad(_bad);
        var tiles = new HashSet<Vector2i>();
        foreach (var box in _bad) {
            for (var x = box.Left; x < box.Right; x++) {
                for (var y = box.Bottom; y < box.Top; y++)
                    Assert.That(tiles.Add(new Vector2i(x, y)), "a cell is drawn twice");
            }
        }

        return tiles;
    }

    private static StaticLight Light(float x, float y, float range = 3, float red = 1) =>
        new(new Vector2(x, y), new Vector2(x, y), range, 1, 360, 0, new Color(red, 1, 1), false, false);

    // Moves the view and drops boxes at random, with a copy of the picture where each cell has the last time it changed
    [Test]
    public void PictureHoldsWhatAFullRedrawWould([Values(1, 2, 3)] int seed) {
        var random = new Random(seed);
        var area = new Box2i(-7, -4, 6, 5);
        var cells = Cells(area);
        var picture = new (Vector2i Tile, int Version)[area.Width, area.Height];
        var versions = new Dictionary<Vector2i, int>();
        var pieces = new List<(Box2i Cells, Vector2i At)>();
        cells.DropAll();
        for (var step = 0; step < 400; step++) {
            if (random.Next(3) > 0) {
                var far = random.Next(20) == 0 ? 30 : 1;
                area = area.Translated(new Vector2i(random.Next(-far, far + 1), random.Next(-far, far + 1)));
            } else {
                var x = random.Next(area.Left - 3, area.Right + 3);
                var y = random.Next(area.Bottom - 3, area.Top + 3);
                var w = random.Next(4);
                cells.Move(area);
                cells.Drop(new Box2(x + 0.5f, y + 0.5f, x + w + 0.5f, y + w + 0.5f));
                for (var i = x; i <= x + w; i++) {
                    for (var j = y; j <= y + w; j++)
                        versions[new Vector2i(i, j)] = step;
                }
            }

            cells.Move(area);
            cells.TakeBad(_bad);
            foreach (var box in _bad) {
                pieces.Clear();
                cells.Split(box, pieces);
                Paint(pieces, (tile, at) => picture[at.X, at.Y] = (tile, versions.GetValueOrDefault(tile, -1)));
            }

            pieces.Clear();
            cells.Split(area, pieces);
            Assert.That(pieces, Has.Count.LessThanOrEqualTo(4));
            var seen = 0;
            Paint(pieces, (tile, at) => {
                seen++;
                Assert.That(picture[at.X, at.Y], Is.EqualTo((tile, versions.GetValueOrDefault(tile, -1))), $"step {step}");
            });
            Assert.That(seen, Is.EqualTo(area.Width * area.Height));
        }

        static void Paint(List<(Box2i Cells, Vector2i At)> pieces, Action<Vector2i, Vector2i> cell) {
            foreach (var (box, at) in pieces) {
                for (var x = box.Left; x < box.Right; x++) {
                    for (var y = box.Bottom; y < box.Top; y++)
                        cell(new Vector2i(x, y), at + new Vector2i(x, y) - box.BottomLeft);
                }
            }
        }
    }

    [Test]
    public void GlideDrawsOnlyTheNewStrip() {
        var cells = Cells(View);
        cells.Move(View.Translated(new Vector2i(1, 0)));
        Assert.That(Bad(cells), Is.EquivalentTo(Enumerable.Range(50, 18).Select(y => new Vector2i(122, y))));
        cells.Move(View);
        Assert.That(Bad(cells), Has.Count.EqualTo(18));
        Assert.That(Bad(cells), Is.Empty);
    }

    [Test]
    public void ChangedLightsAreRedrawn() {
        var cells = Cells(View);
        var sources = new KeptLightSources();
        var lights = new List<StaticLight> { Light(105, 55), Light(115, 60) };
        var infos = new List<(EntityUid, bool)> { (new EntityUid(1), false), (new EntityUid(2), false) };

        HashSet<Vector2i> Step(double now) {
            sources.Update(lights, infos, now, cells);
            return Bad(cells);
        }

        // Range 3 and the 0.6 the shader averages over: 3.6 to each side
        Assert.That(Step(0), Has.Count.EqualTo(2 * 8 * 8));
        Assert.That(Step(0.1), Is.Empty);
        lights[0] = Light(105, 55, red: 0.5f);
        var changed = Step(1);
        Assert.That(changed, Has.Count.EqualTo(64));
        Assert.That(changed, Does.Contain(new Vector2i(101, 51)).And.Contain(new Vector2i(108, 58)));

        // The old place and the new one
        lights[1] = Light(110, 60);
        Assert.That(Step(2), Does.Contain(new Vector2i(118, 60)).And.Contain(new Vector2i(107, 60)));
        lights.RemoveAt(1);
        infos.RemoveAt(1);
        Assert.That(Step(3), Has.Count.EqualTo(64));
        Assert.That(Step(4), Is.Empty);
    }

    [Test]
    public void MovingLightsAreDrawnLiveUntilTheySettle() {
        var cells = Cells(View);
        var sources = new KeptLightSources();
        var lights = new List<StaticLight> { Light(105, 55) };
        var infos = new List<(EntityUid, bool)> { (new EntityUid(1), false) };
        sources.Update(lights, infos, 0, cells);
        Bad(cells);

        var drawn = 0;
        for (var i = 1; i <= 50; i++) {
            lights[0] = Light(105 + i / 32f, 55);
            sources.Update(lights, infos, 1 + i * 0.01, cells);
            drawn += Bad(cells).Count;
            Assert.That(sources.Live, Has.Count.EqualTo(i == 1 ? 0 : 1));
        }

        // Once for the first change, then once without the light
        Assert.That(drawn, Is.LessThanOrEqualTo(2 * 72));
        sources.Update(lights, infos, 1.9, cells);
        Assert.That(sources.Live, Has.Count.EqualTo(1));
        sources.Update(lights, infos, 2.1, cells);
        Assert.That(sources.Live, Is.Empty);
        Assert.That(Bad(cells), Is.Not.Empty);
    }

    [Test]
    public void AnimatedLightsAreNeverKept() {
        var cells = Cells(View);
        var sources = new KeptLightSources();
        var lights = new List<StaticLight> { Light(105, 55) };
        var infos = new List<(EntityUid, bool)> { (new EntityUid(1), true) };
        sources.Update(lights, infos, 0, cells);
        Assert.That(sources.Live, Has.Count.EqualTo(1));
        Assert.That(Bad(cells), Is.Empty);
        sources.Update(lights, infos, 5, cells);
        Assert.That(sources.Live, Has.Count.EqualTo(1));
    }

    [Test]
    public void ChangedWallsRedrawTheLightsInReach() {
        var cells = Cells(View);
        var walls = new KeptLightWalls();
        var lights = new List<StaticLight> { Light(105, 55), Light(118, 64) };
        var box = new Box2i(90, 40, 130, 80);
        var tiles = new bool[box.Width * box.Height];
        int At(int x, int y) => (y - box.Bottom) * box.Width + x - box.Left;

        tiles[At(104, 56)] = true;
        walls.Update(tiles, box, lights, cells);
        Assert.That(Bad(cells), Has.Count.EqualTo(64), "a new wall");
        walls.Update(tiles, box, lights, cells);
        Assert.That(Bad(cells), Is.Empty);

        // The same walls in another box
        box = box.Translated(new Vector2i(8, 0));
        tiles = new bool[box.Width * box.Height];
        tiles[At(104, 56)] = true;
        walls.Update(tiles, box, lights, cells);
        Assert.That(Bad(cells), Is.Empty, "a moved box");

        tiles[At(104, 56)] = false;
        tiles[At(111, 45)] = true;
        walls.Update(tiles, box, lights, cells);
        Assert.That(Bad(cells), Does.Contain(new Vector2i(104, 56)).And.Not.Contain(new Vector2i(118, 64)), "a wall gone");
        walls.Update(Array.Empty<bool>(), default, lights, cells);
        Assert.That(Bad(cells), Is.Empty, "a wall out of every light's reach");
    }
}
