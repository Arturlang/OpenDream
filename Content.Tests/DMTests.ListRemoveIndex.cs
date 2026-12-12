using System;
using System.Diagnostics;
using NUnit.Framework;
using OpenDreamRuntime;
using OpenDreamRuntime.Objects.Types;

namespace Content.Tests;

public sealed partial class DMTests {
    private const int RemoveListSize = 65536;

    private DreamList MakeRemoveList(out DreamValue[] items) {
        var list = _objectTree.CreateList(RemoveListSize);
        items = new DreamValue[RemoveListSize];
        for (int i = 0; i < RemoveListSize; i++) {
            items[i] = new DreamValue(_objectTree.CreateObject(_objectTree.Datum));
            list.AddValue(items[i]);
        }

        return list;
    }

    /// <summary>
    /// L -= item, one by one, on a list of 65k objects (tg's turf reservation): each removal was a scan and a shift
    /// of the whole list. 4096 items in block order from near the front.
    /// </summary>
    [Test]
    public void ListRemoveByValueOnLongListIsFast() {
        TestFiles(System.IO.Path.Join("Sleeping", "New.dm"), DMTestFlags.NoError, -1);
        var list = MakeRemoveList(out var items);
        var removed = new bool[RemoveListSize];
        var order = new int[4096];
        for (int y = 0; y < 64; y++) {
            for (int x = 0; x < 64; x++) {
                order[y * 64 + x] = 1000 + y * 256 + x;
                removed[1000 + y * 256 + x] = true;
            }
        }

        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        foreach (var index in order)
            list.OperatorRemove(items[index]).Dispose();
        watch.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        TestContext.Out.WriteLine($"block: 4096 removals from 65536: {watch.Elapsed.TotalMilliseconds:N1} ms, {allocated / 1024} KiB allocated");

        // The index is gone at the end of the tick
        Assert.That(DreamList.RemovalIndexCount, Is.GreaterThan(0));
        _dreamMan.Update();
        Assert.That(DreamList.RemovalIndexCount, Is.Zero);
        // More removals on the next tick, holes still open
        for (int i = 30000; i < 30100; i++) {
            list.OperatorRemove(items[i]).Dispose();
            removed[i] = true;
        }

        var left = list.CopyToArray();
        Assert.That(left.Length, Is.EqualTo(RemoveListSize - order.Length - 100));
        int at = 0;
        for (int i = 0; i < RemoveListSize; i++) {
            if (!removed[i] && !left[at++].Equals(items[i]))
                Assert.Fail($"item {i} out of order");
        }

        Assert.That(watch.Elapsed.TotalMilliseconds, Is.LessThan(50));
        // One copy of the list into a store that can hold holes, and the index (half an int a slot)
        Assert.That(allocated, Is.LessThan(RemoveListSize * (System.Runtime.CompilerServices.Unsafe.SizeOf<DreamValue>() + 12)));
    }

    /// <summary>Other patterns of removal on a long list, timed for the record (not asserted)</summary>
    [Test]
    public void ListRemovePatternsTimed() {
        TestFiles(System.IO.Path.Join("Sleeping", "New.dm"), DMTestFlags.NoError, -1);
        var random = new Random(7);

        void Time(string name, Action<DreamList, DreamValue[]> run) {
            var best = double.MaxValue;
            for (int round = 0; round < 3; round++) {
                var list = MakeRemoveList(out var items);
                var watch = Stopwatch.StartNew();
                run(list, items);
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
                _dreamMan.Update();
            }

            TestContext.Out.WriteLine($"{name}: {best:N1} ms");
        }

        Time("pop from the end, 4096 (L -= L[L.len])", (list, _) => {
            for (int i = 0; i < 4096; i++) {
                using var last = list.GetValue(new DreamValue(list.GetLength()));
                list.OperatorRemove(last).Dispose();
            }
        });
        Time("front item then read L[1], 4096", (list, items) => {
            for (int i = 0; i < 4096; i++) {
                list.OperatorRemove(items[i * 2]).Dispose();
                list.GetValue(new DreamValue(1)).Dispose();
            }
        });
        Time("random order, 4096", (list, items) => {
            for (int i = 0; i < 4096; i++)
                list.OperatorRemove(items[random.Next(RemoveListSize)]).Dispose();
        });
        Time("if(x in L) L -= x, block, 4096", (list, items) => {
            for (int i = 0; i < 4096; i++) {
                var item = items[1000 + (i >> 6) * 256 + (i & 63)];
                if (list.ContainsValue(item))
                    list.OperatorRemove(item).Dispose();
            }
        });
        Time("16 removals then a read, 256 times", (list, items) => {
            for (int i = 0; i < 4096; i++) {
                list.OperatorRemove(items[1000 + i * 8]).Dispose();
                if ((i & 15) == 15)
                    list.GetValue(new DreamValue(1)).Dispose();
            }
        });
    }
}
