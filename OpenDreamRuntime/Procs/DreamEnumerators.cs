using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;

namespace OpenDreamRuntime.Procs;

public interface IDreamValueEnumerator : IDisposable {
    /// <summary>
    /// Perform the next enumeration, used to advance the state of many types of loops.
    /// </summary>
    /// <param name="state">The proc state that is executing this</param>
    /// <param name="reference">The var to assign the output to</param>
    /// <param name="assocReference">The var to assign an associated value to, for use by key-value pair loops</param>
    /// <returns>Whether the enumeration succeeded or not</returns>
    public bool Enumerate(DMProcState state, DreamReference reference, DreamReference assocReference);

    public int CountReferences(DreamObject dreamObject);
}

/// <summary>
/// Enumerates a range of numbers with a given step
/// <code>for (var/i in 1 to 10 step 2)</code>
/// </summary>
internal sealed class DreamValueRangeEnumerator(float rangeStart, float rangeEnd, float step) : IDreamValueEnumerator {
    private float _current = rangeStart - step;

    public bool Enumerate(DMProcState state, DreamReference reference, DreamReference assocReference) {
        _current += step;

        bool successful = (step > 0) ? _current <= rangeEnd : _current >= rangeEnd;
        if (successful) { // Only assign if it was successful
            state.AssignReference(reference, new DreamValue(_current));
            state.AssignReference(assocReference, DreamValue.Null);
        }

        return successful;
    }

    public void Dispose() { }

    public int CountReferences(DreamObject dreamObject) {
        return 0;
    }
}

/// <summary>
/// Enumerates over an IEnumerable of DreamObjects, possibly filtering for a certain type
/// </summary>
internal sealed class DreamObjectEnumerator(IEnumerable<DreamObject> dreamObjects, TreeEntry? filterType = null) : IDreamValueEnumerator {
    private readonly IEnumerator<DreamObject> _dreamObjectEnumerator = dreamObjects.GetEnumerator();

    public bool Enumerate(DMProcState state, DreamReference reference, DreamReference assocReference) {
        bool success = _dreamObjectEnumerator.MoveNext();

        while(success && _dreamObjectEnumerator.Current.Deleted) //skip over deleted
            success = _dreamObjectEnumerator.MoveNext();

        if (filterType != null) {
            while (success && (_dreamObjectEnumerator.Current.Deleted || !_dreamObjectEnumerator.Current.IsSubtypeOf(filterType))) {
                success = _dreamObjectEnumerator.MoveNext();
            }
        }

        // Assign regardless of success
        state.AssignReference(reference, success ? new DreamValue(_dreamObjectEnumerator.Current) : DreamValue.Null);
        state.AssignReference(assocReference, DreamValue.Null);
        return success;
    }

    public void Dispose() {
        _dreamObjectEnumerator.Dispose();
    }

    public int CountReferences(DreamObject dreamObject) {
        return 0;
    }
}

/// <summary>
/// The copy of a list that a for loop goes over. The arrays come from ArrayPool and the dictionaries from a pool,
/// and go back on Dispose: a for loop over a list was a new array, and a new dictionary for an assoc list.
/// </summary>
internal abstract class DreamValueArrayEnumeratorBase(DreamValue[] values, int count, bool rentedValues, Dictionary<DreamValue, DreamValue>? assocValues, bool pooledAssoc) {
    private static readonly Stack<Dictionary<DreamValue, DreamValue>> AssocPool = new();

    protected DreamValue[] Values = values;
    protected int Count = count;
    protected Dictionary<DreamValue, DreamValue>? AssocValues = assocValues;
    protected int Current = -1;

    public static Dictionary<DreamValue, DreamValue> RentAssoc() {
        return AssocPool.TryPop(out var dict) ? dict : new();
    }

    public void Dispose() {
        for (var i = Current + 1; i < Count; i++) {
            Values[i].Dispose();
        }

        if (AssocValues != null)
            foreach (var assocValue in AssocValues.Values)
                assocValue.Dispose();

        if (rentedValues) {
            Array.Clear(Values, 0, Count);
            System.Buffers.ArrayPool<DreamValue>.Shared.Return(Values);
            rentedValues = false;
        }

        Values = [];
        Count = 0;
        Current = -1;
        if (pooledAssoc && AssocValues != null) {
            AssocValues.Clear();
            if (AssocPool.Count < 64)
                AssocPool.Push(AssocValues);
        }

        AssocValues = null;
    }

    public int CountReferences(DreamObject dreamObject) {
        var count = 0;

        for (var i = Current + 1; i < Count; i++) {
            if (Values[i].TryGetValueAsDreamObject(out var valueObject) && ReferenceEquals(valueObject, dreamObject))
                count++;
        }

        if (AssocValues != null) {
            foreach (var assocValue in AssocValues.Values) {
                if (assocValue.TryGetValueAsDreamObject(out var valueObject) && ReferenceEquals(valueObject, dreamObject))
                    count++;
            }
        }

        return count;
    }
}

/// <summary>
/// Enumerates over an array of DreamValues
/// <code>for (var/i in list(1, 2, 3))</code>
/// </summary>
internal sealed class DreamValueArrayEnumerator(DreamValue[] values, int count, bool rentedValues, Dictionary<DreamValue, DreamValue>? assocValues, bool pooledAssoc)
    : DreamValueArrayEnumeratorBase(values, count, rentedValues, assocValues, pooledAssoc), IDreamValueEnumerator {
    public DreamValueArrayEnumerator(DreamValue[] values, Dictionary<DreamValue, DreamValue>? assocValues)
        : this(values, values.Length, false, assocValues, false) { }

    public bool Enumerate(DMProcState state, DreamReference reference, DreamReference assocReference) {
        Current++;

        bool success = Current < Count;
        var value = success ? Values[Current] : DreamValue.Null;

        // Assign regardless of success
        state.AssignReference(reference, value);
        if (assocReference != DreamReference.NoRef)
            state.AssignReference(assocReference, AssocValues?.GetValueOrDefault(value, DreamValue.Null) ?? DreamValue.Null);
        if (success)
            value.Dispose();

        return success;
    }
}

/// <summary>
/// Enumerates over an array of DreamValues, filtering for a certain type
/// <code>for (var/obj/item/I in contents)</code>
/// </summary>
internal sealed class FilteredDreamValueArrayEnumerator(DreamValue[] values, int count, bool rentedValues, Dictionary<DreamValue, DreamValue>? assocValues, bool pooledAssoc, TreeEntry filterType)
    : DreamValueArrayEnumeratorBase(values, count, rentedValues, assocValues, pooledAssoc), IDreamValueEnumerator {
    public bool Enumerate(DMProcState state, DreamReference reference, DreamReference assocReference) {
        do {
            Current++;
            if (Current >= Count) {
                state.AssignReference(reference, DreamValue.Null);
                state.AssignReference(assocReference, DreamValue.Null);
                return false;
            }

            DreamValue value = Values[Current];
            if (value.TryGetValueAsDreamObject(out var dreamObject) && (dreamObject?.IsSubtypeOf(filterType) ?? false)) {
                state.AssignReference(reference, value);
                if (assocReference != DreamReference.NoRef)
                    state.AssignReference(assocReference, AssocValues?.GetValueOrDefault(value, DreamValue.Null) ?? DreamValue.Null);
                value.Dispose();
                return true;
            } else {
                value.Dispose();
            }
        } while (true);
    }
}

/// <summary>
/// Enumerates over all atoms in the world, possibly filtering for a certain type
/// <code>for (var/obj/item/I in world)</code>
/// </summary>
internal sealed class WorldContentsEnumerator(AtomManager atomManager, TreeEntry? filterType) : IDreamValueEnumerator {
    private readonly IEnumerator<DreamObjectAtom> _enumerator = atomManager.EnumerateAtoms(filterType).GetEnumerator();

    public bool Enumerate(DMProcState state, DreamReference reference, DreamReference assocReference) {
        bool success = _enumerator.MoveNext();

        // Assign regardless of success
        state.AssignReference(reference, new DreamValue(_enumerator.Current));
        state.AssignReference(assocReference, DreamValue.Null);
        return success;
    }

    public void Dispose() {
        _enumerator.Dispose();
    }

    public int CountReferences(DreamObject dreamObject) {
        return 0;
    }
}
