using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using JetBrains.Annotations;
using OpenDreamRuntime.Map;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Rendering;
using OpenDreamShared.Dream;
using Robust.Server.GameStates;
using Dependency = Robust.Shared.IoC.DependencyAttribute;
namespace OpenDreamRuntime.Objects.Types;

/// <remarks>
/// A /tg/ map has 3 million of these, so what most lists don't need is not a field here. The items and their count are
/// in the fields that hold the vars of other objects (<see cref="DreamObject.StoredValues"/>): a list has no vars. The
/// rest is in <see cref="_extra"/>.
/// </remarks>
[Virtual]
public partial class DreamList : DreamObject, IDreamList {
    private static readonly Stack<DreamValue[]> ListPool = new();

    /// <summary>The usual key count of the lists one proc fills (kept on each DM proc)</summary>
    public sealed class AssocSizeHint {
        public int Capacity;
        /// <summary>-1 for each new key table, +2 for each that gets a 4th key: above 0 when most of them grow</summary>
        public int Score;
    }

    private const int MaxSizeHint = 64;

    /// <summary>Set by L[key] = value in a proc while it runs SetValue(); null for other callers</summary>
    [ThreadStatic] public static AssocSizeHint? CurrentSizeHint;

    public override bool ShouldCallNew => false;

    public virtual bool IsAssociative => Assoc is { Count: > 0 };

    /// <summary>Null, the associations, or a <see cref="LongExtra"/> with them</summary>
    private object? _extra;

    /// <summary>What a long list needs besides its items</summary>
    private sealed class LongExtra {
        public AssocTable? Assoc;

        /// <summary>
        /// For "in" on a long list: how many copies of each item the list has. Made by the first "in" on a list of
        /// 64 or more items, then kept up to date, so "if(x in L) L -= x" does not make it again each time.
        /// </summary>
        public ItemCounts? Counts;

        /// <summary>Holes that L -= x left in a long list</summary>
        public HoleState? Removed;
    }

    /// <summary>Only to read: change it through <see cref="AssocToWrite"/>, as other lists can share it</summary>
    private AssocTable? Assoc {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get {
            var extra = _extra;
            if (extra == null)
                return null;

            return extra as AssocTable ?? Unsafe.As<LongExtra>(extra).Assoc;
        }
        set {
            if (_extra is LongExtra extra)
                extra.Assoc = value;
            else
                _extra = value;
        }
    }

    private LongExtra Long {
        get {
            if (_extra is LongExtra extra)
                return extra;

            extra = new LongExtra { Assoc = (AssocTable?)_extra };
            _extra = extra;
            return extra;
        }
    }

    /// <summary>Read-only access for the memory census</summary>
    internal AssocTable? HeldAssoc => Assoc;

    /// <summary>The associations, not shared with another list; null if there are none</summary>
    private AssocTable? AssocToWrite() {
        var assoc = Assoc;
        if (assoc is { Shared: true })
            Assoc = assoc = assoc.Clone();
        return assoc;
    }

    private bool RemoveAssoc(DreamValue key, out DreamValue value) {
        value = default;
        var assoc = Assoc;
        if (assoc == null)
            return false;
        if (assoc.Shared) {
            if (!assoc.ContainsKey(key))
                return false;
            assoc = AssocToWrite()!;
        }

        return assoc.Remove(key, out value);
    }

    /// <summary>The items, with no holes. Only to read: other lists can share them.</summary>
    private Span<DreamValue> Items {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get {
            if (_extra is LongExtra { Removed.Holes: not 0 })
                CloseHoles();
            return new Span<DreamValue>(StoredValues, 0, StoredCount);
        }
    }

    /// <summary>Items without a look for holes: for a list that can't have any, or that knows</summary>
    private Span<DreamValue> RawItems => new(StoredValues, 0, StoredCount);

    /// <summary>The array to change the items in: no other list has it, there are no holes, and it has room for count</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private DreamValue[] ToWrite(int count) {
        if (_extra is LongExtra { Removed.Holes: not 0 })
            CloseHoles();

        var items = StoredValues;
        if (items != null && count <= items.Length && !SharesStorage)
            return items;
        return NewArray(count);
    }

    /// <summary>Exact for the first items, as most lists stay small, then doubled</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private DreamValue[] NewArray(int count) {
        var old = StoredValues;
        var capacity = count;
        if (old != null)
            capacity = count <= old.Length ? old.Length : Math.Max(count, old.Length * 2);

        var items = new DreamValue[Math.Max(capacity, 1)];
        RawItems.CopyTo(items);
        StoredValues = items;
        SharesStorage = false;
        return items;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddItem(DreamValue value) {
        var items = ToWrite(StoredCount + 1);
        items[StoredCount++] = value;
    }

    private void InsertItem(int index, DreamValue value) {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)index, (uint)GetLength(), nameof(index));
        var items = ToWrite(StoredCount + 1);
        Array.Copy(items, index, items, index + 1, StoredCount - index);
        items[index] = value;
        StoredCount++;
    }

    private void RemoveItems(int index, int count) {
        if (count == StoredCount && SharesStorage) {
            StoredValues = null;
            StoredCount = 0;
            SharesStorage = false;
            return;
        }

        var items = ToWrite(StoredCount);
        var end = StoredCount - count;
        Array.Copy(items, index + count, items, index, end - index);
        Array.Clear(items, end, count);
        StoredCount = end;
    }

    /// <summary>
    /// The holes of a long list after L -= x. A removal leaves a hole (a default value), not a shift; the next
    /// other use closes all holes in one pass. After some removals in one tick, an index of positions replaces the
    /// scan: half an int a slot, dropped at the end of the tick.
    /// </summary>
    private sealed class HoleState {
        public const int MinLength = 1024;
        // An index costs about this many scans. If it served few removals, the next one waits twice as long.
        private const int IndexAfterRemovals = 16;
        private const int MaxIndexAfter = 4096;
        private const int MaxSpareTable = 1 << 18;

        private static readonly List<HoleState> Indexed = new();
        private static int[]? _spareTable;
        private static int _tick;

        public int Holes;
        private int _firstHole, _lastHole, _tickSeen, _removalsThisTick, _shift, _indexUses;
        private int _indexAfter = IndexAfterRemovals;
        // Open addressing by hash: position + 1 of the item's last copy, negative if an earlier copy exists, 0 empty.
        // The entry of a removed item stays and points at its hole, which matches nothing.
        private int[]? _table;

        public static int IndexedCount => Indexed.Count;

        public static void EndTick() {
            foreach (var store in Indexed)
                store.DropIndex();
            Indexed.Clear();
            _tick++;
        }

        private void DropIndex() {
            if (_table is not { } table)
                return;

            _indexAfter = _indexUses < 4 * IndexAfterRemovals
                ? Math.Min(_indexAfter * 2, MaxIndexAfter)
                : IndexAfterRemovals;
            if (table.Length <= MaxSpareTable && (_spareTable == null || _spareTable.Length < table.Length))
                _spareTable = table;
            _table = null;
        }

        /// <summary>Takes the holes out of the items; how many items are left</summary>
        public int Close(Span<DreamValue> span) {
            // Runs between the holes move as blocks: item by item, each reference pays a write barrier
            int write = _firstHole, read = _firstHole;
            while (read <= _lastHole) {
                while (read <= _lastHole && span[read].Type == 0)
                    read++;
                int start = read;
                while (read <= _lastHole && span[read].Type != 0)
                    read++;
                // Past the last hole, the rest is one run
                if (read > _lastHole)
                    read = span.Length;
                span.Slice(start, read - start).CopyTo(span.Slice(write));
                write += read - start;
            }

            span.Slice(write).Clear();
            Forget();
            return write;
        }

        /// <summary>There are no holes, and the items don't match the index any more</summary>
        public void Forget() {
            Holes = 0;
            _removalsThisTick = 0;
            DropIndex();
        }

        private static bool Matches(DreamValue item, DreamValue value) {
            return value.Type == DreamValue.DreamValueType.DreamObject
                ? item.IsReferenceTo(value.GetRawDreamObject()!)
                : item.Equals(value);
        }

        private int Home(DreamValue value) => (int)((uint)value.GetHashCode() * 0x9E3779B1u >> _shift);

        /// <summary>The table slot of a countable value, or -1</summary>
        private int Slot(int[] table, Span<DreamValue> span, DreamValue value) {
            int mask = table.Length - 1;
            for (int slot = Home(value); ; slot = (slot + 1) & mask) {
                int entry = table[slot];
                if (entry == 0)
                    return -1;
                if (Matches(span[Math.Abs(entry) - 1], value))
                    return slot;
            }
        }

        /// <summary>true if the index knows; contains is then whether the countable value is in the list</summary>
        public bool TryIndexedContains(Span<DreamValue> span, DreamValue value, out bool contains) {
            if (_table is not { } table) {
                contains = false;
                return false;
            }

            _indexUses++;
            contains = Slot(table, span, value) != -1;
            return true;
        }

        /// <summary>The position of the last copy of value, or -1; the index then points at the copy before it</summary>
        public int Find(Span<DreamValue> span, DreamValue value, bool countable) {
            if (_table is not { } table || !countable)
                return LastIndexOfValue(span, value);

            int slot = Slot(table, span, value);
            _indexUses++;
            if (slot == -1)
                return -1;

            int entry = table[slot];
            if (entry > 0)
                return entry - 1;

            int pos = -entry - 1;
            for (int previous = pos - 1; previous >= 0; previous--) {
                if (Matches(span[previous], value)) {
                    table[slot] = -(previous + 1);
                    break;
                }
            }

            return pos;
        }

        public void MakeHole(Span<DreamValue> span, int index, bool countable) {
            span[index] = default;
            if (Holes == 0) {
                _firstHole = _lastHole = index;
            } else {
                _firstHole = Math.Min(_firstHole, index);
                _lastHole = Math.Max(_lastHole, index);
            }

            Holes++;

            if (_tickSeen != _tick) {
                _tickSeen = _tick;
                _removalsThisTick = 0;
            }

            if (++_removalsThisTick >= _indexAfter && _table == null && countable)
                BuildIndex(span);
        }

        private void BuildIndex(Span<DreamValue> span) {
            int bits = Math.Max(4, System.Numerics.BitOperations.Log2((uint)(span.Length - Holes)) + 2);
            int size = 1 << bits;
            int[] table;
            if (_spareTable is { } spare && spare.Length == size) {
                table = spare;
                _spareTable = null;
                Array.Clear(table);
            } else {
                table = new int[size];
            }

            _shift = 32 - bits;
            int mask = size - 1;
            for (int i = 0; i < span.Length; i++) {
                var item = span[i];
                if (item.Type == 0 || !Countable(item))
                    continue;

                for (int slot = Home(item); ; slot = (slot + 1) & mask) {
                    int entry = table[slot];
                    if (entry == 0) {
                        table[slot] = i + 1;
                        break;
                    }

                    if (Matches(span[Math.Abs(entry) - 1], item)) {
                        table[slot] = -(i + 1);
                        break;
                    }
                }
            }

            _table = table;
            _indexUses = 0;
            Indexed.Add(this);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CloseHoles() {
        StoredCount = Unsafe.As<LongExtra>(_extra!).Removed!.Close(RawItems);
    }

    /// <summary>Drops the removal indexes made this tick (see HoleState)</summary>
    public static void EndTickRemovals() => HoleState.EndTick();

    /// <summary>For tests: long lists with a removal index now</summary>
    public static int RemovalIndexCount => HoleState.IndexedCount;

    /// <summary>
    /// L -= x and Remove(x) on a plain list: as <see cref="RemoveValue"/>, but a long list gets a hole, not a shift.
    /// </summary>
    internal void RemoveValueDeferred(DreamValue value) {
        if (StoredCount < HoleState.MinLength || GetType() != typeof(DreamList)) {
            RemoveValue(value);
            return;
        }

        var countable = Countable(value);
        var extra = _extra as LongExtra;
        if (countable && extra?.Counts is { } counts && !counts.ContainsKey(value))
            return;

        var removed = extra?.Removed;
        int index = removed != null ? removed.Find(RawItems, value, countable) : LastIndexOfValue(RawItems, value);
        if (index == -1)
            return;

        if (RemoveAssoc(value, out var associatedValue))
            associatedValue.DecRef();

        if ((removed == null || removed.Holes == 0) && StoredCount - index <= 256) {
            // A short shift costs less than a hole
            RemoveItems(index, 1);
        } else {
            if (SharesStorage)
                NewArray(StoredCount);
            removed ??= Long.Removed = new HoleState();
            removed.MakeHole(RawItems, index, countable);
        }

        CountRemove(value);
        value.DecRef();
        UpdateTracyContentsMemory();
    }

    private sealed class ItemCounts(int capacity) : Dictionary<DreamValue, int>(capacity) {
        // Changes since the last "in". Many changes and no "in" cost more than to make the counts again later.
        public int Changes;
    }

    // An object's hash changes when it is deleted, and a deleted object equals null. So the counts can be wrong for
    // null and deleted objects: those are looked for in the list itself.
    private static bool Countable(DreamValue value) {
        return value.Type != DreamValue.DreamValueType.DreamObject || value.GetRawDreamObject() is { Deleted: false };
    }

    /// <summary>The counts if they are to be kept up to date for one more change, else null</summary>
    private ItemCounts? CountsToChange() {
        if (_extra is not LongExtra { Counts: { } counts } extra)
            return null;

        if (++counts.Changes > (counts.Count >> 1) + 32) {
            extra.Counts = null;
            return null;
        }

        return counts;
    }

    private void CountAdd(DreamValue value) {
        if (CountsToChange() is { } counts)
            CollectionsMarshal.GetValueRefOrAddDefault(counts, value, out _)++;
    }

    private void CountRemove(DreamValue value) {
        if (CountsToChange() is not { } counts)
            return;

        ref var count = ref CollectionsMarshal.GetValueRefOrNullRef(counts, value);
        if (Unsafe.IsNullRef(ref count))
            return;

        if (--count <= 0)
            counts.Remove(value);
    }

    public DreamList(DreamObjectDefinition listDef, int size) : base(listDef) {
        if (size >= DreamManager.ListPoolThreshold && ListPool.TryPop(out var popped)) {
            _pooledItems -= popped.Length;
            StoredValues = popped.Length >= size ? popped : new DreamValue[size];
        } else if (size > 0) {
            StoredValues = new DreamValue[size];
        }
    }

    /// <summary>
    /// Create a new DreamList using existing values (does not copy them)
    /// </summary>
    public DreamList(DreamObjectDefinition listDef, DreamValue[] values, AssocTable? associativeValues) : base(listDef) {
        if (values.Length > 0) {
            StoredValues = values;
            StoredCount = values.Length;
        }

        _extra = associativeValues;

        foreach (var value in RawItems)
            value.IncRef();

        associativeValues?.ForEachValue(static assocValue => assocValue.IncRef());

#if TOOLS
        TracyMemoryId = Profiler.BeginMemoryZone(1, "/list instance");
        UpdateTracyContentsMemory();
#endif
    }

    public override void Initialize(DreamProcArguments args) {
        base.Initialize(args);

        // Named arguments are ignored
        if (args.Count == 1 && args.GetArgument(0).TryGetValueAsInteger(out int size)) {
            Resize(size);
        } else if (args.Count > 1) {
            DreamList[] lists = [this];

            int dimensions = args.Count;
            for (int argIndex = 0; argIndex < dimensions; argIndex++) {
                DreamValue arg = args.GetArgument(argIndex);
                arg.TryGetValueAsInteger(out size);

                DreamList[] newLists = new DreamList[size * lists.Length];

                for (int i = 0; i < lists.Length; i++) {
                    DreamList list = lists[i];

                    for (int j = 0; j < size; j++) {
                        if (argIndex < dimensions - 1) {
                            DreamList newList = ObjectTree.CreateList();

                            list.AddValue(new DreamValue(newList));
                            newLists[i * size + j] = newList;
                            newList.DecRef();
                        } else {
                            list.AddValue(DreamValue.Null);
                        }
                    }
                }

                lists = newLists;
            }
        }
    }

    // Hold on to large lists for reuse later
    protected override void HandleDeletion() {
        // Taken out first: Del() of an item can't change what is being let go
        var items = RawItems;
        var array = StoredValues;
        var assoc = Assoc;
        var shared = SharesStorage;
        if (_extra is LongExtra { Removed: { } removed })
            removed.Forget();
        _extra = null;
        StoredValues = null;
        StoredCount = 0;
        SharesStorage = false;

        foreach (var value in items)
            value.DecRef();
        assoc?.ForEachValue(static assocValue => assocValue.DecRef());

        if (array != null && !shared)
            TryPool(array, items.Length);

        base.HandleDeletion();
    }

    private static long _pooledItems;

    /// <summary>
    /// Keeps a large list's storage for the next large list, within opendream.list_pool_size lists and
    /// opendream.list_pool_max_mb in all. A list of more than a quarter of that goes to the GC: on /tg/ the pool
    /// held 80 MB of idle storage, lists of up to 16 MB, as big lists are seldom made with a size.
    /// </summary>
    private void TryPool(DreamValue[] array, int used) {
        long capacity = array.Length;
        if (capacity <= DreamManager.ListPoolThreshold)
            return;

        long max = DreamManager.ListPoolMaxItems;
        if (ListPool.Count >= DreamManager.ListPoolSize || capacity > max / 4 || _pooledItems + capacity > max)
            return;

        Array.Clear(array, 0, used);
        ListPool.Push(array);
        _pooledItems += capacity;
    }

    /// <summary>Items of a plain list and the bytes of its storage (MemoryCensus). Reads only: any thread.</summary>
    public (int Items, long Bytes) MeasureStorage() {
        var bytes = 0L;
        if (Assoc is { } assoc)
            bytes += assoc.Shared ? 0 : assoc.StorageBytes;
        if (StoredValues is { } items && !SharesStorage)
            bytes += 24 + items.Length * (long)Unsafe.SizeOf<DreamValue>();
        return (StoredCount, bytes);
    }

    /// <summary>Only the object it shows something of has it, and no ref() can find it</summary>
    internal bool IsIdleView => RefCount == 1 && !RefTaken && !HasRareFields && HoldsNothing;

    /// <summary>For a list that shows something of an object: if it keeps nothing of its own</summary>
    protected virtual bool HoldsNothing => true;

    /// <summary>Nothing would be lost if a new list took its place: it's empty, and only its one holder can find it</summary>
    internal bool IsPlainEmpty => GetType() == typeof(DreamList) && StoredCount == 0 && RefCount == 1 && !RefTaken && !HasRareFields &&
                                  Assoc is not { Count: > 0 };

    /// <summary>
    /// Gives back what storage it doesn't use, and takes the storage of a list with the same content if one of the
    /// lists seen lately has it. Both then copy theirs before the first change.
    /// </summary>
    internal void Pack(Memory.MemoryPacker.Seen seen) {
        if (_extra is LongExtra extra) {
            if (extra.Removed is { Holes: not 0 })
                return;
            // Only there to make "in" and removals fast; made again when needed
            _extra = extra.Assoc;
        }

        if (_extra is AssocTable { Count: 0 })
            _extra = null;
        if (StoredCount == 0) {
            StoredValues = null;
            SharesStorage = false;
        } else {
            ref var twin = ref seen.FindItems(RawItems);
            if (twin == null || twin.Deleted || ReferenceEquals(twin, this) || !SameValues(twin.RawItems, RawItems)) {
                TrimItems();
                twin = this;
            } else if (!ReferenceEquals(twin.StoredValues, StoredValues)) {
                twin.TrimItems();
                twin.SharesStorage = true;
                StoredValues = twin.StoredValues;
                SharesStorage = true;
                seen.SharedItems++;
            }
        }

        if (_extra is not AssocTable assoc)
            return;
        if (!assoc.IsSmall) {
            assoc.Trim();
            return;
        }

        ref var table = ref seen.FindAssoc(assoc);
        if (table == null || !table.IsSameAs(assoc)) {
            if (!assoc.Shared)
                assoc.Trim();
            table = assoc;
        } else if (!ReferenceEquals(table, assoc)) {
            table.Shared = true;
            _extra = table;
            seen.SharedAssocs++;
        }
    }

    private void TrimItems() {
        if (StoredValues!.Length > StoredCount && !SharesStorage)
            StoredValues = RawItems.ToArray();
    }

    private static bool SameValues(ReadOnlySpan<DreamValue> a, ReadOnlySpan<DreamValue> b) {
        if (a.Length != b.Length)
            return false;

        for (var i = 0; i < a.Length; i++) {
            if (!a[i].IsSameAs(b[i]))
                return false;
        }

        return true;
    }

    /// <summary>For the census of lists: a hash of the content, items, slots, kind. Reads only.</summary>
    internal (ulong Hash, int Items, int Slots, string Kind) ReadContent() {
        ulong hash = 1;
        foreach (var value in RawItems)
            hash = Memory.MemoryCensus.Mix(hash, (uint)value.SameHash() + 1UL);

        var kind = GetType() == typeof(DreamList) ? "plain" : GetType().Name;
        var shared = SharesStorage;
        if (Assoc is { Count: > 0 } assoc) {
            kind = "assoc";
            shared = assoc.Shared;
            foreach (var (key, value) in assoc)
                hash += Memory.MemoryCensus.Mix((uint)key.SameHash() + 1UL, (uint)value.SameHash());
        }

        if (shared)
            kind += ", shared";
        return (hash, StoredCount, StoredValues?.Length ?? 0, kind);
    }

    /// <summary>For tests: items of storage the pool holds</summary>
    public static long PooledItems => _pooledItems;

    public IDreamList CreateCopy(int start = 1, int end = 0) {
        if (start == 0) ++start; //start being 0 and start being 1 are equivalent

        // Subtypes give their values through EnumerateValues()
        var values = GetType() == typeof(DreamList) ? Items : EnumerateValues().ToArray();
        var count = values.Length;
        if (end > count + 1 || start > count + 1) throw new DMException("list index out of bounds");
        if (end == 0) end = count + 1;
        if (end <= start)
            return new DreamList(ObjectDefinition, 0);

        var copyValues = values.Slice(start - 1, end - start).ToArray();

        AssocTable? associativeValues = null;
        if (Assoc is { Count: > 0 } assoc) {
            foreach (var key in copyValues) {
                if (assoc.TryGetValue(key, out var value)) {
                    associativeValues ??= new(Math.Min(assoc.Count, copyValues.Length));
                    associativeValues[key] = value;
                }
            }
        }

        return new DreamList(ObjectDefinition, copyValues, associativeValues);
    }

    /// <summary>
    /// A copy of the array values. Doesn't include the associative values indexable by some of these.
    /// </summary>
    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public virtual List<DreamValue> GetValues() {
        return new List<DreamValue>(EnumerateValues());
    }

    public virtual IEnumerable<DreamValue> EnumerateValues() {
        var count = Items.Length; // Closes holes
        return count == 0 ? Array.Empty<DreamValue>() : new ArraySegment<DreamValue>(StoredValues!, 0, count);
    }

    /// <summary>The items in place where they can be: read them before anything else happens to the list</summary>
    internal ArraySegment<DreamValue> ItemsToRead() {
        if (GetType() != typeof(DreamList))
            return new(CopyToArray());

        var count = Items.Length; // Closes holes
        return count == 0 ? ArraySegment<DreamValue>.Empty : new(StoredValues!, 0, count);
    }

    public virtual DreamValue[] CopyToArray() {
        return GetType() == typeof(DreamList)
            ? Items.ToArray()
            : EnumerateValues().ToArray();
    }

    public IEnumerable<KeyValuePair<DreamValue, DreamValue>> EnumerateAssocValues() {
        var count = Items.Length;
        for (var i = 0; i < count && i < StoredCount; i++) {
            var value = StoredValues![i];
            if (Assoc?.TryGetValue(value, out var associativeValue) is true) {
                yield return new(value, associativeValue);
            } else {
                yield return new(value, DreamValue.Null);
            }
        }
    }

    public Dictionary<DreamValue, DreamValue> CopyAssocValues() {
        var copy = new Dictionary<DreamValue, DreamValue>();
        CopyAssocValuesTo(copy);
        return copy;
    }

    /// <summary>
    /// The same copy as <see cref="CopyToArray"/>, into an array from <see cref="System.Buffers.ArrayPool{T}"/>
    /// (null when empty). Plain lists only: false for a subtype, which has its own storage.
    /// </summary>
    public virtual bool TryRentCopy(out DreamValue[]? rented, out int count) {
        rented = null;
        count = 0;
        if (GetType() != typeof(DreamList))
            return false;

        var items = Items;
        count = items.Length;
        if (count > 0) {
            rented = System.Buffers.ArrayPool<DreamValue>.Shared.Rent(count);
            items.CopyTo(rented);
        }

        return true;
    }

    /// <summary>The same copy as <see cref="CopyAssocValues"/>, into an empty dictionary the caller reuses</summary>
    public void CopyAssocValuesTo(Dictionary<DreamValue, DreamValue> target) {
        if (Assoc is not { } assoc)
            return;

        target.EnsureCapacity(assoc.Count);
        // Deleted keys are all equal to null. Keep the first one; do not throw.
        foreach (var (key, value) in assoc)
            target.TryAdd(key, value);
    }

    private static readonly Dictionary<DreamValue, DreamValue> NoAssociations = new();

    /// <summary>The associations, read only: change them through the list</summary>
    public IReadOnlyDictionary<DreamValue, DreamValue> GetAssociativeValues() {
        return (IReadOnlyDictionary<DreamValue, DreamValue>?)Assoc ?? NoAssociations;
    }

    /// <summary>For tests: null without associations, else if they are in the small form</summary>
    public bool? AssocIsSmall => Assoc?.IsSmall;

    [MustDisposeResource]
    public virtual DreamValue GetValue(DreamValue key) {
        if (key.TryGetValueAsInteger(out int keyInteger)) {
            var values = Items;
            if ((uint)(keyInteger - 1) >= (uint)values.Length)
                throw new DMException("list index out of bounds");

            var value = values[keyInteger - 1]; //1-indexed

            value.IncRef();
            return value;
        }

        if (Assoc?.TryGetValue(key, out DreamValue assocValue) is true) {
            assocValue.IncRef();
            return assocValue;
        }

        return DreamValue.Null;
    }

    public virtual void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        if (key.TryGetValueAsInteger(out int keyInteger)) {
            if (keyInteger < 1 || (!allowGrowth && keyInteger > Items.Length))
                throw new DMException("list index out of bounds");

            while (keyInteger > Items.Length) {
                AddItem(DreamValue.Null);
            }

            value.IncRef();
            var values = ToWrite(StoredCount);
            var replaced = values[keyInteger - 1];
            values[keyInteger - 1] = value;

            // Replacing an item drops its association, even when another copy of it is still in the list. Left behind,
            // L[key] = x would later find the stale association and update it without ever putting key back in the
            // list, which is how TGMC's keys_held lost every held key after enough direction changes.
            if (RemoveAssoc(replaced, out var replacedAssociation))
                replacedAssociation.DecRef();

            CountRemove(replaced);
            CountAdd(value);
            replaced.DecRef();
        } else {
            var assoc = AssocToWrite();
            value.IncRef();
            if (assoc != null && assoc.TryReplace(key, value, out var oldValue)) {
                oldValue.DecRef();
                UpdateTracyContentsMemory();
                return;
            }

            var hint = CurrentSizeHint;
            if (assoc == null) {
                // An empty list with room was made with a size, as an assoc list literal is.
                // Make room for all its keys now. The cap keeps a large pooled list from asking too much.
                var capacity = StoredCount == 0 && StoredValues != null ? Math.Clamp(StoredValues.Length, 1, 256) : 1;
                // A list() filled by a proc whose lists mostly get more than 3 keys: room for the size they reach,
                // not growth by steps. A proc whose lists stay small never gets the room (its score stays down).
                // The size goes down a quarter for each new table, so a proc that stops making big lists stops
                // paying for room it does not use.
                if (hint != null) {
                    if (StoredValues == null && hint.Score > 0 && hint.Capacity > 3) {
                        capacity = hint.Capacity;
                        StoredValues = new DreamValue[capacity];
                        hint.Capacity -= hint.Capacity >> 2;
                    }

                    if (hint.Score > -8)
                        hint.Score--;
                }

                assoc = new AssocTable(capacity);
                Assoc = assoc;
            }

            // When each item has an association, a key that is not in the table is not in the list: no search
            bool inList = (assoc.Count != Items.Length || !Countable(key)) && ContainsValue(key);
            if (!inList) {
                AddItem(key);
                CountAdd(key);
                key.IncRef();
            }

            assoc.Add(key, value);
            if (hint != null) {
                var keys = assoc.Count;
                if (keys == 4 && hint.Score < 8)
                    hint.Score += 2;
                if (keys > hint.Capacity && keys <= MaxSizeHint)
                    hint.Capacity = keys;
            }
        }

        UpdateTracyContentsMemory();
    }

    /// <summary>
    /// As List.LastIndexOf(value). A live object equals only a reference to itself, so it is found by
    /// reference and the items' objects are not read (LastIndexOf reads each one to see if it is deleted).
    /// </summary>
    private static int LastIndexOfValue(Span<DreamValue> values, DreamValue value) {
        if (value.Type != DreamValue.DreamValueType.DreamObject || value.GetRawDreamObject() is not { Deleted: false } obj) {
            for (int i = values.Length - 1; i >= 0; i--) {
                if (values[i].Equals(value))
                    return i;
            }

            return -1;
        }

        for (int i = values.Length - 1; i >= 0; i--) {
            if (values[i].IsReferenceTo(obj))
                return i;
        }

        return -1;
    }

    public virtual void RemoveValue(DreamValue value) {
        // The counts, when there are some, tell at once that the value is not in the list
        ref var count = ref Unsafe.NullRef<int>();
        var counts = (_extra as LongExtra)?.Counts;
        if (counts != null && Countable(value)) {
            count = ref CollectionsMarshal.GetValueRefOrNullRef(counts, value);
            if (Unsafe.IsNullRef(ref count)) {
                UpdateTracyContentsMemory();
                return;
            }
        }

        int valueIndex = LastIndexOfValue(Items, value);
        if (valueIndex != -1) {
            if (RemoveAssoc(value, out var associatedValue))
                associatedValue.DecRef();

            RemoveItems(valueIndex, 1);
            if (!Unsafe.IsNullRef(ref count)) {
                if (CountsToChange() != null && --count <= 0)
                    counts!.Remove(value);
            } else {
                CountRemove(value);
            }

            value.DecRef();
        }

        UpdateTracyContentsMemory();
    }

    public virtual void AddValue(DreamValue value) {
        AddItem(value);
        if (_extra != null)
            CountAdd(value);
        value.IncRef();
        UpdateTracyContentsMemory();
    }

    //Does not include associations
    public virtual bool ContainsValue(DreamValue value) {
        if (_extra is LongExtra extra && Countable(value)) {
            if (extra.Removed != null && extra.Removed.TryIndexedContains(RawItems, value, out var indexed))
                return indexed;

            if (extra.Counts is { } had) {
                had.Changes = 0;
                return had.ContainsKey(value);
            }
        }

        var values = Items;
        if (values.Length >= 64 && Countable(value)) {
            var counts = new ItemCounts(values.Length);
            foreach (var item in values)
                CollectionsMarshal.GetValueRefOrAddDefault(counts, item, out _)++;

            Long.Counts = counts;
            return counts.ContainsKey(value);
        }

        for (int i = 0; i < values.Length; i++) {
            if (values[i].Equals(value))
                return true;
        }

        return false;
    }

    public virtual bool ContainsKey(DreamValue value) {
        return Assoc?.ContainsKey(value) is true;
    }

    /// <summary>The position of value, or 0. A list matches a list with the same items, as in BYOND.</summary>
    public virtual int FindValue(DreamValue value, int start = 1, int end = 0) {
        var values = Items;
        if (values.Length == 0)
            return 0;
        if (end == 0 || end > values.Length) end = values.Length + 1;

        if (start >= 1) {
            // Numbers and text match only by Equals(). Compare in place, without the list and vector checks.
            if (value.TryGetValueAsFloat(out var number)) {
                for (int i = start; i < end; i++) {
                    if (values[i - 1].TryGetValueAsFloat(out var item) && item.Equals(number))
                        return i;
                }

                return 0;
            }

            if (value.TryGetValueAsString(out var text)) {
                for (int i = start; i < end; i++) {
                    if (values[i - 1].TryGetValueAsString(out var item) && string.Equals(item, text, StringComparison.Ordinal))
                        return i;
                }

                return 0;
            }
        }

        value.TryGetValueAsDreamList(out var valueList);
        value.TryGetValueAsDreamObject<DreamObjectVector>(out var valueVector);
        for (int i = start; i < end; i++) {
            if (values[i - 1].Equals(value)) return i;
            if (valueVector != null && values[i - 1].TryGetValueAsDreamObject<DreamObjectVector>(out var itemVector) && itemVector.SameAs(valueVector))
                return i;
            if (valueList != null && values[i - 1].TryGetValueAsDreamList(out var itemList) && SameItems(itemList, valueList))
                return i;
        }

        return 0;
    }

    private static bool SameItems(DreamList a, DreamList b) {
        if (a.GetLength() != b.GetLength())
            return false;

        using var enumeratorA = a.EnumerateValues().GetEnumerator();
        using var enumeratorB = b.EnumerateValues().GetEnumerator();
        while (enumeratorA.MoveNext() && enumeratorB.MoveNext()) {
            if (!enumeratorA.Current.Equals(enumeratorB.Current))
                return false;
        }

        return true;
    }

    public virtual void Cut(int start = 1, int end = 0) {
        start = start switch {
            < 0 => throw new ArgumentOutOfRangeException(nameof(start), start, "Parameter start is less than zero."),
            0 => 1,
            _ => start
        };
        var count = Items.Length;
        if (end == 0 || end > (count + 1)) end = count + 1;

        if (end > start) {
            var cutCount = end - start;
            if (cutCount == count && _extra is LongExtra extra)
                extra.Counts = null;

            // Let go of them once they are out: Del() of one can look at the list
            if (cutCount == 1) {
                var value = Items[start - 1];
                RemoveItems(start - 1, 1);
                LetGo(value);
            } else {
                var cut = System.Buffers.ArrayPool<DreamValue>.Shared.Rent(cutCount);
                Items.Slice(start - 1, cutCount).CopyTo(cut);
                RemoveItems(start - 1, cutCount);
                for (var i = 0; i < cutCount; i++)
                    LetGo(cut[i]);

                Array.Clear(cut, 0, cutCount);
                System.Buffers.ArrayPool<DreamValue>.Shared.Return(cut);
            }
        }

        UpdateTracyContentsMemory();
    }

    /// <summary>An item was cut from the list</summary>
    private void LetGo(DreamValue value) {
        if (RemoveAssoc(value, out var assocValue))
            assocValue.DecRef();
        if (_extra != null)
            CountRemove(value);
        value.DecRef();
    }

    public virtual void Insert(int index, DreamValue value) {
        InsertItem(index - 1, value);
        CountAdd(value);
        value.IncRef();
        UpdateTracyContentsMemory();
    }

    public virtual void Swap(int index1, int index2) {
        // Exchanged in place: associations belong to the keys and move with them. Going through SetValue would drop
        // them, since replacing an item by index discards its association.
        var count = Items.Length;
        if (index1 >= 1 && index2 >= 1 && index1 <= count && index2 <= count) {
            // The same items, so the counts stay right
            var values = ToWrite(count);
            (values[index1 - 1], values[index2 - 1]) = (values[index2 - 1], values[index1 - 1]);
            return;
        }

        using var temp = GetValue(new DreamValue(index1));

        SetValue(new DreamValue(index1), GetValue(new DreamValue(index2)));
        SetValue(new DreamValue(index2), temp);
    }

    public virtual void Resize(int size) {
        var count = Items.Length;
        if (size > count) {
            if (StoredValues == null)
                StoredValues = new DreamValue[size];
            else
                ToWrite(size);

            for (int i = count; i < size; i++) {
                AddValue(DreamValue.Null);
            }
        } else {
            if (size < 0) {
                DreamManager.OptionalException<InvalidOperationException>(DMCompiler.Compiler.WarningCode.ListNegativeSizeException, "Setting a list size to a negative value is invalid");
                size = 0;
            }

            Cut(size + 1);
        }

        UpdateTracyContentsMemory();
    }

    public virtual int GetLength() {
        return Items.Length;
    }

    public override string ToString() {
        string assoc = IsAssociative ? ", assoc" : "";
        return $"/list{{len={GetLength()}{assoc}}}";
    }

    protected override bool TryGetVar(string varName, out DreamValue value) {
        if (varName == "len") {
            value = new(GetLength());
            return true;
        }

        if (!base.TryGetVar(varName, out value)) {
            // Invalid vars on /list give null instead of erroring in BYOND.
            value = DreamValue.Null;
        }

        return true;
    }

    protected override void SetVar(string varName, DreamValue value) {
        if (varName == "len") {
            value.TryGetValueAsInteger(out var newLen);

            Resize(newLen);
        } else {
            base.SetVar(varName, value);
        }
    }

    [Conditional("TOOLS")]
    private void UpdateTracyContentsMemory() {
        #if TOOLS
        if (!Profiler.IsActivated())
            return;

        var valueCount = StoredCount + (Assoc?.Count ?? 0);
        var totalSize = Unsafe.SizeOf<DreamList>() + valueCount * Unsafe.SizeOf<DreamValue>();

        TracyContentsMemoryId?.ReleaseMemory();
        TracyContentsMemoryId = Profiler.BeginMemoryZone((ulong)totalSize, "/list contents");
        #endif
    }

    #region Operators

    public override DreamValue OperatorIndex(DreamValue index, DMProcState state) {
        return GetValue(index);
    }

    public override void OperatorIndexAssign(DreamValue index, DMProcState state, DreamValue value) {
        SetValue(index, value);
    }

    /// <summary>The association of key in an operand list (a /list or an /alist), not owned</summary>
    public static bool TryGetOperandAssoc(IDreamList list, DreamValue key, out DreamValue assoc) {
        if (list is DreamList dreamList) {
            // Read the field, not GetAssociativeValues(), which would add an empty table to a list without one
            if (dreamList.Assoc != null && dreamList.Assoc.TryGetValue(key, out assoc))
                return true;
        } else if (list.GetAssociativeValues().TryGetValue(key, out assoc) && !assoc.IsNull) {
            return true;
        }

        assoc = default;
        return false;
    }

    /// <summary>Adds an item and its association in from (null: none)</summary>
    public virtual void AddWithOperandAssoc(DreamValue value, IDreamList? from) {
        AddValue(value);
        if (from != null && value.Type != DreamValue.DreamValueType.Float && TryGetOperandAssoc(from, value, out var assoc))
            SetValue(value, assoc);
    }

    /// <summary>L + L2 and L += L2: each item of L2 goes on the end with its association, also when it is here</summary>
    private void AppendItems(IDreamList bList) {
        // A copy: L += L changes the list it reads
        foreach (var value in bList.CopyToArray())
            AddWithOperandAssoc(value, bList);
    }

    /// <summary>L | L2 and L |= L2: the items of L2 not here, with their association</summary>
    private void CombineItems(IDreamList bList) {
        foreach (var value in bList.CopyToArray()) {
            if (!ContainsValue(value))
                AddWithOperandAssoc(value, bList);
        }
    }

    public override DreamValue OperatorAdd(DreamValue b, DMProcState state) {
        DreamList listCopy = (DreamList)CreateCopy();

        if (b.TryGetValueAsIDreamList(out var bList)) {
            listCopy.AppendItems(bList);
        } else {
            listCopy.AddValue(b);
        }

        return new DreamValue(listCopy);
    }

    public override DreamValue OperatorSubtract(DreamValue b, DMProcState state) {
        DreamList listCopy = (DreamList)CreateCopy();

        if (b.TryGetValueAsIDreamList(out var bList)) {
            foreach (DreamValue value in bList.EnumerateValues()) {
                listCopy.RemoveValueDeferred(value);
            }
        } else {
            listCopy.RemoveValueDeferred(b);
        }

        return new DreamValue(listCopy);
    }

    public override DreamValue OperatorOr(DreamValue b, DMProcState state) {
        DreamList list;

        list = (DreamList)CreateCopy();
        if (b.TryGetValueAsIDreamList(out var bList)) {  // List | List: an item here keeps its association
            list.CombineItems(bList);
        } else if (!list.ContainsValue(b)) {             // List | x
            list.AddValue(b);
        }

        return new DreamValue(list);
    }

    public override DreamValue OperatorAppend(DreamValue b) {
        if (b.TryGetValueAsIDreamList(out var bList)) {
            AppendItems(bList);
        } else {
            AddValue(b);
        }

        IncRef();
        return new(this);
    }

    public override DreamValue OperatorRemove(DreamValue b) {
        if (b.TryGetValueAsIDreamList(out var bList)) {
            foreach (DreamValue value in bList.CopyToArray()) {
                RemoveValueDeferred(value);
            }
        } else {
            RemoveValueDeferred(b);
        }

        IncRef();
        return new(this);
    }

    public override DreamValue OperatorCombine(DreamValue b) {
        if (b.TryGetValueAsIDreamList(out var bList)) {
            CombineItems(bList);
        } else if (!ContainsValue(b)) {
            AddValue(b);
        }

        IncRef();
        return new(this);
    }

    public override DreamValue OperatorMask(DreamValue b) {
        if (b.TryGetValueAsIDreamList(out var bList)) {
            for (int i = 1; i <= GetLength(); i++) {
                using var value = GetValue(new DreamValue(i));

                if (!bList.ContainsValue(value)) {
                    Cut(i, i + 1);
                    i--;
                }
            }
        } else {
            for (int i = 1; i <= GetLength(); i++) {
                using var value = GetValue(new DreamValue(i));

                if (value != b) {
                    Cut(i, i + 1);
                    i--;
                }
            }
        }

        IncRef();
        return new(this);
    }

    public override DreamValue OperatorEquivalent(DreamValue b) {
        if (!b.TryGetValueAsDreamList(out var secondList))
            return DreamValue.False;
        if (GetLength() != secondList.GetLength())
            return DreamValue.False;

        var firstValues = EnumerateValues().ToList();
        var secondValues = secondList.EnumerateValues().ToList();

        // Read the fields, not GetAssociativeValues(), which would add an empty table to a list without one
        var firstListAssoc = Assoc;
        var secondListAssoc = secondList.Assoc;

        for (var i = 0; i < firstValues.Count; i++) {
            // Starting with 516, equivalence checks assoc values
            if (IsAssociative || secondList.IsAssociative) {
                DreamValue firstAssocVal, secondAssocVal;
                if (firstListAssoc == null || !firstListAssoc.TryGetValue(firstValues[i], out firstAssocVal)) firstAssocVal = DreamValue.Null;
                if (secondListAssoc == null || !secondListAssoc.TryGetValue(firstValues[i], out secondAssocVal)) secondAssocVal = DreamValue.Null;
                if (!firstAssocVal.Equals(secondAssocVal))
                    return DreamValue.False;
            }

            if (!firstValues[i].Equals(secondValues[i]))
                return DreamValue.False;
        }

        return DreamValue.True;
    }

    public override void OperatorOutput(DreamValue b) {
        HashSet<DreamConnection> passedConnections = new(); // BYOND only outputs to a client once per list

        foreach(var value in EnumerateValues()) {
            DreamConnection? connection = null;
            if(value.TryGetValueAsDreamObject<DreamObjectClient>(out var dreamClient))
                connection = dreamClient.Connection;
            else if(value.TryGetValueAsDreamObject<DreamObjectMob>(out var dreamMob))
                connection = dreamMob.Connection;

            if(connection is null || !passedConnections.Add(connection))
                continue;

            connection.OutputDreamValue(b);
        }
    }

    #endregion Operators
}

// /datum.vars list
internal sealed class DreamListVars(DreamObjectDefinition listDef, DreamObject dreamObject) : DreamList(listDef, 0) {
    public readonly DreamObject DreamObject = dreamObject;

    public override bool IsAssociative =>
        true; // We don't use the associative array but, yes, we behave like an associative list

    public override int GetLength() {
        return DreamObject.GetVariableNames().Concat(DreamObject.ObjectDefinition.GlobalVariables.Keys).Count();
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        return DreamObject.GetVariableNames().Concat(DreamObject.ObjectDefinition.GlobalVariables.Keys).Select(name => new DreamValue(name));
    }

    public override bool ContainsKey(DreamValue value) {
        if (!value.TryGetValueAsString(out var varName)) {
            return false;
        }

        return HasVar(varName) && !DreamObject.IsUnlistedVar(varName);
    }

    /// <summary>A var this list holds: one of the object's, or a static (global) var of its type, as BYOND</summary>
    private bool HasVar(string varName) {
        return DreamObject.HasVariable(varName) || DreamObject.ObjectDefinition.GlobalVariables.ContainsKey(varName);
    }

    public override bool ContainsValue(DreamValue value) {
        return ContainsKey(value);
    }

    public override DreamValue GetValue(DreamValue key) {
        if (key.TryGetValueAsInteger(out int keyInteger)) {
            return new DreamValue(DreamObject.GetVariableNames().ElementAt(keyInteger - 1)); //1-indexed
        } else if (key.TryGetValueAsString(out var varName)) {
            if (DreamObject.TryGetVariable(varName, out var objectVar)) {
                return objectVar;
            }

            throw new DMException($"Cannot get value of undefined var \"{key}\" on type {DreamObject.ObjectDefinition.Type}");
        } else {
            throw new DMException($"Invalid var index {key}");
        }
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        if (key.TryGetValueAsString(out var varName)) {
            if (!HasVar(varName) && !DreamObject.IsUnlistedVar(varName)) {
                throw new DMException(
                    $"Cannot set value of undefined var \"{varName}\" on type {DreamObject.ObjectDefinition.Type}");
            }

            DreamObject.SetVariable(varName, value);
        } else {
            throw new DMException($"Invalid var index {key}");
        }
    }

    public override bool IsSaved(string name) {
        return DreamObject.IsSaved(name);
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        return EnumerateValues().ToList().IndexOf(value)+1; // IndexOf is 0 indexed, returns -1 on fail, DM is 1 indexed and returns 0 on fail, so +1
    }
}

// global.vars list
internal sealed class DreamGlobalVars(DreamObjectDefinition listDef) : DreamList(listDef, 0) {
    public override bool IsAssociative =>
        true; // We don't use the associative array but, yes, we behave like an associative list

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        foreach (var key in DreamManager.GlobalNames) {
            yield return new DreamValue(key);
        }
    }

    public override bool ContainsKey(DreamValue value) {
        if (!value.TryGetValueAsString(out var varName)) {
            return false;
        }

        return DreamManager.GlobalNames.Contains(varName);
    }

    public override bool ContainsValue(DreamValue value) {
        return ContainsKey(value);
    }

    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsString(out var varName)) {
            throw new DMException($"Invalid var index {key}");
        }

        // GlobalNames covers type-scoped statics too, which root.GlobalVariables does not.
        int globalId = DreamManager.GlobalNames.IndexOf(varName);
        if (globalId == -1) {
            throw new DMException($"Invalid global {varName}");
        }

        var value = DreamManager.Globals[globalId];
        value.IncRef();
        return value;
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        if (key.TryGetValueAsString(out var varName)) {
            int globalId = DreamManager.GlobalNames.IndexOf(varName);
            if (globalId == -1) {
                throw new DMException($"Cannot set value of undefined global \"{varName}\"");
            }

            DreamManager.SetGlobal(globalId, value);
        } else {
            throw new DMException($"Invalid var index {key}");
        }
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        var values = EnumerateValues().ToList();
        if (end == 0 || end > values.Count) end = values.Count;

        for (var i = start; i <= end; i++) {
            if (values[i - 1].Equals(value))
                return i;
        }

        return 0;
    }
}

// client.verbs list
// Keeps track of a client's verbs
public sealed class ClientVerbsList : DreamList {
    public readonly List<DreamProc> Verbs = new();

    private readonly DreamObjectClient _client;

    public ClientVerbsList(DreamObjectTree objectTree, DreamObjectClient client) : base(objectTree.List.ObjectDefinition, 0) {
        _client = client;

        var verbs = _client.ObjectDefinition.Verbs?.Values;
        if (verbs == null)
            return;

        Verbs.EnsureCapacity(verbs.Count);
        foreach (int verbId in verbs) {
            Verbs.Add(objectTree.Procs[verbId]);
        }
    }

    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsInteger(out var index))
            throw new DMException($"Invalid index into verbs list: {key}");
        if (index < 1 || index > Verbs.Count)
            throw new DMException($"Out of bounds index on verbs list: {index}");

        return new DreamValue(Verbs[index - 1]);
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        foreach (DreamProc verb in Verbs)
            yield return new(verb);
    }

    public override bool ContainsValue(DreamValue value) {
        if (!value.TryGetValueAsProc(out var verb))
            return false;

        return Verbs.Contains(verb);
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        throw new DMException("Cannot set the values of a verbs list");
    }

    public override void AddValue(DreamValue value) {
        if (!value.TryGetValueAsProc(out var verb))
            throw new DMException($"Cannot add {value} to verbs list");
        if (Verbs.Contains(verb))
            return; // Even += won't add the verb if it's already in this list

        Verbs.Add(verb);
        VerbSystem?.RegisterVerb(verb);
        VerbSystem?.UpdateClientVerbs(_client);
    }

    public override void RemoveValue(DreamValue value) {
        if (!value.TryGetValueAsProc(out var verb))
            return;

        var valueIndex = Verbs.LastIndexOf(verb);

        if (valueIndex != -1) {
            Verbs.RemoveAt(valueIndex);
            VerbSystem?.UpdateClientVerbs(_client);
        }
    }

    public override void Cut(int start = 1, int end = 0) {
        int verbCount = Verbs.Count + 1;
        if (end == 0 || end > verbCount) end = verbCount;

        Verbs.RemoveRange(start - 1, end - start);
        VerbSystem?.UpdateClientVerbs(_client);
    }

    public override int GetLength() {
        return Verbs.Count;
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        if (!value.TryGetValueAsProc(out var verb))
            return 0;

        if (end == 0 || end > Verbs.Count) end = Verbs.Count;
        for (var i = start; i <= end; i++) {
            if (Verbs[i - 1] == verb)
                return i;
        }

        return 0;
    }
}

// atom's verbs list
// Keeps track of an appearance's verbs (atom.verbs, mutable_appearance.verbs, etc)
// BYOND lists verbs newest first: the appearance keeps them in the order they came, and this list shows them reversed
public sealed class VerbsList(DreamObjectTree objectTree, AtomManager atomManager, DreamObjectAtom atom) : DreamList(objectTree.List.ObjectDefinition, 0) {
    public override DreamValue GetValue(DreamValue key) {
        if (VerbSystem == null)
            return DreamValue.Null;
        if (!key.TryGetValueAsInteger(out var index))
            throw new DMException($"Invalid index into verbs list: {key}");

        var verbs = GetVerbs();
        if (index < 1 || index > verbs.Length)
            throw new DMException($"Out of bounds index on verbs list: {index}");

        return new DreamValue(VerbSystem.GetVerb(verbs[^index]));
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        var appearance = atomManager.MustGetAppearance(atom);
        if (VerbSystem == null)
            yield break;

        for (var i = appearance.Verbs.Length - 1; i >= 0; i--)
            yield return new(VerbSystem.GetVerb(appearance.Verbs[i]));
    }

    public override bool ContainsValue(DreamValue value) {
        if (!value.TryGetValueAsProc(out var verb))
            return false;
        if (verb.VerbId == null)
            return false;

        return GetVerbs().Contains(verb.VerbId.Value);
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        throw new DMException("Cannot set the values of a verbs list");
    }

    public override void AddValue(DreamValue value) {
        if (!value.TryGetValueAsProc(out var verb))
            throw new DMException($"Cannot add {value} to verbs list");

        atomManager.UpdateAppearance(atom, appearance => {
            if (!verb.VerbId.HasValue)
                VerbSystem?.RegisterVerb(verb);
            if (!verb.VerbId.HasValue || appearance.Verbs.Contains(verb.VerbId.Value))
                return; // Even += won't add the verb if it's already in this list

            appearance.Verbs.Add(verb.VerbId.Value);
        });
    }

    public override void Insert(int index, DreamValue value) {
        if (!value.TryGetValueAsProc(out var verb))
            throw new DMException($"Cannot add {value} to verbs list");

        atomManager.UpdateAppearance(atom, appearance => {
            if (!verb.VerbId.HasValue)
                VerbSystem?.RegisterVerb(verb);
            if (!verb.VerbId.HasValue || appearance.Verbs.Contains(verb.VerbId.Value))
                return;

            // Shown position index is stored position count - (index - 1), as the list is shown reversed
            var storedIndex = Math.Clamp(appearance.Verbs.Count - (index - 1), 0, appearance.Verbs.Count);
            appearance.Verbs.Insert(storedIndex, verb.VerbId.Value);
        });
    }

    public override void RemoveValue(DreamValue value) {
        if (!value.TryGetValueAsProc(out var verb))
            return;
        if (verb.VerbId == null) {
            return;
        }

        atomManager.UpdateAppearance(atom, appearance => {
            var valueIndex = appearance.Verbs.LastIndexOf(verb.VerbId.Value);

            if (valueIndex != -1)
                appearance.Verbs.RemoveAt(valueIndex);
        });
    }

    public override void Cut(int start = 1, int end = 0) {
        atomManager.UpdateAppearance(atom, appearance => {
            int count = appearance.Verbs.Count + 1;
            if (end == 0 || end > count) end = count;

            // Shown positions start..end-1 are stored positions count-end..count-start, from 0
            appearance.Verbs.RemoveRange(count - end, end - start);
        });
    }

    public override int GetLength() {
        return GetVerbs().Length;
    }

    private int[] GetVerbs() {
        var appearance = atomManager.MustGetAppearance(atom);
        if (appearance == null)
            throw new DMException("Atom has no appearance");

        return appearance.Verbs;
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        if (!value.TryGetValueAsProc(out var verb) || verb.VerbId is not { } verbId)
            return 0;

        var verbs = GetVerbs();
        if (end == 0 || end > verbs.Length) end = verbs.Length;
        for (var i = start; i <= end; i++) {
            if (verbs[^i] == verbId)
                return i;
        }

        return 0;
    }
}

// atom.overlays or atom.underlays list
// Operates on an object's appearance
public sealed class DreamOverlaysList(DreamObjectDefinition listDef, DreamObject owner, ServerAppearanceSystem? appearanceSystem, bool isUnderlays) : DreamList(listDef, 0) {
    // Always as long as it's used: a map has a million of these with one or two
    private DreamValue[] _overlayRefs = [];

    protected override bool HoldsNothing => _overlayRefs.Length == 0;

    protected override void HandleDeletion() {
        ClearOverlayRefs();
        base.HandleDeletion();
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        var appearance = AtomManager.MustGetAppearance(owner);
        if (appearanceSystem == null)
            yield break;

        foreach (var overlay in GetOverlaysArray(appearance)) {
            yield return new(overlay.ToMutable());
        }
    }

    public override void Cut(int start = 1, int end = 0) {
        if (appearanceSystem == null) {
            int count = _overlayRefs.Length + 1;
            if (end == 0 || end > count) end = count;
            ReleaseOverlayRefs(start - 1, end - start);
            return;
        }

        AtomManager.UpdateAppearance(owner, appearance => {
            var overlaysList = GetOverlaysList(appearance);
            int count = overlaysList.Count + 1;
            if (end == 0 || end > count) end = count;
            EnsureOverlayRefCount(overlaysList.Count);
            ReleaseOverlayRefs(start - 1, end - start);
            overlaysList.RemoveRange(start - 1, end - start);
        });
    }

    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsInteger(out var overlayIndex) || overlayIndex < 1)
            throw new DMException($"Invalid index into {(isUnderlays ? "underlays" : "overlays")} list: {key}");

        ImmutableAppearance appearance = AtomManager.MustGetAppearance(owner);
        var overlaysList = GetOverlaysArray(appearance);
        if (overlayIndex > overlaysList.Length)
            throw new DMException($"Atom only has {overlaysList.Length} {(isUnderlays ? "underlay" : "overlay")}(s), cannot index {overlayIndex}");

        if (appearanceSystem == null)
            return DreamValue.Null;

        var overlayAppearance = overlaysList[overlayIndex - 1].ToMutable();
        return new DreamValue(overlayAppearance);
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        throw new DMException($"Cannot write to an index of an {(isUnderlays ? "underlays" : "overlays")} list");
    }

    public override void AddValue(DreamValue value) {
        if (appearanceSystem == null) {
            AddOverlayRef(CreateOverlayRef(value));
            return;
        }

        // A value that is not an overlay, such as null or a number, still adds an entry, as in BYOND
        var overlayAppearance = CreateOverlayAppearance(AtomManager, value, AtomManager.MustGetAppearance(owner).Icon);
        var immutableOverlay = appearanceSystem.AddAppearance(overlayAppearance ?? MutableAppearance.Default);
        overlayAppearance?.Dispose();
        var overlayRef = CreateOverlayRef(value);

        //after UpdateAppearance is done, the atom is set with a new immutable appearance containing a hard ref to the overlay
        //only /mutable_appearance handles it differently, and that's done in DreamObjectImage
        AtomManager.UpdateAppearance(owner, appearance => {
            var overlaysList = GetOverlaysList(appearance);
            EnsureOverlayRefCount(overlaysList.Count);
            overlaysList.Add(immutableOverlay);
            AddOverlayRef(overlayRef);
        });
    }

    public void ReplaceWith(DreamValue value) {
        if (appearanceSystem == null) {
            ClearOverlayRefs();
            // A value that is not a list clears the overlays, as in BYOND
            if (value.TryGetValueAsDreamList(out var headlessValueList)) {
                foreach (DreamValue overlayValue in headlessValueList.EnumerateValues()) {
                    AddOverlayRef(CreateOverlayRef(overlayValue));
                }
            }

            return;
        }

        var ownerAppearance = AtomManager.MustGetAppearance(owner);
        var replacementOverlays = new List<ImmutableAppearance>();
        var replacementRefs = new List<DreamValue>();

        if (value.TryGetValueAsDreamList(out var valueList)) {
            foreach (DreamValue overlayValue in valueList.EnumerateValues()) {
                AddReplacementOverlay(overlayValue, ownerAppearance.Icon, replacementOverlays, replacementRefs);
            }
        }

        AtomManager.UpdateAppearance(owner, appearance => {
            var overlaysList = GetOverlaysList(appearance);
            EnsureOverlayRefCount(overlaysList.Count);
            ClearOverlayRefs();
            overlaysList.Clear();
            overlaysList.AddRange(replacementOverlays);
            _overlayRefs = replacementRefs.ToArray();
        });
    }

    public override void RemoveValue(DreamValue value) {
        if (appearanceSystem == null) {
            int refIndex = Array.LastIndexOf(_overlayRefs, value);
            if (refIndex != -1)
                ReleaseOverlayRefs(refIndex, 1);

            return;
        }

        // A value that is not an overlay removes the blank entry that += added for it
        MutableAppearance overlayAppearance = CreateOverlayAppearance(AtomManager, value, AtomManager.MustGetAppearance(owner).Icon)
                                              ?? MutableAppearance.Get();

        AtomManager.UpdateAppearance(owner, appearance => {
            var overlaysList = GetOverlaysList(appearance);
            EnsureOverlayRefCount(overlaysList.Count);
            var immutableOverlay = appearanceSystem.AddAppearance(overlayAppearance, registerAppearance:false);
            int index = overlaysList.IndexOf(immutableOverlay);
            if (index != -1) {
                ReleaseOverlayRefs(index, 1);
                overlaysList.RemoveAt(index);
            }

            overlayAppearance.Dispose();
        });
    }

    public override int GetLength() {
        if (appearanceSystem == null)
            return _overlayRefs.Length;

        return GetOverlaysArray(AtomManager.MustGetAppearance(owner)).Length;
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        throw new NotImplementedException($".Find() is not yet implemented on {GetType()}");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private List<ImmutableAppearance> GetOverlaysList(MutableAppearance appearance) =>
        isUnderlays ? appearance.Underlays : appearance.Overlays;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ImmutableAppearance[] GetOverlaysArray(ImmutableAppearance appearance) =>
        isUnderlays ? appearance.Underlays : appearance.Overlays;

    private void AddReplacementOverlay(DreamValue value, int? defaultIcon, List<ImmutableAppearance> replacementOverlays, List<DreamValue> replacementRefs) {
        // Unlike +=, an assigned list leaves out values that are not overlays
        var overlayAppearance = CreateOverlayAppearance(AtomManager, value, defaultIcon);
        if (overlayAppearance == null)
            return;

        var immutableOverlay = appearanceSystem!.AddAppearance(overlayAppearance);
        overlayAppearance.Dispose();
        replacementOverlays.Add(immutableOverlay);
        replacementRefs.Add(CreateOverlayRef(value));
    }

    private DreamValue CreateOverlayRef(DreamValue value) {
        if (!value.TryGetValueAsDreamObject(out _))
            return DreamValue.Null;

        value.IncRef();
        return value;
    }

    private void ReleaseOverlayRefs(int start, int count) {
        if (count <= 0)
            return;

        var released = _overlayRefs.AsSpan(start, count).ToArray();
        _overlayRefs = [.._overlayRefs.AsSpan(0, start), .._overlayRefs.AsSpan(start + count)];
        foreach (var overlayRef in released)
            overlayRef.DecRef();
    }

    private void EnsureOverlayRefCount(int count) {
        var had = _overlayRefs.Length;
        if (had >= count)
            return;

        Array.Resize(ref _overlayRefs, count);
        _overlayRefs.AsSpan(had).Fill(DreamValue.Null);
    }

    private void ClearOverlayRefs() {
        var released = _overlayRefs;
        _overlayRefs = [];
        foreach (var overlayRef in released)
            overlayRef.DecRef();
    }

    private void AddOverlayRef(DreamValue overlayRef) {
        Array.Resize(ref _overlayRefs, _overlayRefs.Length + 1);
        _overlayRefs[^1] = overlayRef;
    }

    public static MutableAppearance? CreateOverlayAppearance(AtomManager atomManager, DreamValue value, int? defaultIcon) {
        MutableAppearance overlay;

        if (value.TryGetValueAsString(out var iconState)) {
            // No icon: the client draws it with the parent's icon, as BYOND does
            overlay = MutableAppearance.Get();
            overlay.IconState = iconState;
        } else if (atomManager.TryCreateAppearanceFrom(value, out var overlayAppearance)) {
            overlay = overlayAppearance;
        } else {
            return null; // Not a valid overlay
        }

        // BYOND stores dir 0 for an overlay whose dir was assigned but which still turns with its parent
        // (regress/overlay_dir). The client draws it with the parent's dir either way.
        if (overlay.DirAssigned && overlay.InheritsDirection)
            overlay.Direction = AtomDirection.None;
        overlay.DirAssigned = false;

        return overlay;
    }
}

// atom or image vis_contents list
// Operates on an object's appearance
public sealed class DreamVisContentsList : DreamList, DreamObject.IDropsDeleted {
    private readonly PvsOverrideSystem? _pvsOverrideSystem;

    private readonly List<DreamObject> _visContents = new(); // Atoms and images
    private readonly DreamObject _owner; // atom or image
    private readonly bool _drawn; // A mutable_appearance keeps the list but doesn't show it
    // Turfs in this list, and the owner's level when each was added (for VisTurfViewSystem)
    private Dictionary<DreamObjectTurf, int>? _turfLinks;

    protected override bool HoldsNothing => _visContents.Count == 0 && _turfLinks is not { Count: > 0 };

    private int OwnerZ => _owner switch {
        DreamObjectTurf turf => turf.Z,
        DreamObjectMovable movable => movable.Z,
        _ => 0
    };

    public DreamVisContentsList(DreamObjectDefinition listDef, PvsOverrideSystem? pvsOverrideSystem, DreamObject atom) : base(listDef, 0) {
        IoCManager.InjectDependencies(this);

        _pvsOverrideSystem = pvsOverrideSystem;
        _owner = atom;
        _drawn = atom is not DreamObjectImage { IsMutableAppearance: true };
    }

    protected override void HandleDeletion() {
        ClearVisContentsRefs();
        base.HandleDeletion();
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        foreach (var visContent in _visContents)
            yield return new(visContent);
    }

    public override void Cut(int start = 1, int end = 0) {
        int count = _visContents.Count + 1;
        if (end == 0 || end > count) end = count;
        if (end <= start)
            return;

        var removed = _visContents.GetRange(start - 1, end - start);
        _visContents.RemoveRange(start - 1, end - start);
        UpdateLook(appearance => {
            appearance.VisContents.RemoveRange(start - 1, end - start);
        });

        foreach (var item in removed) {
            Unlink(item);
            item.DecRef();
        }
    }

    private void UpdateLook(Action<MutableAppearance> update) {
        if (_drawn)
            AtomManager.UpdateAppearance(_owner, update);
    }

    /// <summary>vis_contents = value</summary>
    public void Assign(DreamValue value) {
        if (value.TryGetValueAsDreamList(out var list) && list == this)
            return;

        var items = AssignedItems(value);
        Cut();
        // TODO: This should postpone UpdateAppearance until after everything is added
        foreach (var item in items) {
            AddValue(item);
            item.DecRef();
        }
    }

    /// <summary>What vis_contents or vis_locs takes when set to value: a list's items or an atom's contents (each with a ref)</summary>
    public static DreamValue[] AssignedItems(DreamValue value) {
        DreamValue[] items = [];
        if (value.TryGetValueAsDreamList(out var list)) {
            items = list.CopyToArray();
        } else if (value.TryGetValueAsDreamObject<DreamObjectAtom>(out var atom)) {
            using var contents = atom.GetVariable("contents");
            if (contents.TryGetValueAsDreamList(out list))
                items = list.CopyToArray();
        }

        foreach (var item in items)
            item.IncRef();
        return items;
    }

    /// <summary>The atom or image this list is the vis_contents of</summary>
    public DreamObject Owner => _owner;

    /// <summary>The owner's entity if it is a movable: its vis_contents are sent with it (PVS dependents)</summary>
    private EntityUid? HolderEntity => _owner is DreamObjectMovable { Entity: var e } && e != EntityUid.Invalid ? e : null;

    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsInteger(out var visContentsIndex))
            throw new DMException($"Invalid index into vis_contents list: {key}");
        if (visContentsIndex < 1 || visContentsIndex > _visContents.Count)
            throw new DMException($"Atom only has {_visContents.Count} vis_contents element(s), cannot index {visContentsIndex}");

        var value = _visContents[visContentsIndex - 1];
        value.IncRef();
        return new DreamValue(value);
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        throw new DMException("Cannot write to an index of a vis_contents list");
    }

    public override void AddValue(DreamValue value) {
        TryInsert(_visContents.Count, value);
    }

    public override void AddWithOperandAssoc(DreamValue value, IDreamList? from) {
        AddValue(value); // No associations here
    }

    public override void Insert(int index, DreamValue value) {
        TryInsert(index - 1, value);
    }

    public override void Swap(int index1, int index2) {
        (_visContents[index1 - 1], _visContents[index2 - 1]) = (_visContents[index2 - 1], _visContents[index1 - 1]);
        UpdateLook(appearance => {
            var shown = appearance.VisContents;
            (shown[index1 - 1], shown[index2 - 1]) = (shown[index2 - 1], shown[index1 - 1]);
        });
    }

    public override void Resize(int size) {
        if (size > _visContents.Count)
            throw new DMException("list index out of bounds");

        Cut(Math.Max(size, 0) + 1);
    }

    /// <summary>Would showing this item make a loop back to the owner? BYOND doesn't look into turfs.</summary>
    private bool ShowsOwner(DreamObject item) {
        if (item == _owner)
            return true;

        var shown = item switch {
            DreamObjectMovable movable => movable.VisContentsIfMade,
            DreamObjectImage image => image.VisContentsIfMade,
            _ => null
        };
        if (shown == null)
            return false;

        foreach (var inner in shown._visContents) {
            if (ShowsOwner(inner))
                return true;
        }

        return false;
    }

    /// <summary>Puts value at index (from 0). False if it can't be in the list or is already there.</summary>
    public bool TryInsert(int index, DreamValue value) {
        if (!value.TryGetValueAsDreamObject(out var item) || item == null || _visContents.Contains(item) || ShowsOwner(item))
            return false;

        var entity = EntityUid.Invalid;
        var netEntity = NetEntity.Invalid;
        if (item is DreamObjectMovable movable) {
            movable.IncRef();
            _visContents.Insert(index, movable);
            entity = movable.Entity;
            netEntity = EntityManager.GetNetEntity(entity);
            (movable.VisHolders ??= new()).Add(this);
            movable.AddHolder(this);
            // A movable holder: the atom goes to the clients that get the holder. Else to all clients, with one
            // override for all such holders, gone with the last of them.
            if (!_drawn) {
                entity = EntityUid.Invalid;
            } else if (HolderEntity is { } holderEntity) {
                _pvsOverrideSystem?.AddDependent(holderEntity, entity);
                entity = EntityUid.Invalid;
            } else if (movable.VisGlobalHolders++ > 0) {
                entity = EntityUid.Invalid;
            }
        } else if (item is DreamObjectTurf turf) {
            turf.IncRef();
            _visContents.Insert(index, turf);
            // A turf is not an entity: its place goes in the entry, and the client draws it from its copy of the map
            VisTurfRef.TryEncode(turf.X, turf.Y, turf.Z, out netEntity);
            (turf.VisHolders ??= new()).Add(this);
            if (_drawn) {
                var ownerZ = OwnerZ;
                (_turfLinks ??= new())[turf] = ownerZ;
                var visTurfView = EntityManager.System<VisTurfViewSystem>();
                visTurfView.AddLink(ownerZ, turf.Z);
                // The view points read the turf's place when placed, so a moved turf (shuttle) is followed
                visTurfView.AddHolderTurf(_owner, turf);
            }
        } else if (item is DreamObjectImage image) {
            // BYOND keeps an /image or /mutable_appearance in the list. It isn't drawn here.
            image.IncRef();
            _visContents.Insert(index, image);
            image.AddHolder(this);
        } else {
            // BYOND 516 adds nothing and gives no error for null, an area, text, a number, a type, a file, an
            // icon or a datum
            return false;
        }

        // TODO: Only override the entity's visibility if its parent atom is visible
        if (entity != EntityUid.Invalid)
            _pvsOverrideSystem?.AddGlobalOverride(entity);

        UpdateLook(appearance => {
            // Add even an invalid one to keep this and _visContents in sync
            appearance.VisContents.Insert(index, netEntity);
        });
        return true;
    }

    public override void RemoveValue(DreamValue value) {
        if (value.TryGetValueAsDreamObject(out var item) && item != null)
            Remove(item);
    }

    public void Remove(DreamObject item) {
        // Remove by index so _visContents and appearance.VisContents stay in sync,
        // including the invalid UIDs deliberately inserted by AddValue above.
        int index = _visContents.LastIndexOf(item);
        if (index == -1)
            return;

        _visContents.RemoveAt(index);
        UpdateLook(appearance => {
            appearance.VisContents.RemoveAt(index);
        });
        Unlink(item);
        item.DecRef();
    }

    public override int GetLength() {
        return _visContents.Count;
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        if (!value.TryGetValueAsDreamObject(out var item) || item == null)
            return 0;

        if (end == 0 || end > _visContents.Count) end = _visContents.Count;
        for (var i = start; i <= end; i++) {
            if (_visContents[i - 1] == item)
                return i;
        }

        return 0;
    }

    /// <summary>The owner is deleted: its items are in no vis_contents of it (their vis_locs) any more</summary>
    public void ClearVisContentsRefs() {
        foreach (var visContent in _visContents) {
            Unlink(visContent);
            visContent.DecRef();
        }

        _visContents.Clear();
    }

    /// <summary>An item is deleted: it goes out of the list, as in BYOND</summary>
    public void DropDeleted(DreamObject deleted) {
        var index = _visContents.LastIndexOf(deleted);
        if (index == -1)
            return;

        // No DecRef: the object is in deletion
        _visContents.RemoveAt(index);
        Unlink(deleted);
        if (!_owner.Deleted)
            UpdateLook(appearance => {
                appearance.VisContents.RemoveAt(index);
            });
    }

    /// <summary>The item left this list: out of its vis_locs, and its PVS override goes with its last holder</summary>
    private void Unlink(DreamObject item) {
        (item as DreamObjectAtom)?.VisHolders?.Remove(this);
        if (item is not DreamObjectTurf)
            item.RemoveHolder(this);
        if (!_drawn)
            return;

        if (item is DreamObjectMovable movable) {
            if (HolderEntity is { } holderEntity)
                _pvsOverrideSystem?.RemoveDependent(holderEntity, movable.Entity);
            else if (--movable.VisGlobalHolders <= 0) {
                movable.VisGlobalHolders = 0;
                _pvsOverrideSystem?.RemoveGlobalOverride(movable.Entity);
            }
        } else if (item is DreamObjectTurf turf && _turfLinks != null && _turfLinks.Remove(turf, out var fromZ)) {
            var visTurfView = EntityManager.System<VisTurfViewSystem>();
            visTurfView.RemoveLink(fromZ, turf.Z);
            visTurfView.RemoveHolderTurf(_owner, turf);
        }
    }

    /// <summary>A turf in this list moved (a shuttle): its place in the appearance and its level link are new</summary>
    public void TurfMoved(DreamObjectTurf turf, int oldZ) {
        if (_turfLinks == null || !_turfLinks.TryGetValue(turf, out var fromZ))
            return;

        var visTurfView = EntityManager.System<VisTurfViewSystem>();
        visTurfView.RemoveLink(fromZ, oldZ);
        visTurfView.AddLink(fromZ, turf.Z);
        VisTurfRef.TryEncode(turf.X, turf.Y, turf.Z, out var netEntity);
        AtomManager.UpdateAppearance(_owner, appearance => {
            for (var i = 0; i < _visContents.Count; i++) {
                if (_visContents[i] == turf)
                    appearance.VisContents[i] = netEntity;
            }
        });
    }

    /// <summary>Another turf takes the place of one in this list</summary>
    public void SwapTurf(DreamObjectTurf old, DreamObjectTurf turf) {
        var index = _visContents.IndexOf(old);
        if (index == -1)
            return;
        if (_visContents.Contains(turf)) {
            Remove(old);
            return;
        }

        Unlink(old);
        turf.IncRef();
        _visContents[index] = turf;
        old.DecRef();
        (turf.VisHolders ??= new()).Add(this);
        if (!_drawn)
            return;

        VisTurfRef.TryEncode(turf.X, turf.Y, turf.Z, out var place);
        var ownerZ = OwnerZ;
        (_turfLinks ??= new())[turf] = ownerZ;
        var visTurfView = EntityManager.System<VisTurfViewSystem>();
        visTurfView.AddLink(ownerZ, turf.Z);
        visTurfView.AddHolderTurf(_owner, turf);
        AtomManager.UpdateAppearance(_owner, appearance => appearance.VisContents[index] = place);
    }

    /// <summary>The owner moved to another level: the links of its turfs are from the new level</summary>
    public void OwnerMoved() {
        if (_turfLinks == null || _turfLinks.Count == 0)
            return;

        var ownerZ = OwnerZ;
        var visTurfView = EntityManager.System<VisTurfViewSystem>();
        foreach (var (turf, fromZ) in _turfLinks.ToArray()) {
            if (fromZ == ownerZ)
                continue;
            visTurfView.RemoveLink(fromZ, turf.Z);
            visTurfView.AddLink(ownerZ, turf.Z);
            _turfLinks[turf] = ownerZ;
        }
    }

    public override bool ContainsValue(DreamValue value) {
        return value.TryGetValueAsDreamObject(out var item) && item != null && _visContents.Contains(item);
    }
}

/// <summary>
/// atom.vis_locs: the atoms and images whose vis_contents hold the atom. Read from the vis_contents lists; adding or
/// removing a holder changes that holder's vis_contents. /tg/'s SSvis_overlays deletes a shared overlay with no
/// vis_locs: always empty on OD, so plastic flaps lost theirs (TG-12).
/// </summary>
public sealed class DreamVisLocsList(DreamObjectDefinition listDef, DreamObjectAtom atom) : DreamList(listDef, 0) {
    private new List<DreamVisContentsList> Holders => atom.VisHolders ?? NoHolders;
    private static readonly List<DreamVisContentsList> NoHolders = new();

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        foreach (var holder in Holders.ToArray())
            yield return new(holder.Owner);
    }

    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsInteger(out var index))
            throw new DMException("bad index");
        if (index < 1)
            throw new DMException("list index out of bounds");
        if (index > Holders.Count)
            return DreamValue.Null; // Unlike vis_contents

        var owner = Holders[index - 1].Owner;
        owner.IncRef();
        return new DreamValue(owner);
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        throw new DMException("Cannot write to an index of a vis_locs list");
    }

    public override void AddValue(DreamValue value) {
        // Other values, and areas, have no vis_contents: BYOND ignores them
        if (value.TryGetValueAsDreamObject<DreamObjectImage>(out var image))
            image.VisContents.AddValue(new(atom));
        else if (value.TryGetValueAsDreamObject<DreamObjectAtom>(out var holder) && holder is not DreamObjectArea)
            holder.VisContents.AddValue(new(atom));
    }

    public override void AddWithOperandAssoc(DreamValue value, IDreamList? from) {
        AddValue(value); // No associations here
    }

    /// <summary>The list has no order of its own, so the index means nothing</summary>
    public override void Insert(int index, DreamValue value) {
        AddValue(value);
    }

    public override void Swap(int index1, int index2) {
        throw new DMException("Cannot swap the items of a vis_locs list");
    }

    public override void Resize(int size) {
        if (size > Holders.Count)
            throw new DMException("list index out of bounds");

        Cut(Math.Max(size, 0) + 1);
    }

    /// <summary>vis_locs = value</summary>
    public void Assign(DreamValue value) {
        if (value.TryGetValueAsDreamList(out var list) && list == this)
            return;

        var items = DreamVisContentsList.AssignedItems(value);
        Cut();
        foreach (var item in items) {
            AddValue(item);
            item.DecRef();
        }
    }

    public override void RemoveValue(DreamValue value) {
        if (!value.TryGetValueAsDreamObject(out var holder))
            return;

        Holders.Find(h => h.Owner == holder)?.Remove(atom);
    }

    public override void Cut(int start = 1, int end = 0) {
        var holders = Holders;
        if (end == 0 || end > holders.Count + 1) end = holders.Count + 1;
        if (start < 1 || start >= end)
            return;

        foreach (var holder in holders.GetRange(start - 1, end - start))
            holder.Remove(atom);
    }

    public override int GetLength() {
        return Holders.Count;
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        if (!value.TryGetValueAsDreamObject(out var holder))
            return 0;

        var holders = Holders;
        if (end == 0 || end > holders.Count) end = holders.Count;
        for (var i = Math.Max(start, 1); i <= end; i++) {
            if (holders[i - 1].Owner == holder)
                return i;
        }

        return 0;
    }

    public override bool ContainsValue(DreamValue value) {
        return FindValue(value) != 0;
    }
}

// atom.filters list
// Operates on an object's appearance
public sealed class DreamFilterList(DreamObjectDefinition listDef, DreamObject owner) : DreamList(listDef, 0) {
    private readonly List<DreamObjectFilter> _filterObjects = new();

    /// <summary>The atom (or image) whose filters these are</summary>
    public DreamObject Owner => owner;

    private DreamFilter CopyFilter(DreamFilter filter) {
        if (filter is DreamFilterColor color) {
            return new DreamFilterColor {
                FilterType = color.FilterType,
                FilterName = color.FilterName,
                Color = new ColorMatrix(color.Color),
                Space = color.Space,
                SetVars = color.SetVars
            };
        }

        //This is dynamic to prevent the compiler from optimising the SerializationManager.CreateCopy() call to the DreamFilter type
        //so we can preserve the subclass information. Setting it to DreamFilter instead will cause filter parameters to stop working.
        dynamic dynamicFilter = filter;
        return SerializationManager.CreateCopy(dynamicFilter, notNullableOverride: true); // Adding a filter creates a copy
    }

    public override void Cut(int start = 1, int end = 0) {
        start = start switch {
            < 0 => throw new ArgumentOutOfRangeException(nameof(start), start, "Parameter start is less than zero."),
            0 => 1,
            _ => start
        };

        int filterCount = GetAppearance().Filters.Length + 1;
        if (end == 0 || end > filterCount) end = filterCount;
        if (end <= start)
            return;

        AtomManager.UpdateAppearance(owner, appearance => {
            appearance.Filters.RemoveRange(start - 1, end - start);
        });
    }

    public int GetIndexOfFilter(DreamFilter filter) {
        ImmutableAppearance appearance = GetAppearance();
        for (int i = 0; i < appearance.Filters.Length; i++) {
            if (appearance.Filters[i] == filter)
                return i;
        }

        return -1;
    }

    public int GetIndexOfFilter(string filterName) {
        ImmutableAppearance appearance = GetAppearance();
        for (int i = 0; i < appearance.Filters.Length; i++) {
            if (appearance.Filters[i].FilterName == filterName)
                return i;
        }

        return -1;
    }

    public void SetFilter(int index, DreamFilter? filter) {
        AtomManager.UpdateAppearance(owner, appearance => {
            if (index < 1 || index > appearance.Filters.Count)
                throw new DMException($"Cannot index {index} on filter list");

            if (filter == null) { // Setting an index to null is the same as removing it ("filters[1] = null")
                appearance.Filters.RemoveAt(index - 1);
            } else {
                appearance.Filters[index - 1] = filter;
            }
        });
    }

    public override DreamValue GetValue(DreamValue key) {
        int filterIndex;
        if (key.TryGetValueAsString(out var filterName)) {
            filterIndex = GetIndexOfFilter(filterName) + 1; // We're 1-indexed while GetIndexOfFilter() is not
            if (filterIndex < 1) // If a filter by the name doesn't exist, it returns null
                return DreamValue.Null;
        } else {
            key.TryGetValueAsInteger(out filterIndex);
        }

        ImmutableAppearance appearance = GetAppearance();
        if (filterIndex < 1 || filterIndex > appearance.Filters.Length)
            throw new DMException($"Atom only has {appearance.Filters.Length} filter(s), cannot index {filterIndex}");

        DreamObjectFilter filterObject = ObjectTree.CreateObject<DreamObjectFilter>(ObjectTree.Filter);
        filterObject.Filter = appearance.Filters[filterIndex - 1];
        filterObject.AttachedTo = this;
        return new DreamValue(filterObject);
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        var filters = GetAppearance().Filters;

        // The list keeps one object for each filter. A copy of the values (a for loop) then has live objects.
        for (int i = 0; i < filters.Length; i++) {
            if (i < _filterObjects.Count && !_filterObjects[i].Deleted && _filterObjects[i].Filter == filters[i])
                continue;

            DreamObjectFilter filterObject = ObjectTree.CreateObject<DreamObjectFilter>(ObjectTree.Filter);
            filterObject.Filter = filters[i];
            filterObject.AttachedTo = this;
            if (i < _filterObjects.Count) {
                _filterObjects[i].DecRef();
                _filterObjects[i] = filterObject;
            } else {
                _filterObjects.Add(filterObject);
            }
        }

        while (_filterObjects.Count > filters.Length) {
            _filterObjects[^1].DecRef();
            _filterObjects.RemoveAt(_filterObjects.Count - 1);
        }

        var values = new DreamValue[_filterObjects.Count];
        for (int i = 0; i < values.Length; i++)
            values[i] = new DreamValue(_filterObjects[i]);

        return values;
    }

    protected override void HandleDeletion() {
        foreach (var filterObject in _filterObjects)
            filterObject.DecRef();

        _filterObjects.Clear();
        base.HandleDeletion();
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        if (!value.TryGetValueAsDreamObject<DreamObjectFilter>(out var filterObject) && !value.IsNull)
            throw new DMException($"Cannot set value of filter list to {value}");

        // A name replaces the filter with that name. A name that is not there does nothing.
        int filterIndex;
        if (key.TryGetValueAsString(out var filterName)) {
            filterIndex = GetIndexOfFilter(filterName) + 1;
            if (filterIndex < 1)
                return;
        } else if (!key.TryGetValueAsInteger(out filterIndex) || filterIndex < 1) {
            throw new DMException($"Invalid index into filter list: {key}");
        }

        SetFilter(filterIndex, filterObject?.Filter);
    }

    public override void AddValue(DreamValue value) {
        // A value that is not a filter, such as null, is ignored
        if (!value.TryGetValueAsDreamObject<DreamObjectFilter>(out var filterObject))
            return;

        DreamFilter copy = CopyFilter(filterObject.Filter);

        AtomManager.UpdateAppearance(owner, appearance => {
            appearance.Filters.Add(copy);
        });
    }

    public override void RemoveValue(DreamValue value) {
        int filterIndex = -1;
        if (value.TryGetValueAsString(out var filterName)) { // You can also do atom.filters -= "name"
            filterIndex = GetIndexOfFilter(filterName);
        } else if (value.TryGetValueAsDreamObject<DreamObjectFilter>(out var filterObject)) {
            filterIndex = GetIndexOfFilter(filterObject.Filter);
        }

        if (filterIndex < 0) // Failed to find the filter in the list
            return;

        AtomManager.UpdateAppearance(owner, appearance => {
            appearance.Filters.RemoveAt(filterIndex);
        });
    }

    public override int GetLength() {
        return GetAppearance().Filters.Length;
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        throw new NotImplementedException($".Find() is not yet implemented on {GetType()}");
    }

    private ImmutableAppearance GetAppearance() {
        ImmutableAppearance? appearance = AtomManager.MustGetAppearance(owner);
        if (appearance == null)
            throw new DMException("Atom has no appearance");

        return appearance;
    }
}

// client.screen list. As BYOND, it holds each object once, and a deleted object goes out of it.
// Each object knows the screen lists that hold it (its holders), so a deletion does not look at all clients.
public sealed class ClientScreenList(DreamObjectTree objectTree, ServerScreenOverlaySystem? screenOverlaySystem, DreamConnection connection)
    : DreamList(objectTree.List.ObjectDefinition, 0), DreamObject.IDropsDeleted {
    private readonly List<DreamValue> _screenObjects = new();

    /// <summary>The objects in the screen, in order. Read only.</summary>
    public IReadOnlyList<DreamValue> ScreenObjects => _screenObjects;

    protected override void HandleDeletion() {
        Cut();
        base.HandleDeletion();
    }

    public override bool ContainsValue(DreamValue value) {
        return value.TryGetValueAsDreamObject<DreamObjectMovable>(out var movable) && movable.HasHolder(this);
    }

    /// <summary>The object is deleted: it goes out of the list, and the client is told in this tick's screen changes</summary>
    public void DropDeleted(DreamObject deleted) {
        if (deleted is not DreamObjectMovable movable)
            return;

        var index = _screenObjects.FindIndex(v => v.TryGetValueAsDreamObject(out var o) && o == deleted);
        if (index < 0)
            return;

        // No DecRef: the object is in deletion
        _screenObjects.RemoveAt(index);
        screenOverlaySystem?.RemoveScreenObject(connection, movable);
    }

    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsInteger(out var screenIndex) || screenIndex < 1 || screenIndex > _screenObjects.Count)
            throw new DMException($"Invalid index into screen list: {key}");

        var value = _screenObjects[screenIndex - 1];
        value.IncRef();
        return value;
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return _screenObjects;
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        return _screenObjects;
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        throw new DMException("Cannot write to an index of a screen list");
    }

    public override void AddWithOperandAssoc(DreamValue value, IDreamList? from) {
        AddValue(value); // No associations here
    }

    public override void AddValue(DreamValue value) {
        if (!value.TryGetValueAsDreamObject<DreamObjectMovable>(out var movable))
            return;

        // BYOND: an object already in the screen is not added again
        if (movable.HasHolder(this))
            return;

        movable.AddHolder(this);
        _screenObjects.Add(value);
        value.IncRef();
        screenOverlaySystem?.AddScreenObject(connection, movable);
    }

    public override void RemoveValue(DreamValue value) {
        if (!value.TryGetValueAsDreamObject<DreamObjectMovable>(out var movable) || !movable.HasHolder(this))
            return;

        // Removing what is not in the list changes nothing; the removal must not cancel an add in the same tick
        if (!_screenObjects.Remove(value))
            return;

        movable.RemoveHolder(this);
        value.DecRef();
        screenOverlaySystem?.RemoveScreenObject(connection, movable);
    }

    public override void Cut(int start = 1, int end = 0) {
        if (end == 0 || end > _screenObjects.Count + 1) end = _screenObjects.Count + 1;

        var cut = _screenObjects.GetRange(start - 1, end - start);
        _screenObjects.RemoveRange(start - 1, end - start);
        foreach (var value in cut) {
            using var _ = value;
            if (!value.TryGetValueAsDreamObject<DreamObjectMovable>(out var movable))
                continue;

            movable.RemoveHolder(this);
            screenOverlaySystem?.RemoveScreenObject(connection, movable);
        }
    }

    public override int GetLength() {
        return _screenObjects.Count;
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        if (end == 0 || end > _screenObjects.Count) end = _screenObjects.Count;

        for (var i = start; i <= end; i++) {
            if (_screenObjects[i - 1].Equals(value))
                return i;
        }

        return 0;
    }
}

// client.images list. As BYOND, it holds each image once, and a deleted image goes out of it.
public sealed class ClientImagesList(DreamObjectTree objectTree, ServerClientImagesSystem? clientImagesSystem, DreamConnection connection)
    : DreamList(objectTree.List.ObjectDefinition, 0), DreamObject.IDropsDeleted {
    private readonly List<DreamValue> _imageObjects = new();

    protected override void HandleDeletion() {
        Cut();
        base.HandleDeletion();
    }

    public void DropDeleted(DreamObject deleted) {
        if (deleted is not DreamObjectImage image)
            return;

        var index = _imageObjects.FindIndex(v => v.TryGetValueAsDreamObject(out var o) && o == deleted);
        if (index < 0)
            return;

        // No DecRef: the image is in deletion
        _imageObjects.RemoveAt(index);
        clientImagesSystem?.RemoveImageObject(connection, image);
    }

    /// <summary>Before the image's loc changes: the client drops it from the old loc</summary>
    public void HideImage(DreamObjectImage image) {
        clientImagesSystem?.RemoveImageObject(connection, image);
    }

    /// <summary>After the image's loc changed: the client draws it on the new loc</summary>
    public void ShowImage(DreamObjectImage image) {
        clientImagesSystem?.AddImageObject(connection, image);
    }

    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsInteger(out var imageIndex) || imageIndex < 1 || imageIndex > _imageObjects.Count)
            throw new DMException($"Invalid index into client images list: {key}");

        var value = _imageObjects[imageIndex - 1];
        value.IncRef();
        return value;
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return _imageObjects;
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        return _imageObjects;
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        throw new DMException("Cannot write to an index of a client images list");
    }

    public override void AddWithOperandAssoc(DreamValue value, IDreamList? from) {
        AddValue(value); // No associations here
    }

    public override void AddValue(DreamValue value) {
        // BYOND: an image already in the list is not added again
        if (!value.TryGetValueAsDreamObject<DreamObjectImage>(out var image) || image.HasHolder(this))
            return;

        image.AddHolder(this);
        clientImagesSystem?.AddImageObject(connection, image);
        value.IncRef(); // the list keeps the image, as BYOND
        _imageObjects.Add(value);
    }

    public override void RemoveValue(DreamValue value) {
        if (!value.TryGetValueAsDreamObject<DreamObjectImage>(out var image) || !image.HasHolder(this))
            return;

        var index = _imageObjects.IndexOf(value);
        if (index < 0)
            return;

        image.RemoveHolder(this);
        clientImagesSystem?.RemoveImageObject(connection, image);
        _imageObjects[index].DecRef();
        _imageObjects.RemoveAt(index);
    }

    public override void Cut(int start = 1, int end = 0) {
        if (end == 0 || end > _imageObjects.Count + 1) end = _imageObjects.Count + 1;

        for (int i = start - 1; i < end - 1; i++) {
            if (!_imageObjects[i].TryGetValueAsDreamObject<DreamObjectImage>(out var image))
                continue;

            image.RemoveHolder(this);
            clientImagesSystem?.RemoveImageObject(connection, image);
        }

        for (int i = start - 1; i < end - 1; i++)
            _imageObjects[i].DecRef();
        _imageObjects.RemoveRange(start - 1, end - start);
    }

    public override int GetLength() {
        return _imageObjects.Count;
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        if (end == 0 || end > _imageObjects.Count) end = _imageObjects.Count;
        for (var i = start; i <= end; i++) {
            if (_imageObjects[i - 1].Equals(value))
                return i;
        }

        return 0;
    }

    public override bool ContainsValue(DreamValue value) =>
        value.TryGetValueAsDreamObject<DreamObjectImage>(out var image) && image.HasHolder(this);
}

// world.contents list
// Operates on a list of all atoms
public sealed class WorldContentsList(DreamObjectDefinition listDef, AtomManager atomManager) : DreamList(listDef, 0) {
    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsInteger(out var index))
            throw new DMException($"Invalid index into world contents list: {key}");
        if (index < 1 || index > atomManager.AtomCount)
            throw new DMException($"Out of bounds index on world contents list: {index}");

        var element = atomManager.EnumerateAtoms().ElementAt(index - 1); // Ouch
        element.IncRef();
        return new DreamValue(element);
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        return AtomManager.EnumerateAtoms().Select(atom => new DreamValue(atom));
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        throw new DMException("Cannot set the value of world contents list");
    }

    public override void AddValue(DreamValue value) {
        throw new DMException("Cannot append to world contents list");
    }

    public override void Cut(int start = 1, int end = 0) {
        throw new DMException("Cannot cut world contents list");
    }

    public override int GetLength() {
        return atomManager.AtomCount;
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        if (end == 0 || end > atomManager.AtomCount) end = atomManager.AtomCount;

        var index = 0;
        foreach (var atom in atomManager.EnumerateAtoms()) {
            index++;

            if (index >= start && new DreamValue(atom).Equals(value))
                return index;
            if (index >= end)
                return 0;
        }

        return 0;
    }

    public override bool ContainsValue(DreamValue value) {
        // world.contents is a list of every atom that exists,
        // so this should be equivalent across the board
        return value.TryGetValueAsDreamObject<DreamObjectAtom>(out _);
    }
}

/// <summary>The contents of a turf, area or movable. Adding and removing doesn't call Enter() or Exit().</summary>
public abstract class AtomContentsList(DreamObjectDefinition listDef) : DreamList(listDef, 0) {
    protected abstract void TakeOut(DreamObjectAtom atom);

    /// <summary>Handles contents = value. A list replaces the contents, anything else just empties them.</summary>
    public void Assign(DreamValue value) {
        // Copy it first, it might be this same list
        var values = value.TryGetValueAsIDreamList(out var list) ? list.CopyToArray() : Array.Empty<DreamValue>();
        foreach (var item in values)
            item.IncRef();

        try {
            Cut();
            foreach (var item in values)
                AddValue(item);
        } finally {
            foreach (var item in values)
                item.DecRef();
        }
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        throw new DMException("Cannot set an index of a contents list");
    }

    public override void RemoveValue(DreamValue value) {
        if (value.TryGetValueAsDreamObject<DreamObjectAtom>(out var atom))
            TakeOut(atom);
    }

    // The index is ignored, contents have their own order
    public override void Insert(int index, DreamValue value) {
        AddValue(value);
    }

    public override void Swap(int index1, int index2) {
        throw new DMException("Cannot swap items of a contents list");
    }

    public override void Resize(int size) {
        if (size < 0 || size > GetLength())
            throw new DMException($"Cannot set the length of a contents list to {size}");

        Cut(size + 1);
    }

    public override void Cut(int start = 1, int end = 0) {
        var values = CopyToArray();
        start = Math.Max(start, 1);
        if (end == 0 || end > values.Length + 1) end = values.Length + 1;
        if (end <= start)
            return;

        // Moving one out can delete others, so hold a ref to each
        var cut = values.AsSpan(start - 1, end - start);
        foreach (var item in cut)
            item.IncRef();

        try {
            foreach (var item in cut)
                RemoveValue(item);
        } finally {
            foreach (var item in cut)
                item.DecRef();
        }
    }
}

// turf.contents list
public sealed class TurfContentsList(DreamObjectDefinition listDef, DreamObjectTurf turf) : AtomContentsList(listDef) {
    private IDreamMapManager.Cell Cell => turf.Cell;

    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsInteger(out var index))
            throw new DMException($"Invalid index into turf contents list: {key}");
        if (index < 1 || index > GetLength())
            throw new DMException($"Out of bounds index on turf contents list: {index}");

        var movables = Cell.Movables;
        var value = index <= movables.Count ? movables[index - 1] : Cell.Covering![index - movables.Count - 1];
        value.IncRef();
        return new DreamValue(value);
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    // Movables on the turf, then movables from other turfs whose bounds cover it
    public override IEnumerable<DreamValue> EnumerateValues() {
        foreach (var movable in Cell.Movables)
            yield return new(movable);
        if (Cell.Covering == null)
            yield break;
        foreach (var movable in Cell.Covering)
            yield return new(movable);
    }

    // for (x in turf): no enumerator and no growing array
    public override DreamValue[] CopyToArray() {
        var values = new DreamValue[GetLength()];
        CopyInto(values);
        return values;
    }

    public override bool TryRentCopy(out DreamValue[]? rented, out int count) {
        count = GetLength();
        rented = count > 0 ? System.Buffers.ArrayPool<DreamValue>.Shared.Rent(count) : null;
        if (rented != null)
            CopyInto(rented);
        return true;
    }

    private void CopyInto(DreamValue[] values) {
        var movables = Cell.Movables;
        for (var i = 0; i < movables.Count; i++)
            values[i] = new(movables[i]);
        var covering = Cell.Covering;
        if (covering == null)
            return;
        for (var i = 0; i < covering.Count; i++)
            values[movables.Count + i] = new(covering[i]);
    }

    public override void AddValue(DreamValue value) {
        if (!value.TryGetValueAsDreamObject<DreamObjectMovable>(out var movable))
            throw new DMException($"Cannot add {value} to turf contents");

        movable.SetLoc(Cell.Turf);
    }

    // Ignore movables that only overlap the turf
    protected override void TakeOut(DreamObjectAtom atom) {
        if (atom is DreamObjectMovable movable && movable.Loc == turf)
            movable.SetLoc(null);
    }

    public override int GetLength() {
        return Cell.Movables.Count + (Cell.Covering?.Count ?? 0);
    }

    // BYOND's Find() does not see the covering movables
    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        if (end == 0 || end > Cell.Movables.Count) end = Cell.Movables.Count;

        for (var i = start; i <= end; i++) {
            if (new DreamValue(Cell.Movables[i - 1]).Equals(value))
                return i;
        }

        return 0;
    }

    public override bool ContainsValue(DreamValue value) {
        if (!value.TryGetValueAsDreamObject<DreamObjectMovable>(out var dreamObject))
            return false;

        return dreamObject.Loc == turf || (Cell.Covering?.Contains(dreamObject) ?? false);
    }
}

// area.contents list
public sealed class AreaContentsList(DreamObjectDefinition listDef, DreamObjectArea area) : AtomContentsList(listDef) {
    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsInteger(out var index))
            throw new DMException($"Invalid index into area contents list: {key}");

        foreach (var turf in area.OrderedTurfs) {
            if (index < 1)
                break;

            if (index == 1) { // The index references this turf
                turf.IncRef();
                return new(turf);
            }

            index -= 1;
            // Only movables on the turf: a wide one is listed once, at its own turf
            var movables = turf.Cell.Movables;
            int contentsLength = movables.Count;

            if (index <= contentsLength) { // The index references one of the turf's contents
                var contentsItem = movables[index - 1];
                contentsItem.IncRef();
                return new(contentsItem);
            }

            index -= contentsLength;
        }

        throw new DMException($"Out of bounds index on turf contents list: {key}");
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        foreach (var turf in area.OrderedTurfs) {
            yield return new(turf);

            foreach (var movable in turf.Cell.Movables)
                yield return new(movable);
        }
    }

    public override void AddValue(DreamValue value) {
        if (value.TryGetValueAsDreamObject<DreamObjectTurf>(out var turf))
            turf.Cell.Area = area;
        else if (value.TryGetValueAsDreamObject<DreamObjectMovable>(out var movable))
            movable.SetLoc(area);
        else
            throw new DMException($"Cannot add {value} to area contents");
    }

    // Only turfs can be removed from an area, along with their contents
    protected override void TakeOut(DreamObjectAtom atom) {
        if (atom is DreamObjectTurf turf && turf.Cell.Area == area)
            turf.Cell.Area = DreamMapManager.DefaultArea;
    }

    public override int GetLength() {
        int length = area.Turfs.Count;

        foreach (var turf in area.Turfs)
            length += turf.Cell.Movables.Count;

        return length;
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        if (end == 0 || end > GetLength()) end = GetLength();

        var index = 0;
        foreach (var content in EnumerateValues()) {
            index++;

            if (index >= start && content.Equals(value))
                return index;
            if (index >= end)
                return 0;
        }

        return 0;
    }

    public override bool ContainsValue(DreamValue value) {
        if (!value.TryGetValueAsDreamObject<DreamObjectAtom>(out var atom))
            return false;

        if (atom is DreamObjectArea) // areas do not contain themselves
            return false;

        var (x, y, z) = AtomManager.GetAtomPosition(atom);
        if (!DreamMapManager.TryGetCellAt((x, y), z, out var cell))
            return false;

        return cell.Area == area;
    }
}

// mob.contents, obj.contents list
public sealed class MovableContentsList(DreamObjectDefinition listDef, DreamObjectMovable owner) : AtomContentsList(listDef) {
    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsInteger(out var index))
            throw new DMException($"Invalid index into movable contents list: {key}");
        if (index < 1 || index > GetLength())
            throw new DMException($"Out of bounds index on movable contents list: {index}");

        var value = owner.Inside![index - 1];
        value.IncRef();
        return new DreamValue(value);
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        return CopyToArray();
    }

    public override DreamValue[] CopyToArray() {
        var inside = owner.Inside;
        if (inside is not { Count: > 0 })
            return Array.Empty<DreamValue>();

        var values = new DreamValue[inside.Count];
        for (var i = 0; i < values.Length; i++)
            values[i] = new(inside[i]);
        return values;
    }

    public override bool TryRentCopy(out DreamValue[]? rented, out int count) {
        var inside = owner.Inside;
        count = inside?.Count ?? 0;
        rented = count > 0 ? System.Buffers.ArrayPool<DreamValue>.Shared.Rent(count) : null;
        for (var i = 0; i < count; i++)
            rented![i] = new(inside![i]);
        return true;
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        var inside = owner.Inside;
        if (inside == null)
            return 0;
        if (end == 0 || end > inside.Count) end = inside.Count;

        for (var i = Math.Max(start, 1); i <= end; i++) {
            if (new DreamValue(inside[i - 1]).Equals(value))
                return i;
        }

        return 0;
    }

    public override void AddValue(DreamValue value) {
        if (!value.TryGetValueAsDreamObject<DreamObjectMovable>(out var dreamObject))
            throw new DMException($"Cannot add {value} to movable contents");

        dreamObject.SetLoc(owner);
    }

    protected override void TakeOut(DreamObjectAtom atom) {
        if (atom is DreamObjectMovable movable && movable.Loc == owner)
            movable.SetLoc(null);
    }

    public override bool ContainsValue(DreamValue value) {
        if (!value.TryGetValueAsDreamObject<DreamObjectMovable>(out var dreamObject))
            return false;

        return dreamObject.Loc == owner;
    }

    public override int GetLength() {
        return owner.Inside?.Count ?? 0;
    }
}

// proc args list
internal sealed class ProcArgsList(DreamObjectDefinition listDef, ProcState state) : DreamList(listDef, 0) {
    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsInteger(out var index))
            throw new DMException($"Invalid index into args list: {key}");
        if (index < 1 || index > state.ArgumentCount)
            throw new DMException($"Out of bounds index on args list: {index}");

        var value = state.GetArguments()[index - 1];
        value.IncRef();
        return value;
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        for (int i = 0; i < state.ArgumentCount; i++)
            yield return state.GetArguments()[i];
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        if (!key.TryGetValueAsInteger(out var index))
            throw new DMException($"Invalid index into args list: {key}");
        if (index < 1 || index > state.ArgumentCount)
            throw new DMException($"Out of bounds index on args list: {index}");

        state.SetArgument(index - 1, value);
    }

    public override void AddValue(DreamValue value) {
        throw new DMException("Cannot add new values to args list");
    }

    public override void RemoveValue(DreamValue value) {
        throw new DMException("Cannot remove values to args list");
    }

    public override void Cut(int start = 1, int end = 0) {
        throw new DMException("Cannot cut args list");
    }

    public override int GetLength() {
        return state.ArgumentCount;
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        throw new NotImplementedException($".Find() is not yet implemented on {GetType()}");
    }
}

// Savefile Dir List - always synced with the savefile's current directory. Only stores keys, in the order they were made.
// Directories whose names start with "." (where objects are stored) are not listed.
public sealed class SavefileDirList(DreamObjectDefinition listDef, DreamObjectSavefile backedSaveFile) : DreamList(listDef, 0) {
    private List<string> Names => backedSaveFile.CurrentDir.ChildNames.Where(name => !name.StartsWith('.')).ToList();

    /// <summary>A number past either end gives null. Other indexes are an error, as in BYOND.</summary>
    public override DreamValue GetValue(DreamValue key) {
        if (!key.TryGetValueAsInteger(out var index))
            throw new DMException("bad index");
        if (index < 1 || index > Names.Count)
            return DreamValue.Null;
        return new DreamValue(Names[index - 1]);
    }

    public override bool ContainsValue(DreamValue value) {
        return value.TryGetValueAsString(out var str) && backedSaveFile.HasDir(str);
    }

    [Obsolete("Deprecated. Use EnumerateValues() instead.")]
    public override List<DreamValue> GetValues() {
        return EnumerateValues().ToList();
    }

    public override IEnumerable<DreamValue> EnumerateValues() {
        foreach (string value in Names)
            yield return new DreamValue(value);
    }

    /// <summary>Renames the directory at index, which keeps its place.</summary>
    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        if (!key.TryGetValueAsInteger(out var index))
            throw new DMException("bad index");
        var names = Names;
        if (!value.TryGetValueAsString(out var valueStr) || index < 1 || index > names.Count)
            return;

        backedSaveFile.RenameSavefileDir(names[index - 1], valueStr);
    }

    public override void AddValue(DreamValue value) {
        if (value.TryGetValueAsString(out var valueStr))
            backedSaveFile.AddSavefileDir(valueStr);
    }

    public override void RemoveValue(DreamValue value) {
        if (value.TryGetValueAsString(out var valueStr))
            backedSaveFile.RemoveSavefileDir(valueStr);
    }

    public override void Cut(int start = 1, int end = 0) {
        backedSaveFile.ClearSavefileDirs();
    }

    public override int GetLength() {
        return Names.Count;
    }

    public override int FindValue(DreamValue value, int start = 1, int end = 0) {
        if (!value.TryGetValueAsString(out var name))
            return 0;
        int index = Names.IndexOf(name);
        return index < 0 ? 0 : index + 1;
    }
}
