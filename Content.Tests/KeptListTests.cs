using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenDreamClient.Rendering;
using Robust.Shared.Maths;

namespace Content.Tests;

[TestFixture]
public sealed class KeptListTests {
    private sealed class Item(int key, int id) : IComparable<Item> {
        public readonly int Key = key, Id = id;
        public bool Gone;

        public int CompareTo(Item? other) {
            var val = Key.CompareTo(other!.Key);
            return val != 0 ? val : Id.CompareTo(other.Id);
        }
    }

    // Many changes to one list: each time the same items in the same order as a full sort
    [Test]
    public void PatchIsAFullSort([Values(1, 2, 3)] int seed, [Values(0, 1, 40, 400)] int start) {
        var random = new Random(seed);
        var id = 0;
        Item Make() => new(random.Next(50), id++);
        var list = Enumerable.Range(0, start).Select(_ => Make()).ToList();
        list.Sort();
        var scratch = new List<Item>();
        for (var step = 0; step < 60; step++) {
            var all = list.ToList();
            var gone = 0;
            foreach (var item in list) {
                item.Gone = random.Next(10) == 0;
                gone += item.Gone ? 1 : 0;
            }

            var added = Enumerable.Range(0, random.Next(20)).Select(_ => Make()).ToList();
            added.Sort();
            var removed = new List<Item>();
            var want = all.Where(i => !i.Gone).Concat(added).ToList();
            want.Sort();
            SortedLists.Patch(list, added, gone > 0 ? i => i.Gone : null, removed, scratch);

            Assert.That(list, Is.EqualTo(want));
            Assert.That(removed, Is.EqualTo(all.Where(i => i.Gone)));
        }
    }

    [Test]
    public void MergeOfAnyLengths([Values(0, 1, 7, 300)] int many, [Values(0, 1, 7, 300)] int few) {
        var random = new Random(many * 1000 + few);
        var id = 0;
        var a = Enumerable.Range(0, many).Select(_ => new Item(random.Next(30), id++)).ToList();
        var b = Enumerable.Range(0, few).Select(_ => new Item(random.Next(30), id++)).ToList();
        a.Sort();
        b.Sort();
        var want = a.Concat(b).ToList();
        want.Sort();
        var into = new List<Item> { new(1, -1) };
        SortedLists.Merge(a, b, into);
        Assert.That(into, Is.EqualTo(want));
    }

    // A change reaches its own chunk of its own level only
    [Test]
    public void MarkReachesOneChunk() {
        var marks = new TileMarks();
        marks.Mark(new Vector2i(8, 15), 2);
        for (var x = -1; x <= 3; x++) {
            for (var y = -1; y <= 3; y++) {
                for (var z = 1; z <= 3; z++) {
                    var want = x == 1 && y == 1 && z == 2 ? 1 : 0;
                    Assert.That(marks.Count(new Vector2i(x, y), z), Is.EqualTo(want), $"{x},{y},{z}");
                }
            }
        }

        marks.Mark(new Vector2i(15, 8), 2);
        Assert.That(marks.Count(new Vector2i(1, 1), 2), Is.EqualTo(2));
    }

    [Test]
    public void MouseMapColorsAreAllDifferent() {
        var seen = new HashSet<int>();
        for (var number = 1; number <= 200000; number++) {
            var color = MouseMapColor.Of(number);
            var bits = color.RByte | color.GByte << 8 | color.BByte << 16;
            Assert.That(bits, Is.Not.Zero);
            Assert.That(seen.Add(bits), $"number {number}");
        }
    }

    // Also west and south of the origin: one index a tile in each chunk
    [Test]
    public void TilesHaveOneChunkAndIndex() {
        var seen = new HashSet<(Vector2i, int)>();
        for (var x = -16; x < 16; x++) {
            for (var y = -16; y < 16; y++) {
                var tile = new Vector2i(x, y);
                var chunk = TileMarks.ChunkOf(tile);
                var index = TileMarks.IndexOf(tile);
                Assert.That(index, Is.InRange(0, 63));
                Assert.That(chunk * TileMarks.ChunkSize + new Vector2i(index & 7, index >> 3), Is.EqualTo(tile));
                Assert.That(seen.Add((chunk, index)));
            }
        }
    }
}
