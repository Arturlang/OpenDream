using System.Linq;
using JetBrains.Annotations;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.Objects.Types;

// TODO: An arglist given to New() can be used to initialize an alist with values
public sealed class DreamAssocList(DreamObjectDefinition aListDef, int size) : DreamObject(aListDef), IDreamList {
    public bool IsAssociative => true;

    private static readonly Dictionary<DreamValue, DreamValue> NoValues = new();

    // Null until the first key: 2 million of these are empty on a Goonstation map
    private Dictionary<DreamValue, DreamValue>? _table = size > 0 ? new(size) : null;

    /// <summary>To read or to remove from</summary>
    private Dictionary<DreamValue, DreamValue> _values => _table ?? NoValues;

    private Dictionary<DreamValue, DreamValue> ValuesToAdd => _table ??= new();

    public DreamAssocList(DreamObjectDefinition listDef, Dictionary<DreamValue, DreamValue>? values) : this(listDef, 0) {
        if (values is { Count: > 0 })
            _table = values;
    }

    /// <summary>Keys, and about how many bytes the table takes (MemoryCensus)</summary>
    internal (int Items, long Bytes) MeasureStorage() => (_values.Count, AssocTable.DictionaryBytes(_table));

    /// <summary>Read-only access for the memory census</summary>
    internal Dictionary<DreamValue, DreamValue> HeldAssoc => _values;

    /// <summary>For the census of lists: a hash of the content, keys, slots, kind</summary>
    internal (ulong Hash, int Items, int Slots, string Kind) ReadContent() {
        ulong hash = 0;
        foreach (var (key, value) in _values)
            hash += Memory.MemoryCensus.Mix((uint)key.SameHash() + 1UL, (uint)value.SameHash());
        return (hash, _values.Count, _values.Capacity, "alist");
    }

    /// <summary>Gives back room for more keys</summary>
    internal void Pack() {
        if (_table is { Count: 0 })
            _table = null;
        else if (_table != null)
            AssocTable.TrimDictionary(_table);
    }

    protected override void HandleDeletion() {
        foreach (var pair in _values) {
            pair.Key.DecRef();
            pair.Value.DecRef();
        }

        base.HandleDeletion();
    }

    public void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        if (_values.TryGetValue(key, out var oldValue))
            oldValue.DecRef();
        else
            key.IncRef();

        ValuesToAdd[key] = value;
        value.IncRef();
    }

    [MustDisposeResource]
    public DreamValue GetValue(DreamValue key) {
        if (!_values.TryGetValue(key, out var value))
            return DreamValue.Null;

        value.IncRef();
        return value;
    }

    public bool ContainsKey(DreamValue key) {
        return _values.ContainsKey(key);
    }

    public override DreamValue OperatorIndex(DreamValue index, DMProcState state) {
        return GetValue(index);
    }

    public IEnumerable<DreamValue> EnumerateValues() {
        return _values.Keys; // The keys, counter-intuitively
    }

    public int GetLength() {
        return _values.Count;
    }

    public void Cut(int start = 1, int end = 0) {
        if (start != 1 && start != 0) {
            throw new DMException($"Cut() was called with non-default start value of {start}.");
        }

        if (end != 0 && end != _values.Count + 1) { // Cut() passes the whole range, end = length + 1
            throw new DMException($"Cut() was called with non-default end value of {end}.");
        }

        foreach (var value in _values) {
            value.Key.DecRef();
            value.Value.DecRef();
        }

        _values.Clear();
    }

    public List<DreamValue> GetValues() {
        return _values.Keys.ToList();
    }

    public IReadOnlyDictionary<DreamValue, DreamValue> GetAssociativeValues() {
        return _values;
    }

    public void RemoveValue(DreamValue value) {
        // Covers upstream's guarded key DecRef and additionally releases the
        // associated value, which would otherwise leak a reference.
        if (!_values.Remove(value, out var associatedValue))
            return;

        value.DecRef();
        associatedValue.DecRef();
    }

    public IEnumerable<KeyValuePair<DreamValue, DreamValue>> EnumerateAssocValues() {
        return _values;
    }

    public DreamValue[] CopyToArray() {
        var array = new DreamValue[_values.Count];

        _values.Keys.CopyTo(array, 0);
        return array;
    }

    public Dictionary<DreamValue, DreamValue> CopyAssocValues() {
        return new(_values);
    }

    public void AddValue(DreamValue value) {
        if (ContainsValue(value)) {
            return; // calling Add("c") on alist("c" = 5) does not change anything
        }

        ValuesToAdd[value] = DreamValue.Null;
        value.IncRef();
    }

    public IDreamList CreateCopy(int start = 1, int end = 0) {
        if ((start != 1 && start != 0) || (end != 0 && end != _values.Count + 1)) { // Copy() passes end = length + 1
            throw new DMException("list index out of bounds");
        }

        var copyValues = new Dictionary<DreamValue, DreamValue>(_values);
        foreach (var value in _values) {
            value.Key.IncRef();
            value.Value.IncRef();
        }

        return new DreamAssocList(ObjectDefinition, copyValues);
    }

    public int FindValue(DreamValue value, int start = 1, int end = 0) {
        // Unlike list.Find(), alist.Find() doesn't pay attention to start and end, and returns a boolean 0/1 instead of the position of the found object
        if (ContainsValue(value)) {
            return 1;
        }

        return 0;
    }

    protected override bool TryGetVar(string varName, out DreamValue value) {
        if (varName == "len") {
            value = new(GetLength());
            return true;
        }

        return base.TryGetVar(varName, out value);
    }

    protected override void SetVar(string varName, DreamValue value) {
        if (varName == "len") {
            // Non-nums become 0 which is parity w/ BYOND
            if (value.TryGetValueAsInteger(out var newLen) && newLen != 0) {
                throw new DMException("length of strict associative list can only be set to 0");
            }

            // alists specifically will always either runtime or get set to 0 and cut
            Cut();
        } else {
            base.SetVar(varName, value);
        }
    }

    public void Insert(int index, DreamValue value) {
        throw new DMException("insert not allowed for this list");
    }

    public void Swap(int index1, int index2) {
        throw new DMException("swap not allowed for this list");
    }

    public bool ContainsValue(DreamValue value) {
        return _values.ContainsKey(value);
    }

    public override DreamValue OperatorAdd(DreamValue b, DMProcState state) {
        var listCopy = (DreamAssocList)CreateCopy();

        listCopy.AppendItems(b, true);
        return new DreamValue(listCopy);
    }

    /// <summary>
    /// Adds the keys of b that are not here. BYOND 516: for + and += a /list's association also replaces
    /// the value of a key that is here; an /alist's does not, nor does any for | and |=.
    /// </summary>
    private void AppendItems(DreamValue b, bool listAssocReplaces) {
        if (!b.TryGetValueAsIDreamList(out var bList)) {
            AddValue(b);
            return;
        }

        if (bList == this)
            return;

        var replaces = listAssocReplaces && bList is DreamList;
        foreach (var key in bList.CopyToArray()) {
            var has = DreamList.TryGetOperandAssoc(bList, key, out var assoc);
            if (!ContainsKey(key))
                SetValue(key, has ? assoc : DreamValue.Null);
            else if (has && replaces)
                SetValue(key, assoc);
        }
    }

    /// <summary>a &amp; b: the keys here that are in b (or are b), with their values here</summary>
    public DreamAssocList Intersect(DreamValue b) {
        var listCopy = (DreamAssocList)CreateCopy();
        listCopy.MaskItems(b);
        return listCopy;
    }

    public override DreamValue OperatorSubtract(DreamValue b, DMProcState state) {
        DreamAssocList listCopy;

        if (b.TryGetValueAsIDreamList(out var bList)) {
            if (bList == this) {
                return new DreamValue(ObjectTree.CreateAssocList());
            }

            listCopy = (DreamAssocList)CreateCopy();
            foreach (DreamValue value in bList.EnumerateValues()) {
                listCopy.RemoveValue(value);
            }
        } else {
            listCopy = (DreamAssocList)CreateCopy();
            listCopy.RemoveValue(b);
        }

        return new DreamValue(listCopy);
    }

    public override DreamValue OperatorOr(DreamValue b, DMProcState state) {
        var listCopy = (DreamAssocList)CreateCopy();

        listCopy.AppendItems(b, false);
        return new DreamValue(listCopy);
    }

    public override DreamValue OperatorCombine(DreamValue b) {
        AppendItems(b, false);
        IncRef();
        return new(this);
    }

    public override DreamValue OperatorAppend(DreamValue b) {
        AppendItems(b, true);
        IncRef();
        return new(this);
    }

    public override DreamValue OperatorRemove(DreamValue b) {
        if (b.TryGetValueAsIDreamList(out var bList)) {
            if (bList == this) {
                Cut();
            } else {
                foreach (var value in bList.EnumerateValues()) {
                    RemoveValue(value);
                }
            }
        } else {
            RemoveValue(b);
        }

        IncRef();
        return new(this);
    }

    public override DreamValue OperatorMask(DreamValue b) {
        MaskItems(b);
        IncRef();
        return new(this);
    }

    private void MaskItems(DreamValue b) {
        if (b.TryGetValueAsIDreamList(out var bList)) {
            if (bList != this) {
                foreach (var value in CopyToArray()) {
                    if (!bList.ContainsValue(value)) {
                        RemoveValue(value);
                    }
                }
            }
        } else {
            if (!ContainsKey(b)) {
                Cut();
            } else {
                using var item = GetValue(b);
                Cut();
                SetValue(b, item);
            }
        }
    }

    public override DreamValue OperatorEquivalent(DreamValue b) {
        if (!b.TryGetValueAsIDreamList(out var secondList)) {
            return DreamValue.False;
        }

        if (secondList == this) {
            return DreamValue.True;
        }

        if (GetLength() != secondList.GetLength()) {
            return DreamValue.False;
        }

        foreach (var pair in secondList.EnumerateAssocValues()) {
            if (!ContainsKey(pair.Key)) {
                return DreamValue.False;
            }

            using var temp = GetValue(pair.Key);
            if (!temp.Equals(pair.Value)) {
                return DreamValue.False;
            }
        }

        return DreamValue.True;
    }
}
