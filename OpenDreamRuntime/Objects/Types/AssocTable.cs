using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// The associations of a DreamList. Most lists have 1-4 keys: up to <see cref="MaxSmall"/> keys sit in one array that
/// is searched in order, which costs a third of a Dictionary's bytes. More keys move to a Dictionary.
/// A key matches as in a Dictionary: the hash taken when it was added, then Equals. So a key whose object is deleted
/// later matches nothing, not even null.
/// </summary>
public sealed class AssocTable : IReadOnlyDictionary<DreamValue, DreamValue> {
    public const int MaxSmall = 16;

    private struct Entry {
        public DreamValue Key;
        public DreamValue Value;
        public int Hash;
    }

    // After the move to a Dictionary: the keys whose object was deleted while small. A Dictionary keeps their old
    // hash, so they stay in it, found by no key; here too.
    private Entry[]? _entries;
    private int _count;
    private Dictionary<DreamValue, DreamValue>? _dict;

    public AssocTable(int capacity) {
        if (capacity > MaxSmall)
            _dict = new Dictionary<DreamValue, DreamValue>(capacity);
        else
            _entries = new Entry[Math.Max(capacity, 1)];
    }

    /// <summary>More than one list has it, so it must not change: a list that is to change takes a <see cref="Clone"/></summary>
    public bool Shared;

    public AssocTable Clone() {
        var clone = new AssocTable(1) { _count = _count, _entries = (Entry[]?)_entries?.Clone() };
        if (_dict != null)
            clone._dict = new Dictionary<DreamValue, DreamValue>(_dict);
        return clone;
    }

    /// <summary>Gives back room for more keys</summary>
    public void Trim() {
        if (_dict != null)
            TrimDictionary(_dict);
        else if (_entries!.Length > Math.Max(_count, 1))
            Array.Resize(ref _entries, Math.Max(_count, 1));
    }

    /// <summary>A Dictionary at least doubles when it's full, so up to half of it is empty</summary>
    public static void TrimDictionary(Dictionary<DreamValue, DreamValue> dict) {
        if (dict.Capacity > dict.Count + dict.Count / 4 + 8)
            dict.TrimExcess();
    }

    /// <summary>If the other has the same keys and values in the same order. False when either is a Dictionary.</summary>
    public bool IsSameAs(AssocTable other) {
        if (_dict != null || other._dict != null || _count != other._count)
            return false;

        for (var i = 0; i < _count; i++) {
            ref var a = ref _entries![i];
            ref var b = ref other._entries![i];
            if (a.Hash != b.Hash || !a.Key.IsSameAs(b.Key) || !a.Value.IsSameAs(b.Value))
                return false;
        }

        return true;
    }

    public int SameHash() {
        var hash = _count;
        for (var i = 0; i < _count; i++)
            hash = HashCode.Combine(hash, _entries![i].Hash, _entries[i].Value.SameHash());
        return hash;
    }

    public int Count => (_dict?.Count ?? 0) + _count;

    /// <summary>About how many bytes the table takes</summary>
    public long StorageBytes => 64 + (_entries?.Length ?? 0) * 40L + DictionaryBytes(_dict);

    /// <summary>A Dictionary's own fields, and an entry (hash, next, key, value) and a bucket for each slot</summary>
    public static long DictionaryBytes(Dictionary<DreamValue, DreamValue>? dict) =>
        dict == null ? 0 : 80 + dict.Capacity * 44L;

    /// <summary>True while the keys are in the small array (for tests)</summary>
    public bool IsSmall => _dict == null;

    private int IndexOf(DreamValue key) {
        var hash = key.GetHashCode();
        var entries = _entries!;
        for (int i = 0; i < _count; i++) {
            if (entries[i].Hash != hash)
                continue;

            // A copy: Equals clears a deleted object from the value it is called on
            var stored = entries[i].Key;
            if (stored.Equals(key))
                return i;
        }

        return -1;
    }

    public bool TryGetValue(DreamValue key, out DreamValue value) {
        if (_dict != null)
            return _dict.TryGetValue(key, out value);

        var index = IndexOf(key);
        if (index < 0) {
            value = default;
            return false;
        }

        value = _entries![index].Value;
        return true;
    }

    public bool ContainsKey(DreamValue key) {
        return _dict != null ? _dict.ContainsKey(key) : IndexOf(key) >= 0;
    }

    public bool Remove(DreamValue key, out DreamValue value) {
        if (_dict != null)
            return _dict.Remove(key, out value);

        var index = IndexOf(key);
        if (index < 0) {
            value = default;
            return false;
        }

        var entries = _entries!;
        value = entries[index].Value;
        // A shift, not a swap with the last: the keys keep the order they were added in
        _count--;
        if (index < _count)
            Array.Copy(entries, index + 1, entries, index, _count - index);
        entries[_count] = default;
        return true;
    }

    public bool Remove(DreamValue key) {
        return Remove(key, out _);
    }

    /// <summary>As dict[key] = value</summary>
    public void Set(DreamValue key, DreamValue value) {
        if (!TryReplace(key, value, out _))
            Add(key, value);
    }

    /// <summary>Sets the value of a key that is here</summary>
    public bool TryReplace(DreamValue key, DreamValue value, out DreamValue old) {
        if (_dict != null) {
            ref var stored = ref CollectionsMarshal.GetValueRefOrNullRef(_dict, key);
            if (Unsafe.IsNullRef(ref stored)) {
                old = default;
                return false;
            }

            old = stored;
            stored = value;
            return true;
        }

        var index = IndexOf(key);
        if (index < 0) {
            old = default;
            return false;
        }

        old = _entries![index].Value;
        _entries[index].Value = value;
        return true;
    }

    /// <summary>For a key that is not here</summary>
    public void Add(DreamValue key, DreamValue value) {
        if (_dict != null) {
            _dict[key] = value;
            return;
        }

        if (_count == MaxSmall) {
            ToDictionary();
            _dict![key] = value;
            return;
        }

        var entries = _entries!;
        if (_count == entries.Length) {
            Array.Resize(ref entries, Math.Min(entries.Length * 2, MaxSmall));
            _entries = entries;
        }

        entries[_count++] = new Entry { Key = key, Value = value, Hash = key.GetHashCode() };
    }

    private void ToDictionary() {
        var dict = new Dictionary<DreamValue, DreamValue>(MaxSmall * 2);
        var entries = _entries!;
        int stale = 0;
        for (int i = 0; i < _count; i++) {
            var entry = entries[i];
            if (entry.Hash == entry.Key.GetHashCode())
                dict.Add(entry.Key, entry.Value);
            else
                entries[stale++] = entry;
        }

        _dict = dict;
        if (stale == 0) {
            _entries = null;
        } else {
            Array.Resize(ref entries, stale);
            _entries = entries;
        }

        _count = stale;
    }

    public DreamValue this[DreamValue key] {
        get => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException();
        set => Set(key, value);
    }

    public Enumerator GetEnumerator() => new(this);

    IEnumerator<KeyValuePair<DreamValue, DreamValue>> IEnumerable<KeyValuePair<DreamValue, DreamValue>>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public IEnumerable<DreamValue> Keys => this.Select(pair => pair.Key);

    public IEnumerable<DreamValue> Values => this.Select(pair => pair.Value);

    /// <summary>Each value, for IncRef and DecRef without an enumerator</summary>
    public void ForEachValue(Action<DreamValue> action) {
        if (_dict != null)
            foreach (var value in _dict.Values)
                action(value);

        for (int i = 0; i < _count; i++)
            action(_entries![i].Value);
    }

    /// <summary>Not safe against changes while it runs (as a Dictionary's): copy first to change the table</summary>
    public struct Enumerator : IEnumerator<KeyValuePair<DreamValue, DreamValue>> {
        private readonly AssocTable _table;
        private Dictionary<DreamValue, DreamValue>.Enumerator _dictEnum;
        private readonly bool _useDict;
        private int _index;

        public Enumerator(AssocTable table) {
            _table = table;
            _useDict = table._dict != null;
            _dictEnum = _useDict ? table._dict!.GetEnumerator() : default;
            _index = -1;
            Current = default;
        }

        public KeyValuePair<DreamValue, DreamValue> Current { get; private set; }

        object IEnumerator.Current => Current;

        public bool MoveNext() {
            // The Dictionary first, then the keys in the array (those of deleted objects, with a Dictionary)
            if (_useDict && _index < 0 && _dictEnum.MoveNext()) {
                Current = _dictEnum.Current;
                return true;
            }

            if (++_index >= _table._count)
                return false;

            var entry = _table._entries![_index];
            Current = new(entry.Key, entry.Value);
            return true;
        }

        public void Reset() => throw new NotSupportedException();

        public void Dispose() { }
    }
}
