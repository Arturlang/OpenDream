using NUnit.Framework;
using OpenDreamRuntime;
using OpenDreamRuntime.Objects.Types;

namespace Content.Tests;

/// <summary>
/// PERF-48: the list pool kept the storage of deleted large lists, up to 256 of any size: 80 MB idle on /tg/.
/// It keeps up to opendream.list_pool_max_mb now, no list over a quarter of it.
/// </summary>
public sealed partial class DMTests {
    [Test]
    public void ListPoolKeepsNoHugeStorage() {
        TestFiles(System.IO.Path.Join("Sleeping", "New.dm"), DMTestFlags.NoError, -1);
        var before = DreamList.PooledItems;
        for (int n = 0; n < 4; n++) {
            var list = _objectTree.CreateList(1_000_000);
            for (int i = 0; i < 1_000_000; i++)
                list.AddValue(DreamValue.Null);
            list.Delete();
        }

        // 16 MB of storage each: none kept
        Assert.That(DreamList.PooledItems - before, Is.LessThanOrEqualTo(0));

        for (int n = 0; n < 64; n++) {
            var list = _objectTree.CreateList(4096);
            for (int i = 0; i < 4096; i++)
                list.AddValue(DreamValue.Null);
            list.Delete();
        }

        // Small enough lists are still kept, within the total
        Assert.That(DreamList.PooledItems, Is.GreaterThan(0));
        Assert.That(DreamList.PooledItems * 16, Is.LessThanOrEqualTo(8L * 1024 * 1024));
    }
}
