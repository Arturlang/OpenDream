using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenDreamRuntime;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;

namespace Content.Tests;

/// <summary>
/// Lists give back what they don't use, and lists with the same content share one array (MemoryPacker): a third of the
/// server's heap on big maps was empty lists and copies.
/// </summary>
public sealed partial class DMTests {
    private static long BytesFor(int count, Func<object> make) {
        make();
        var kept = new object[count];
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; i++)
            kept[i] = make();
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(kept);
        return bytes / count;
    }

    private void LoadEmptyWorld() => TestFiles(System.IO.Path.Join("Sleeping", "New.dm"), DMTestFlags.NoError, -1);

    [Test]
    public void ListObjectIsSmall() {
        LoadEmptyWorld();
        var empty = BytesFor(2000, () => RuntimeHelpers.GetUninitializedObject(typeof(DreamList)));
        TestContext.Out.WriteLine($"list object: {empty} bytes");
        Assert.That(empty, Is.LessThanOrEqualTo(72)); // was 88

        var one = new DreamValue(1);
        var filled = BytesFor(2000, () => {
            var list = _objectTree.CreateList();
            list.AddValue(one);
            return list;
        });
        TestContext.Out.WriteLine($"list(1): {filled} bytes");
        // No List object between the list and its array
        Assert.That(filled, Is.LessThanOrEqualTo(72 + 24 + Unsafe.SizeOf<DreamValue>() + 24));
    }

    [Test]
    public void PackedListsShareAndTrim() {
        LoadEmptyWorld();
        var lists = new DreamList[1000];
        for (int i = 0; i < lists.Length; i++) {
            lists[i] = _objectTree.CreateList();
            for (int n = 0; n < 5; n++) // Room for 8 by then
                lists[i].AddValue(new DreamValue("item" + n));
            lists[i].SetValue(new DreamValue("item1"), new DreamValue(7));
        }

        long Storage() => lists.Sum(list => list.MeasureStorage().Bytes);
        var before = Storage();
        _dreamMan.MemoryPacker.PackAll();
        TestContext.Out.WriteLine($"{lists.Length} lists: {before} bytes, packed {Storage()}");
        Assert.That(Storage(), Is.Zero); // One array and one table for all
        Assert.That(lists[1].EnumerateValues().First(), Is.EqualTo(new DreamValue("item0")));

        lists[3].SetValue(new DreamValue(2), new DreamValue("changed"));
        lists[4].SetValue(new DreamValue("item1"), new DreamValue(8));
        lists[5].Cut();
        lists[6].Delete();
        for (int i = 0; i < lists.Length; i++) {
            if (i is >= 3 and <= 6)
                continue;
            Assert.That(lists[i].GetLength(), Is.EqualTo(5));
            Assert.That(lists[i].GetValue(new DreamValue(2)), Is.EqualTo(new DreamValue("item1")));
            Assert.That(lists[i].GetValue(new DreamValue("item1")), Is.EqualTo(new DreamValue(7)));
        }

        Assert.That(lists[5].GetLength(), Is.Zero);
        Assert.That(lists[4].GetValue(new DreamValue("item1")), Is.EqualTo(new DreamValue(8)));
    }

    /// <summary>What DM code can tell apart is not shared</summary>
    [Test]
    public void PackedListsKeepWhatDiffers() {
        LoadEmptyWorld();
        DreamList Make(DreamValue value) {
            var list = _objectTree.CreateList();
            list.AddValue(value);
            return list;
        }

        var a = Make(new DreamValue(0f));
        var b = Make(new DreamValue(-0f));
        var c = Make(new DreamValue(_objectTree.CreateList()));
        var d = Make(new DreamValue(_objectTree.CreateList()));
        _dreamMan.MemoryPacker.PackAll();
        Assert.That(BitConverter.SingleToInt32Bits(b.CopyToArray()[0].MustGetValueAsFloat()), Is.EqualTo(BitConverter.SingleToInt32Bits(-0f)));
        Assert.That(BitConverter.SingleToInt32Bits(a.CopyToArray()[0].MustGetValueAsFloat()), Is.Zero);
        Assert.That(c.CopyToArray()[0], Is.Not.EqualTo(d.CopyToArray()[0]));
        Assert.That(a, Is.Not.SameAs(b));
        Assert.That(new DreamValue(a), Is.Not.EqualTo(new DreamValue(Make(new DreamValue(0f)))));
    }

    [Test]
    public void EmptyListInVarIsMadeOnRead() {
        TestFiles(System.IO.Path.Join("List", "LazyEmptyList.dm"), DMTestFlags.NoError, -1);
        Assert.That(_objectTree.TryGetTreeEntry("/datum/holder", out var type));
        var refs = Robust.Shared.IoC.IoCManager.Resolve<DreamRefManager>();
        int Lists() => refs.GetCountOf(RefType.DreamObjectList);

        var before = Lists();
        var holders = new DreamObject[100];
        for (int i = 0; i < holders.Length; i++) {
            holders[i] = _objectTree.CreateObject(type!);
            holders[i].InitSpawn(new());
        }

        // Of six list vars only the one with items has a list
        Assert.That(Lists() - before, Is.EqualTo(holders.Length));

        using (var read = holders[0].GetVariable("a"))
            Assert.That(read.IsDreamObject<DreamList>());
        Assert.That(Lists() - before, Is.EqualTo(holders.Length + 1));

        // Read once and empty: the packer drops it. Not one that the game has a ref() of, or that something holds.
        string refText;
        using (var known = holders[1].GetVariable("a"))
            refText = refs.GetRefString(known);
        var held = holders[2].GetVariable("a");
        _dreamMan.MemoryPacker.PackAll();
        Assert.That(Lists() - before, Is.EqualTo(holders.Length + 2));
        using (var located = refs.LocateRef(refText))
        using (var now = holders[1].GetVariable("a"))
            Assert.That(located, Is.EqualTo(now));
        using (var now = holders[2].GetVariable("a"))
            Assert.That(held, Is.EqualTo(now));
        held.Dispose();

        foreach (var holder in holders)
            holder.Delete();
        Assert.That(Lists() - before, Is.Zero);
    }

    /// <summary>676,000 of 845,000 turfs on a /tg/ map had nothing but one var set to its default</summary>
    [Test]
    public void VarSetToItsDefaultIsNotStored() {
        TestFiles(System.IO.Path.Join("List", "LazyEmptyList.dm"), DMTestFlags.NoError, -1);
        Assert.That(_objectTree.TryGetTreeEntry("/datum/holder", out var type));
        var obj = _objectTree.CreateObject(type!);
        long Bytes() => obj.MeasureVars().Vars;

        obj.SetVariable("e", DreamValue.Null);
        Assert.That(Bytes(), Is.Zero);
        obj.SetVariable("e", new DreamValue(0)); // Not null for DM
        Assert.That(Bytes(), Is.GreaterThan(0));
        using (var zero = obj.GetVariable("e"))
            Assert.That(zero, Is.EqualTo(new DreamValue(0)));
        obj.SetVariable("e", DreamValue.Null);
        using (var none = obj.GetVariable("e"))
            Assert.That(none.IsNull);
        _dreamMan.MemoryPacker.PackAll();
        Assert.That(Bytes(), Is.Zero);
        using (var none = obj.GetVariable("e"))
            Assert.That(none.IsNull);
        obj.Delete();
    }

    /// <summary>Objects with the same vars share them, and a change to one never shows in another</summary>
    [Test]
    public void SharedVarsNeverSeeEachOther() {
        TestFiles(System.IO.Path.Join("List", "LazyEmptyList.dm"), DMTestFlags.NoError, -1);
        Assert.That(_objectTree.TryGetTreeEntry("/datum/holder", out var type));
        string[] names = ["a", "b", "c", "d", "e", "filled"];
        var random = new Random(5);
        var target = _objectTree.CreateObject(_objectTree.Datum);
        DreamValue[] values = [new(1), new(2), new("text"), new(target), DreamValue.Null];
        var objects = new DreamObject[60];
        var models = new DreamValue[objects.Length, names.Length];
        for (int i = 0; i < objects.Length; i++) {
            objects[i] = _objectTree.CreateObject(type!);
            for (int n = 0; n < names.Length; n++) {
                models[i, n] = values[(i % 3 + n) % values.Length];
                objects[i].SetVariable(names[n], models[i, n]);
            }
        }

        var shared = 0;
        for (int step = 0; step < 2000; step++) {
            if (step % 100 == 0) {
                _dreamMan.MemoryPacker.PackAll();
                shared += _dreamMan.MemoryPacker.LastPass.SharedVars;
            }

            var (at, name) = (random.Next(objects.Length), random.Next(names.Length));
            models[at, name] = values[random.Next(values.Length)];
            objects[at].SetVariable(names[name], models[at, name]);
            for (int i = 0; i < objects.Length; i++) {
                for (int n = 0; n < names.Length; n++) {
                    using var value = objects[i].GetVariable(names[n]);
                    if (!value.Equals(models[i, n]))
                        Assert.Fail($"step {step}: {names[n]} of {i} is {value}, not {models[i, n]}");
                }
            }
        }

        Assert.That(shared, Is.GreaterThan(50));
        foreach (var obj in objects)
            obj.Delete();
        Assert.That(target.RefCount, Is.EqualTo(1));
    }

    /// <summary>A list that is made on the first read is made for that object only</summary>
    [Test]
    public void SharedVarsMakeListsApart() {
        TestFiles(System.IO.Path.Join("List", "LazyEmptyList.dm"), DMTestFlags.NoError, -1);
        Assert.That(_objectTree.TryGetTreeEntry("/datum/holder", out var type));
        var objects = new DreamObject[20];
        for (int i = 0; i < objects.Length; i++) {
            objects[i] = _objectTree.CreateObject(type!);
            objects[i].InitSpawn(new());
            objects[i].SetVariable("filled", DreamValue.Null);
        }

        _dreamMan.MemoryPacker.PackAll();
        Assert.That(_dreamMan.MemoryPacker.LastPass.SharedVars, Is.GreaterThanOrEqualTo(objects.Length - 1));
        using var first = objects[0].GetVariable("a");
        first.MustGetValueAsDreamList().AddValue(new DreamValue(1));
        using var second = objects[1].GetVariable("a");
        Assert.That(second, Is.Not.EqualTo(first));
        Assert.That(second.MustGetValueAsDreamList().GetLength(), Is.Zero);
        using var again = objects[0].GetVariable("a");
        Assert.That(again, Is.EqualTo(first));
        foreach (var obj in objects)
            obj.Delete();
        Assert.That(first.MustGetValueAsDreamList().RefCount, Is.EqualTo(2)); // first and again
    }

    /// <summary>contents, overlays, vis_contents and vars make a list on the first read. It goes when nobody holds it.</summary>
    [Test]
    public void IdleListsOfObjectsAreDropped() {
        LoadEmptyWorld();
        var refs = Robust.Shared.IoC.IoCManager.Resolve<DreamRefManager>();
        Assert.That(_objectTree.TryGetTreeEntry("/obj", out var type));
        string[] names = ["contents", "overlays", "vis_contents", "vars"];
        var objects = new DreamObject[50];
        var before = refs.GetCountOf(RefType.DreamObjectSpecialList);
        for (int i = 0; i < objects.Length; i++) {
            objects[i] = _objectTree.CreateObject(type!);
            foreach (var name in names)
                objects[i].GetVariable(name).Dispose();
        }

        int Made() => refs.GetCountOf(RefType.DreamObjectSpecialList) - before;
        Assert.That(Made(), Is.EqualTo(objects.Length * names.Length));
        var held = objects[0].GetVariable("contents");
        string refText;
        using (var known = objects[1].GetVariable("vars"))
            refText = refs.GetRefString(known);
        var inside = _objectTree.CreateObject(type!);
        inside.SetVariable("loc", new DreamValue(objects[0]));

        _dreamMan.MemoryPacker.PackAll();
        Assert.That(Made(), Is.EqualTo(2));
        using (var again = objects[0].GetVariable("contents"))
            Assert.That(again, Is.EqualTo(held));
        using (var located = refs.LocateRef(refText))
        using (var vars = objects[1].GetVariable("vars"))
            Assert.That(located, Is.EqualTo(vars));

        held.Dispose();
        _dreamMan.MemoryPacker.PackAll();
        using (var made = objects[0].GetVariable("contents")) {
            Assert.That(made.MustGetValueAsDreamList().GetLength(), Is.EqualTo(1));
            using var first = made.MustGetValueAsDreamList().GetValue(new DreamValue(1));
            Assert.That(first, Is.EqualTo(new DreamValue(inside)));
        }

        foreach (var obj in objects)
            obj.Delete();
        Assert.That(inside.Deleted);
        Assert.That(Made(), Is.Zero);
    }

    /// <summary>mutable_appearances with the same look share it, and a change to one never shows in another</summary>
    [Test]
    public void SharedLooksNeverSeeEachOther() {
        LoadEmptyWorld();
        var objects = new DreamObjectImage[40];
        for (int i = 0; i < objects.Length; i++) {
            objects[i] = (DreamObjectImage)_objectTree.CreateObject(_objectTree.MutableAppearance);
            objects[i].InitSpawn(new());
            objects[i].SetVariable("icon_state", new DreamValue("s" + i % 2));
        }

        void Check(int at, string state, float layer) {
            using var icon = objects[at].GetVariable("icon_state");
            using var read = objects[at].GetVariable("layer");
            Assert.That(icon, Is.EqualTo(new DreamValue(state)), $"{at}");
            Assert.That(read, Is.EqualTo(new DreamValue(layer)), $"{at}");
        }

        _dreamMan.MemoryPacker.PackAll();
        Assert.That(_dreamMan.MemoryPacker.LastPass.SharedLooks, Is.EqualTo(objects.Length - 2));
        objects[0].SetVariable("layer", new DreamValue(7));
        objects[3].Delete();
        for (int i = 1; i < objects.Length; i++) {
            if (i != 3)
                Check(i, "s" + i % 2, -1);
        }

        Check(0, "s0", 7);
        _dreamMan.MemoryPacker.PackAll();
        objects[2].SetVariable("icon_state", new DreamValue("other"));
        Check(0, "s0", 7);
        Check(2, "other", -1);
        Check(4, "s0", -1);
        foreach (var obj in objects) {
            if (!obj.Deleted)
                obj.Delete();
        }
    }

    /// <summary>One array of which vars are set for all objects of a type, whatever the values</summary>
    [Test]
    public void ObjectsShareWhichVarsAreSet() {
        TestFiles(System.IO.Path.Join("List", "LazyEmptyList.dm"), DMTestFlags.NoError, -1);
        Assert.That(_objectTree.TryGetTreeEntry("/datum/holder", out var type));
        var objects = new DreamObject[30];
        for (int i = 0; i < objects.Length; i++) {
            objects[i] = _objectTree.CreateObject(type!);
            foreach (var name in new[] { "a", "b", "c" })
                objects[i].SetVariable(name, new DreamValue(name + i));
        }

        long Bytes() => objects.Sum(obj => obj.MeasureVars().Vars);
        var before = Bytes();
        _dreamMan.MemoryPacker.PackAll();
        TestContext.Out.WriteLine($"vars of {objects.Length} objects: {before} bytes, packed {Bytes()}");
        Assert.That(Bytes(), Is.EqualTo(objects.Length * (24L + 3 * Unsafe.SizeOf<DreamValue>())));

        // A var more for one, and all of them again for another
        objects[4].SetVariable("d", new DreamValue(1));
        objects[5].SetVariable("b", new DreamValue(2));
        for (int i = 0; i < objects.Length; i++) {
            foreach (var name in new[] { "a", "b", "c" }) {
                using var value = objects[i].GetVariable(name);
                Assert.That(value, Is.EqualTo(i == 5 && name == "b" ? new DreamValue(2) : new DreamValue(name + i)));
            }

            using var d = objects[i].GetVariable("d");
            Assert.That(d.IsNull, Is.EqualTo(i != 4));
            objects[i].Delete();
        }
    }

    private sealed class ListModel {
        public readonly List<DreamValue> Items = new();
        public readonly List<(DreamValue Key, DreamValue Value)> Assoc = new();

        public void Drop(DreamValue key) => Assoc.RemoveAll(pair => pair.Key.Equals(key));

        public void Set(DreamValue key, DreamValue value) {
            var index = Assoc.FindIndex(pair => pair.Key.Equals(key));
            if (index >= 0) {
                Assoc[index] = (key, value);
                return;
            }

            if (!Items.Contains(key))
                Items.Add(key);
            Assoc.Add((key, value));
        }
    }

    /// <summary>
    /// Random changes to many lists that share storage, against plain copies of each. A change to one must never show
    /// in another, and each list counts its own references.
    /// </summary>
    [Test]
    public void SharedListsNeverSeeEachOther([Values(1, 2, 3)] int seed) {
        LoadEmptyWorld();
        var random = new Random(seed);
        var objects = new DreamObject[12];
        for (int i = 0; i < objects.Length; i++)
            objects[i] = _objectTree.CreateObject(_objectTree.Datum);
        var values = objects.Select(obj => new DreamValue(obj)).Concat(Enumerable.Range(0, 8).Select(i => new DreamValue("t" + i))).ToArray();
        DreamValue Any() => random.Next(4) == 0 ? new DreamValue(random.Next(5)) : values[random.Next(values.Length)];
        DreamValue AnyKey() => values[random.Next(values.Length)];

        var lists = new List<(DreamList List, ListModel Model)>();
        for (int i = 0; i < 120; i++) {
            var made = (List: _objectTree.CreateList(), Model: new ListModel());
            // A few kinds of content, so that most have a twin. Some are long: those have counts and holes.
            var kind = i % 6;
            for (int n = 0; n < (kind == 5 ? 1500 : kind == 4 ? 80 : kind * 2); n++) {
                made.List.AddValue(values[n % values.Length]);
                made.Model.Items.Add(values[n % values.Length]);
            }

            if (kind is 2 or 3 or 4) {
                made.List.SetValue(values[1], values[2]);
                made.Model.Set(values[1], values[2]);
            }

            lists.Add(made);
        }

        void Check((DreamList List, ListModel Model) entry, string after) {
            var items = entry.List.CopyToArray();
            if (!items.SequenceEqual(entry.Model.Items))
                Assert.Fail($"{after}: {string.Join(",", items)} is not {string.Join(",", entry.Model.Items)}");
            var assoc = entry.List.GetAssociativeValues();
            Assert.That(assoc.Count, Is.EqualTo(entry.Model.Assoc.Count), after);
            foreach (var (key, value) in entry.Model.Assoc)
                Assert.That(assoc[key], Is.EqualTo(value), after);
        }

        var shared = 0;
        for (int step = 0; step < 6000; step++) {
            if (step % 250 == 0) {
                _dreamMan.MemoryPacker.PackAll();
                shared += _dreamMan.MemoryPacker.LastPass.SharedItems;
                foreach (var entry in lists)
                    Check(entry, $"step {step}, packed");
            }

            var at = random.Next(lists.Count);
            var (list, model) = lists[at];
            var count = model.Items.Count;
            var op = random.Next(14);
            switch (op) {
                case 0 or 1: {
                    var value = Any();
                    list.AddValue(value);
                    model.Items.Add(value);
                    break;
                }
                case 2 or 3: {
                    var value = Any();
                    list.OperatorRemove(value).Dispose();
                    var index = model.Items.LastIndexOf(value);
                    if (index >= 0) {
                        model.Items.RemoveAt(index);
                        model.Drop(value);
                    }

                    break;
                }
                case 4: {
                    var value = Any();
                    var index = random.Next(count + 1);
                    list.Insert(index + 1, value);
                    model.Items.Insert(index, value);
                    break;
                }
                case 5 or 6 when count > 0: {
                    var value = Any();
                    var index = random.Next(count);
                    list.SetValue(new DreamValue(index + 1), value);
                    model.Drop(model.Items[index]);
                    model.Items[index] = value;
                    break;
                }
                case 7 or 8: {
                    var (key, value) = (AnyKey(), Any());
                    list.SetValue(key, value);
                    model.Set(key, value);
                    break;
                }
                case 9: {
                    var start = random.Next(count + 1);
                    var cut = Math.Min(random.Next(4), count - start);
                    if (cut == 0)
                        break;
                    list.Cut(start + 1, start + cut + 1);
                    foreach (var value in model.Items.GetRange(start, cut))
                        model.Drop(value);
                    model.Items.RemoveRange(start, cut);
                    break;
                }
                case 10 when count > 1: {
                    var (a, b) = (random.Next(count), random.Next(count));
                    list.Swap(a + 1, b + 1);
                    (model.Items[a], model.Items[b]) = (model.Items[b], model.Items[a]);
                    break;
                }
                case 11: {
                    // A copy of another list in place of this one, so that there are always twins
                    var from = lists[random.Next(lists.Count)];
                    var copy = (DreamList)from.List.CreateCopy();
                    list.DecRef();
                    lists[at] = (copy, new ListModel());
                    lists[at].Model.Items.AddRange(from.Model.Items);
                    lists[at].Model.Assoc.AddRange(from.Model.Assoc);
                    break;
                }
                case 12: {
                    var value = Any();
                    Assert.That(list.ContainsValue(value), Is.EqualTo(model.Items.Contains(value)));
                    Assert.That(list.FindValue(value), Is.EqualTo(model.Items.IndexOf(value) + 1));
                    break;
                }
                case 13 when random.Next(8) == 0: {
                    list.Cut();
                    foreach (var value in model.Items)
                        model.Drop(value);
                    model.Items.Clear();
                    break;
                }
            }

            Check(lists[at], $"step {step}, op {op}");
            if (step % 50 == 0) {
                foreach (var entry in lists)
                    Check(entry, $"step {step}, op {op} on list {at}");
            }
        }

        Assert.That(shared, Is.GreaterThan(200));
        foreach (var (list, _) in lists)
            list.DecRef();
        foreach (var obj in objects)
            Assert.That(obj.RefCount, Is.EqualTo(1));
    }
}
