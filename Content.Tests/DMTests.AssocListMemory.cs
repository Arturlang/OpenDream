using System;
using NUnit.Framework;
using OpenDreamRuntime;
using OpenDreamRuntime.Objects.Types;

namespace Content.Tests;

/// <summary>
/// A /tg/ round holds 1.4M assoc lists, most with 1-4 keys. A Dictionary for each cost about 260 bytes for one key,
/// 570 MB of a 3.4 GB heap.
/// </summary>
public sealed partial class DMTests {
    private const int AssocLists = 2000;

    [Test]
    public void OneKeyAssocListIsSmall() {
        TestFiles(System.IO.Path.Join("Sleeping", "New.dm"), DMTestFlags.NoError, -1);
        var key = new DreamValue("key");
        var lists = new DreamList[AssocLists];
        for (int i = 0; i < AssocLists; i++)
            lists[i] = _objectTree.CreateList();
        lists[0].SetValue(key, new DreamValue(1));

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 1; i < AssocLists; i++)
            lists[i].SetValue(key, new DreamValue(i));
        var perList = (GC.GetAllocatedBytesForCurrentThread() - before) / (AssocLists - 1);
        TestContext.Out.WriteLine($"one key: {perList} bytes a list");

        // The key's slot in the values (72 bytes) and the association. 392 with a Dictionary, 200 now.
        Assert.That(perList, Is.LessThanOrEqualTo(240));
        Assert.That(lists[5].AssocIsSmall, Is.True);
        using var read = lists[5].GetValue(key);
        Assert.That(read, Is.EqualTo(new DreamValue(5)));
    }

    [Test]
    public void AssocListKeepsKeysPastSmallForm() {
        TestFiles(System.IO.Path.Join("Sleeping", "New.dm"), DMTestFlags.NoError, -1);
        var list = _objectTree.CreateList();
        for (int i = 0; i < 12; i++)
            list.SetValue(new DreamValue("k" + i), new DreamValue(i));

        Assert.That(list.AssocIsSmall, Is.False);
        Assert.That(list.GetAssociativeValues().Count, Is.EqualTo(12));
        for (int i = 0; i < 12; i++) {
            using var value = list.GetValue(new DreamValue("k" + i));
            Assert.That(value, Is.EqualTo(new DreamValue(i)));
        }

        list.RemoveValue(new DreamValue("k3"));
        using (var gone = list.GetValue(new DreamValue("k3")))
            Assert.That(gone.IsNull, Is.True);
        Assert.That(list.GetLength(), Is.EqualTo(11));
    }

    [Test]
    public void SmallAssocListRemoveKeepsOrder() {
        TestFiles(System.IO.Path.Join("Sleeping", "New.dm"), DMTestFlags.NoError, -1);
        var list = _objectTree.CreateList();
        for (int i = 0; i < 5; i++)
            list.SetValue(new DreamValue("k" + i), new DreamValue(i));
        list.RemoveValue(new DreamValue("k1"));
        list.SetValue(new DreamValue("k2"), new DreamValue(20));

        Assert.That(list.AssocIsSmall, Is.True);
        var keys = string.Join(",", System.Linq.Enumerable.Select(list.GetAssociativeValues(), pair => pair.Key.MustGetValueAsString()));
        Assert.That(keys, Is.EqualTo("k0,k2,k3,k4"));
        using var value = list.GetValue(new DreamValue("k2"));
        Assert.That(value, Is.EqualTo(new DreamValue(20)));
    }

    /// <summary>As with a Dictionary: the key of a deleted object is found by no key, null too, and still counts</summary>
    [Test]
    public void DeletedObjectKeyMatchesNothing() {
        TestFiles(System.IO.Path.Join("Sleeping", "New.dm"), DMTestFlags.NoError, -1);
        foreach (var extraKeys in new[] { 2, 12 }) {
            var list = _objectTree.CreateList();
            var obj = _objectTree.CreateObject(_objectTree.Datum);
            list.SetValue(new DreamValue(obj), new DreamValue(7));
            obj.Delete();
            for (int i = 0; i < extraKeys; i++)
                list.SetValue(new DreamValue("k" + i), new DreamValue(i));

            using (var byNull = list.GetValue(DreamValue.Null))
                Assert.That(byNull.IsNull, Is.True, $"{extraKeys} more keys");
            Assert.That(list.ContainsKey(DreamValue.Null), Is.False);
            Assert.That(list.GetAssociativeValues().Count, Is.EqualTo(extraKeys + 1));

            list.SetValue(DreamValue.Null, new DreamValue(9));
            using var nullValue = list.GetValue(DreamValue.Null);
            Assert.That(nullValue, Is.EqualTo(new DreamValue(9)));
            Assert.That(list.GetAssociativeValues().Count, Is.EqualTo(extraKeys + 2));
        }
    }
}
