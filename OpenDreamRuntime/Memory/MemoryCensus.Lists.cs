using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;

namespace OpenDreamRuntime.Memory;

public sealed partial class MemoryCensus {
    /// <summary>Counts of some lists, or of some var sets</summary>
    private struct ListSum {
        public int Count, Empty, Repeats;
        public long Items, Slots, Bytes, RepeatBytes;

        public void Add(int items, int slots, long bytes) {
            Count++;
            if (items == 0)
                Empty++;
            Items += items;
            Slots += slots;
            Bytes += bytes;
        }
    }

    private sealed class ListCensus {
        public readonly Dictionary<string, ListSum> Kinds = new();
        /// <summary>Lists that only a var holds, by the type and slot of the var; with those only they hold</summary>
        public readonly Dictionary<(DreamObjectDefinition Type, int Slot), (ListSum Own, ListSum Inside)> Owners = new();
        public ListSum VarSets, Defaults;
        public int NotMade;
        public readonly Dictionary<(DreamObjectDefinition Type, int Slot), int> DefaultVars = new();
        /// <summary>Content hash to copies seen</summary>
        public readonly HashSet<ulong> Contents = new(), Sets = new();
    }

    /// <summary>What the heap has from the system and what is free in it, as of the last collection of any kind</summary>
    private static void AppendHeap(StringBuilder text) {
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        var table = new MemoryTable("generation", "mb", "free_mb");
        string[] names = ["gen0", "gen1", "gen2", "large", "pinned"];
        for (var i = 0; i < info.GenerationInfo.Length && i < names.Length; i++)
            table.Add(names[i], info.GenerationInfo[i].SizeAfterBytes / Mb, info.GenerationInfo[i].FragmentationAfterBytes / Mb);
        table.Add("all", info.HeapSizeBytes / Mb, info.FragmentedBytes / Mb);
        table.Add("committed", info.TotalCommittedBytes / Mb, null);
        text.Append("\n== heap\n");
        table.AppendText(text);
        text.Append($"{(System.Runtime.GCSettings.IsServerGC ? "server" : "workstation")} GC: ")
            .AppendJoin(", ", GC.GetConfigurationVariables().Select(setting => $"{setting.Key} {setting.Value}")).Append('\n');
    }

    /// <summary>Reads every object and list on this thread, a second or more on a big map</summary>
    private void AppendLists(StringBuilder text, int top) {
        var census = new ListCensus();
        _refs.ReadAllParallel(1, () => census, ReadLists, static _ => { });

        var kinds = new MemoryTable("kind", "count", "empty", "items", "slots", "kb", "repeats", "repeats_kb");
        foreach (var (kind, sum) in census.Kinds.OrderByDescending(row => row.Value.Bytes))
            kinds.Add(kind, sum.Count, sum.Empty, sum.Items, sum.Slots, sum.Bytes / Kb, sum.Repeats, sum.RepeatBytes / Kb);
        text.Append("\n== lists by kind (repeats: the same content as another one)\n");
        kinds.AppendText(text);
        var pass = _dream.MemoryPacker.LastPass;
        text.Append($"last pass of the packer: {pass.SharedItems} lists and {pass.SharedAssocs} tables of associations shared, " +
                    $"vars of {pass.SharedVars} objects and looks of {pass.SharedLooks} mutable appearances shared, {pass.DroppedLists} empty or idle lists dropped, {pass.Ms:0} ms of work, {_dream.MemoryPacker.Passes} passes\n");

        var owners = new MemoryTable("var", "lists", "empty", "items", "slots", "kb", "inside", "inside_empty", "inside_kb");
        var rows = census.Owners.OrderByDescending(row => row.Value.Own.Bytes + row.Value.Inside.Bytes);
        foreach (var ((type, slot), (own, inside)) in top > 0 ? rows.Take(top) : rows)
            owners.Add($"{type.Type}.{type.GetVarSlotName(slot)}", own.Count, own.Empty, own.Items, own.Slots, own.Bytes / Kb,
                inside.Count, inside.Empty, inside.Bytes / Kb);
        text.Append($"\n== lists that only one var holds ({census.Owners.Values.Sum(row => (long)row.Own.Count)}), and the lists only those hold\n");
        owners.AppendText(text);

        var stored = new MemoryTable("name", "objects", "values", "slots", "kb");
        stored.Add("vars set", census.VarSets.Count, census.VarSets.Items, census.VarSets.Slots, census.VarSets.Bytes / Kb);
        stored.Add("same set as another object", census.VarSets.Repeats, null, null, census.VarSets.RepeatBytes / Kb);
        stored.Add("set to the default of the type", null, census.Defaults.Items, null, census.Defaults.Bytes / Kb);
        stored.Add("empty lists that nothing has read yet", null, census.NotMade, null, null);
        text.Append("\n== vars set on objects\n");
        stored.AppendText(text);
        text.Append("most set to their default: ").AppendJoin(", ", census.DefaultVars.OrderByDescending(row => row.Value).Take(30)
            .Select(row => $"{row.Key.Type.Type}.{row.Key.Type.GetVarSlotName(row.Key.Slot)} {row.Value}")).Append('\n');
    }

    private static void ReadLists(ListCensus census, DreamObject obj) {
        if (obj is DreamList or DreamAssocList) {
            var (hash, items, slots, kind) = obj is DreamList list ? list.ReadContent() : ((DreamAssocList)obj).ReadContent();
            ref var sum = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(census.Kinds, kind, out _);
            var bytes = ListBytes(obj);
            sum.Add(items, slots, bytes);
            if (items > 0 && !census.Contents.Add(hash)) {
                sum.Repeats++;
                sum.RepeatBytes += bytes;
            }

            return;
        }

        var (setHash, count, capacity) = obj.ReadStoredVars((slot, value, isDefault) => {
            if (isDefault) {
                census.Defaults.Items++;
                census.Defaults.Bytes += sizeof(int) + Unsafe.SizeOf<DreamValue>();
                System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(census.DefaultVars, (obj.ObjectDefinition, slot), out _)++;
            }

            if (value.Type == 0)
                census.NotMade++;
            if (!OnlyHeldHere(value))
                return;
            ref var owner = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(census.Owners, (obj.ObjectDefinition, slot), out _);
            AddOwned(ref owner.Own, ref owner.Inside, value.GetRawDreamObject()!, 0);
        });
        if (capacity == 0)
            return;

        var setBytes = obj.MeasureVars().Vars;
        census.VarSets.Add(count, capacity, setBytes);
        if (count > 0 && !census.Sets.Add(setHash)) {
            census.VarSets.Repeats++;
            census.VarSets.RepeatBytes += setBytes;
        }
    }

    private static bool OnlyHeldHere(DreamValue value) =>
        value.Type == DreamValue.DreamValueType.DreamObject && value.GetRawDreamObject() is DreamList or DreamAssocList &&
        value.GetRawDreamObject()!.RefCount == 1;

    private static void AddOwned(ref ListSum own, ref ListSum inside, DreamObject obj, int depth) {
        var (_, items, slots, _) = obj is DreamList list ? list.ReadContent() : ((DreamAssocList)obj).ReadContent();
        own.Add(items, slots, ListBytes(obj));
        if (depth > 8 || (obj is DreamList && obj.GetType() != typeof(DreamList)))
            return;

        foreach (var (key, assoc) in ((IDreamList)obj).EnumerateAssocValues()) {
            if (OnlyHeldHere(key))
                AddOwned(ref inside, ref inside, key.GetRawDreamObject()!, depth + 1);
            if (OnlyHeldHere(assoc))
                AddOwned(ref inside, ref inside, assoc.GetRawDreamObject()!, depth + 1);
        }
    }

    private static long ListBytes(DreamObject obj) {
        var storage = obj is DreamList list ? list.MeasureStorage().Bytes : ((DreamAssocList)obj).MeasureStorage().Bytes;
        return InstanceBytes(obj.GetType()) + obj.MeasureVars().Vars + storage;
    }

    /// <summary>For content hashes: 64 bits, so that two of a few million different contents don't meet</summary>
    internal static ulong Mix(ulong hash, ulong part) {
        hash = (hash ^ part) * 0x9E3779B97F4A7C15;
        return hash ^ (hash >> 32);
    }
}
