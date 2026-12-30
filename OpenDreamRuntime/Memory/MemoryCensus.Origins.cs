using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.Memory;

// Attributes lists to their holders and creators
public sealed partial class MemoryCensus {
    private enum OriginKind : byte { Var, Global, Proc, Unknown, Before, Engine }

    /// <summary>A holder or creator of lists. Id is a var slot, global id or line number, depending on the kind.</summary>
    private readonly record struct ListOrigin(OriginKind Kind, object? Owner = null, int Id = 0, bool Inside = false);

    private struct ListTally {
        public int Count, Shared;
        public long Items, Bytes;

        public void Add(DreamObject list) {
            var (items, storage) = list is DreamList plain ? plain.MeasureStorage() : ((DreamAssocList)list).MeasureStorage();
            Count++;
            if (list.RefCount > 1)
                Shared++;
            Items += items;
            Bytes += storage + InstanceBytes(list.GetType());
        }

        public void Add(ListTally other) {
            Count += other.Count;
            Shared += other.Shared;
            Items += other.Items;
            Bytes += other.Bytes;
        }
    }

    private static int ReadThreads => Math.Min(Environment.ProcessorCount, 8);

    private static bool IsList(RefType type) => type is RefType.DreamObjectList or RefType.DreamObjectAssocList;

    /// <summary>A growing list in small arrays. Large ones can trigger a blocking GC of a second or more.</summary>
    private sealed class Blocks<T> {
        // Below the 85 KB of the large object heap for items of up to 16 bytes
        public const int Size = 4096;

        private readonly List<T[]> _full = new();
        private T[]? _last;
        private int _lastCount;

        public int BlockCount => _full.Count + (_last != null ? 1 : 0);

        public ArraySegment<T> this[int block] => block < _full.Count ? _full[block] : new ArraySegment<T>(_last!, 0, _lastCount);

        public void Add(T item) {
            if (_last == null || _lastCount == Size) {
                if (_last != null)
                    _full.Add(_last);
                _last = new T[Size];
                _lastCount = 0;
            }

            _last[_lastCount++] = item;
        }
    }

    /// <summary>Tallies by holder id, split up for the same reason as <see cref="Blocks{T}"/></summary>
    private sealed class HolderTallies {
        private readonly Dictionary<uint, ListTally>?[] _parts = new Dictionary<uint, ListTally>?[256];

        public ref ListTally this[uint holder] =>
            ref CollectionsMarshal.GetValueRefOrAddDefault(_parts[holder % 256] ??= new(), holder, out _);

        public IEnumerable<KeyValuePair<uint, ListTally>> All => _parts.Where(part => part != null).SelectMany(part => part!);
    }

    public sealed class ListCounts {
        public required MemoryTable Rows;
        public int Lists;
        public long Items, Bytes;
        /// <summary>Seconds since the mark, or null without one</summary>
        public double? Age;
    }

    /// <summary>
    /// Assigns an id to every var, global and proc that can hold a list. The lowest id wins when a list has several
    /// holders, so vars come before globals and globals before procs. Nested lists are resolved last.
    /// </summary>
    private sealed class HolderIds {
        public const uint Inside = 1u << 31;

        private readonly TreeEntry[] _types;
        // First id of each type, with an end marker
        private readonly uint[] _typeStart;
        private readonly uint _globalStart, _procStart;
        private readonly List<DreamProc> _procs = new();
        private readonly Dictionary<DreamProc, uint> _procIds = new();

        // Holder ids indexed by ref id, 0 if unknown
        private readonly uint[][] _lists, _alists;
        private const int TableShift = 14;

        public HolderIds(TreeEntry[] types, int globals, int lists, int alists) {
            _types = types;
            _typeStart = new uint[types.Length + 1];
            uint next = 1;
            for (var i = 0; i < types.Length; i++) {
                _typeStart[i] = next;
                if (types[i].LiveCount > 0)
                    next += (uint)types[i].ObjectDefinition.VarSlotCount;
            }

            _typeStart[^1] = next;
            _globalStart = next;
            _procStart = next + (uint)globals;
            _lists = MakeTable(lists);
            _alists = MakeTable(alists);
        }

        private static uint[][] MakeTable(int size) {
            var table = new uint[(size >> TableShift) + 1][];
            for (var i = 0; i < table.Length; i++)
                table[i] = new uint[1 << TableShift];
            return table;
        }

        public ref uint Of(DreamObject list) {
            var id = (int)(list.RefId & DreamRefManager.RefIdMask);
            return ref (list is DreamList ? _lists : _alists)[id >> TableShift][id & ((1 << TableShift) - 1)];
        }

        public uint OfGlobal(int global) => _globalStart + (uint)global;

        public uint OfProc(DreamProc proc) {
            if (!_procIds.TryGetValue(proc, out var id)) {
                id = _procStart + (uint)_procs.Count;
                _procs.Add(proc);
                _procIds.Add(proc, id);
            }

            return id;
        }

        public void ClaimVars(DreamObject obj) {
            var slots = obj.HeldSlots;
            var values = obj.HeldValues;
            var definition = obj.ObjectDefinition;
            for (var i = 0; i < slots.Length; i++) {
                if (!IsList(values[i], out var list))
                    continue;

                var type = definition.TreeEntry.Id;
                var id = _typeStart[type] + (uint)definition.VarSlotIndex(slots[i]);
                if (id < _typeStart[type + 1])
                    Claim(list, id);
            }
        }

        /// <summary>Thread safe</summary>
        public void Claim(DreamObject list, uint id) {
            ref var holder = ref Of(list);
            var seen = Volatile.Read(ref holder);
            while (seen == 0 || id < seen) {
                var now = Interlocked.CompareExchange(ref holder, id, seen);
                if (now == seen)
                    return;
                seen = now;
            }
        }

        public ListOrigin Origin(uint id) {
            var inside = (id & Inside) != 0;
            id &= ~Inside;
            if (id >= _procStart)
                return new(OriginKind.Proc, _procs[(int)(id - _procStart)], 0, inside);
            if (id >= _globalStart)
                return new(OriginKind.Global, null, (int)(id - _globalStart), inside);

            // Types without objects have an empty range, so skip to the one that contains the id
            var type = Array.BinarySearch(_typeStart, id);
            if (type < 0)
                type = ~type - 1;
            while (_typeStart[type + 1] == _typeStart[type])
                type++;
            return new(OriginKind.Var, _types[type], (int)(id - _typeStart[type]), inside);
        }
    }

    /// <summary>Per-thread counts, and the nested lists found so far</summary>
    private sealed class HolderPart {
        public ListTally All;
        public readonly HolderTallies Held = new();
        public readonly Blocks<(DreamObject List, uint Holder)> Found = new();

        public void Read(HolderIds ids, DreamObject list) {
            var holder = ids.Of(list);
            if (holder == 0)
                return;

            Held[holder].Add(list);
            holder |= HolderIds.Inside;
            if (list is DreamList plain) {
                foreach (var value in plain.HeldValues)
                    Find(ids, value, holder);
                if (plain.HeldAssoc is not { Count: > 0 } assoc)
                    return;
                foreach (var (_, value) in assoc)
                    Find(ids, value, holder);
            } else {
                foreach (var (key, value) in ((DreamAssocList)list).HeldAssoc) {
                    Find(ids, key, holder);
                    Find(ids, value, holder);
                }
            }
        }

        private void Find(HolderIds ids, DreamValue value, uint holder) {
            if (IsList(value, out var list) && ids.Of(list) == 0)
                Found.Add((list, holder));
        }

    }

    /// <summary>True for a live /list or /alist. Built-in lists like vars and contents are skipped.</summary>
    private static bool IsList(DreamValue value, out DreamObject list) {
        list = null!;
        if (value.Type != DreamValue.DreamValueType.DreamObject || value.GetRawDreamObject() is not { Deleted: false } obj ||
            (obj.GetType() != typeof(DreamList) && obj is not DreamAssocList))
            return false;

        list = obj;
        return true;
    }

    /// <summary>Reads every object. Safe to run in parallel because the game thread waits, see <see cref="MeasureSizes"/>.</summary>
    private Dictionary<ListOrigin, ListTally> CountHolders(out ListTally all) {
        var ids = new HolderIds(_tree.Types, _dream.Globals.Length,
            _refs.GetSlots(RefType.DreamObjectList).Length, _refs.GetSlots(RefType.DreamObjectAssocList).Length);
        _refs.ReadAllParallel(ReadThreads, () => ids, static (ids, obj) => ids.ClaimVars(obj), static _ => { }, static type => !IsList(type));
        for (var i = 0; i < _dream.Globals.Length; i++) {
            if (IsList(_dream.Globals[i], out var list))
                ids.Claim(list, ids.OfGlobal(i));
        }

        foreach (var state in DreamThread.ExecutingHere.Concat(_scheduler.WaitingThreads()).SelectMany(thread => thread.InspectStack())) {
            if (state.Proc is not { } proc)
                continue;

            void Read(DreamValue value) {
                if (IsList(value, out var list) && _refs.Has(list))
                    ids.Claim(list, ids.OfProc(proc));
            }

            Read(state.Result);
            (state as DMProcState)?.ReadHeldValues(Read);
        }

        var sum = new ListTally();
        var held = new HolderTallies();
        var found = new List<Blocks<(DreamObject List, uint Holder)>>();
        void Merge(HolderPart part) {
            sum.Add(part.All);
            foreach (var (holder, tally) in part.Held.All)
                held[holder].Add(tally);
            found.Add(part.Found);
        }

        _refs.ReadAllParallel(ReadThreads, static () => new HolderPart(), (part, list) => {
            part.All.Add(list);
            part.Read(ids, list);
        }, Merge, IsList);

        // Resolve nested lists one level at a time. Anything not reached is unknown.
        while (true) {
            var next = new Blocks<DreamObject>();
            foreach (var blocks in found) {
                for (var i = 0; i < blocks.BlockCount; i++) {
                    foreach (var (list, holder) in blocks[i]) {
                        ref var known = ref ids.Of(list);
                        if (known == 0)
                            next.Add(list);
                        if (known == 0 || holder < known)
                            known = holder;
                    }
                }
            }

            found.Clear();
            if (next.BlockCount == 0)
                break;

            Parallel.For(0, next.BlockCount, new ParallelOptions { MaxDegreeOfParallelism = ReadThreads },
                static () => new HolderPart(), (i, _, part) => {
                    foreach (var list in next[i])
                        part.Read(ids, list);
                    return part;
                }, part => {
                    lock (found) {
                        Merge(part);
                    }
                });
        }

        all = sum;
        var rest = all;
        var counts = new Dictionary<ListOrigin, ListTally>();
        foreach (var (holder, tally) in held.All) {
            counts.Add(ids.Origin(holder), tally);
            rest.Count -= tally.Count;
            rest.Shared -= tally.Shared;
            rest.Items -= tally.Items;
            rest.Bytes -= tally.Bytes;
        }

        if (rest.Count > 0)
            counts.Add(new(OriginKind.Unknown), rest);
        return counts;
    }

    /// <summary>Maps each static var to the type that declares it</summary>
    private Dictionary<int, TreeEntry> GlobalOwners() {
        var owners = new Dictionary<int, TreeEntry>();
        foreach (var type in _tree.Types) {
            var globals = type.ObjectDefinition.GlobalVariables;
            var inherited = type.ParentEntry?.ObjectDefinition.GlobalVariables;
            if (ReferenceEquals(globals, inherited))
                continue;

            foreach (var (name, id) in globals) {
                if (inherited == null || !inherited.TryGetValue(name, out var parentId) || parentId != id)
                    owners.TryAdd(id, type);
            }
        }

        return owners;
    }

    private string HolderName(ListOrigin origin, Dictionary<int, TreeEntry> globalOwners) {
        string name;
        switch (origin.Kind) {
            case OriginKind.Var:
                var type = (TreeEntry)origin.Owner!;
                name = $"{type.Path}.{type.ObjectDefinition.VarSlotNameAt(origin.Id)}";
                break;
            case OriginKind.Global:
                var owner = globalOwners.GetValueOrDefault(origin.Id);
                var path = owner == null || owner == _tree.Root ? "global" : owner.Path;
                name = $"{path}.{_dream.GlobalNames[origin.Id]}";
                break;
            case OriginKind.Proc:
                name = origin.Owner!.ToString()!;
                break;
            default:
                return "unknown";
        }

        return origin.Inside ? $"inside {name}" : name;
    }

    /// <summary>Like <see cref="Matches"/>, but a type path also matches the vars of that type</summary>
    private static bool MatchesOrigin(string name, string? prefix) {
        if (string.IsNullOrEmpty(prefix) || prefix[0] != '/')
            return Matches(name, prefix);
        if (name.StartsWith("inside ", StringComparison.Ordinal))
            name = name["inside ".Length..];

        prefix = prefix.TrimEnd('/');
        return Matches(name, prefix) ||
               (name.StartsWith(prefix, StringComparison.Ordinal) && name[prefix.Length] == '.');
    }

    /// <summary>Lists by holder, or the change since a mark. Null if the mark has no holder counts.</summary>
    public ListCounts? ListHolders(string? prefix, int top, string? since) {
        Mark? mark = null;
        if (since != null && (mark = FindMark(since)) is not { Holders: not null })
            return null;

        var counts = CountHolders(out var all);
        var owners = GlobalOwners();
        var rows = NameOrigins(counts, mark?.Holders, origin => HolderName(origin, owners), prefix);
        MemoryTable table;
        if (mark == null) {
            table = new("holder", "lists", "shared", "items", "kb");
            foreach (var (name, _, now, _) in LargestFirst(rows).Take(top))
                table.Add(name, now.Count, now.Shared, now.Items, now.Bytes / Kb);
        } else {
            table = new("holder", "change", "now", "then", "kb");
            foreach (var (name, _, now, then) in MostGrownFirst(rows).Take(top))
                table.Add(name, now.Count - then, now.Count, then, now.Bytes / Kb);
        }

        return ToCounts(table, all, mark);
    }

    private static ListCounts ToCounts(MemoryTable table, ListTally all, Mark? mark) => new() {
        Rows = table,
        Lists = all.Count,
        Items = all.Items,
        Bytes = all.Bytes,
        Age = mark == null ? null : Stopwatch.GetElapsedTime(mark.Made).TotalSeconds
    };

    private static List<(string Name, ListOrigin Origin, ListTally Now, int Then)> NameOrigins(
        Dictionary<ListOrigin, ListTally> now, Dictionary<ListOrigin, int>? then, Func<ListOrigin, string> getName, string? prefix) {
        var rows = new List<(string, ListOrigin, ListTally, int)>();
        foreach (var origin in then == null ? now.Keys : now.Keys.Union(then.Keys)) {
            var name = getName(origin);
            if (MatchesOrigin(name, prefix))
                rows.Add((name, origin, now.GetValueOrDefault(origin), then?.GetValueOrDefault(origin) ?? 0));
        }

        return rows;
    }

    private static IEnumerable<(string Name, ListOrigin Origin, ListTally Now, int Then)> LargestFirst(
        List<(string Name, ListOrigin Origin, ListTally Now, int Then)> rows) =>
        rows.OrderByDescending(row => row.Now.Bytes).ThenBy(row => row.Name, StringComparer.Ordinal);

    private static IEnumerable<(string Name, ListOrigin Origin, ListTally Now, int Then)> MostGrownFirst(
        List<(string Name, ListOrigin Origin, ListTally Now, int Then)> rows) =>
        rows.Where(row => row.Now.Count != row.Then).OrderByDescending(row => row.Now.Count - row.Then)
            .ThenBy(row => row.Name, StringComparer.Ordinal);

    public bool ListMakersOn => _refs.ListMakers != null;
    public double ListMakersSeconds => _refs.ListMakers is { } makers ? Stopwatch.GetElapsedTime(makers.Started).TotalSeconds : 0;

    public void StartListMakers() => _refs.ListMakers = new ListMakers();
    public void StopListMakers() => _refs.ListMakers = null;

    /// <summary>Resolves each site to its proc and line, and fills in the file names</summary>
    private static ListOrigin[] SiteOrigins(ListMakers makers, Dictionary<ListOrigin, string>? files = null) {
        var origins = new ListOrigin[makers.SiteCount];
        origins[ListMakers.Before] = new(OriginKind.Before);
        origins[ListMakers.Engine] = new(OriginKind.Engine);
        for (var i = ListMakers.Engine + 1; i < origins.Length; i++) {
            var (proc, file, line) = makers.Source(i);
            origins[i] = new(OriginKind.Proc, proc, line);
            files?.TryAdd(origins[i], file);
        }

        return origins;
    }

    /// <summary>Live lists per creator. Cheap, because it only reads the tables.</summary>
    private Dictionary<ListOrigin, int> CountMakers(ListMakers makers) {
        var sites = new int[makers.SiteCount];
        foreach (var type in new[] { RefType.DreamObjectList, RefType.DreamObjectAssocList }) {
            var slots = _refs.GetSlots(type);
            for (var i = 0; i < slots.Length; i++) {
                if (slots[i] is not null)
                    sites[makers.SiteOf(type, i)]++;
            }
        }

        var counts = new Dictionary<ListOrigin, int>();
        var origins = SiteOrigins(makers);
        for (var i = 0; i < sites.Length; i++) {
            if (sites[i] > 0)
                counts[origins[i]] = counts.GetValueOrDefault(origins[i]) + sites[i];
        }

        return counts;
    }

    /// <summary>Lists by creator, or the change since a mark. Null if the mark has no creator counts.</summary>
    public ListCounts? ListsByMaker(string? prefix, int top, string? since) {
        var makers = _refs.ListMakers;
        Mark? mark = null;
        if (since != null) {
            mark = FindMark(since);
            if (makers == null || mark == null || mark.MakersFrom != makers)
                return null;
        }

        string[] columns = mark == null ? ["proc", "line", "lists", "items", "kb"] : ["proc", "line", "change", "now", "then", "kb"];
        var table = new MemoryTable(columns);
        if (makers == null)
            return ToCounts(table, default, null);

        var sites = new ListTally[makers.SiteCount];
        _refs.ReadAllParallel(ReadThreads, () => new ListTally[makers.SiteCount], (part, list) => {
            var type = (RefType)(list.RefId & DreamRefManager.RefTypeMask);
            part[makers.SiteOf(type, (int)(list.RefId & DreamRefManager.RefIdMask))].Add(list);
        }, part => {
            for (var i = 0; i < part.Length; i++)
                sites[i].Add(part[i]);
        }, IsList);

        var all = new ListTally();
        var counts = new Dictionary<ListOrigin, ListTally>();
        var files = new Dictionary<ListOrigin, string>();
        var origins = SiteOrigins(makers, files);
        for (var i = 0; i < sites.Length; i++) {
            if (sites[i].Count == 0)
                continue;
            all.Add(sites[i]);
            CollectionsMarshal.GetValueRefOrAddDefault(counts, origins[i], out _).Add(sites[i]);
        }

        var rows = NameOrigins(counts, mark?.Makers, static origin => origin.Kind switch {
            OriginKind.Before => "before the start",
            OriginKind.Engine => "engine",
            _ => origin.Owner!.ToString()!
        }, prefix);
        string? Line(ListOrigin origin) => files.TryGetValue(origin, out var file) ? $"{file}:{origin.Id}" : null;
        if (mark == null) {
            foreach (var (name, origin, now, _) in LargestFirst(rows).Take(top))
                table.Add(name, Line(origin), now.Count, now.Items, now.Bytes / Kb);
        } else {
            foreach (var (name, origin, now, then) in MostGrownFirst(rows).Take(top))
                table.Add(name, Line(origin), now.Count - then, now.Count, then, now.Bytes / Kb);
        }

        return ToCounts(table, all, mark);
    }
}
