using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using OpenDreamRuntime.Procs;
using System.Globalization;
using System.Runtime.CompilerServices;
using DMCompiler.Bytecode;
using JetBrains.Annotations;
using OpenDreamRuntime.Map;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Rendering;
using OpenDreamRuntime.Resources;
using OpenDreamShared.Dream;
using Robust.Server.GameObjects;
using Robust.Server.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Utility;

namespace OpenDreamRuntime.Objects;

[Virtual]
public class DreamObject {
    private static readonly string? RefTraceType = Environment.GetEnvironmentVariable("OPENDREAM_REF_TRACE_TYPE");
    private static readonly string? RefTraceRefId = Environment.GetEnvironmentVariable("OPENDREAM_REF_TRACE_REFID");
    private static readonly bool RefTraceStacks = Environment.GetEnvironmentVariable("OPENDREAM_REF_TRACE_STACKS") != "0";
    private static readonly bool RefTraceQdelOnly = Environment.GetEnvironmentVariable("OPENDREAM_REF_TRACE_QDEL_ONLY") == "1";
    private static readonly int? RefTraceMaxRefCount = int.TryParse(Environment.GetEnvironmentVariable("OPENDREAM_REF_TRACE_MAX"), out var maxRefCount)
        ? maxRefCount
        : null;

    public DreamObjectDefinition ObjectDefinition;

    [Access(typeof(DreamObject))]
    public bool Deleting, Deleted;

    public readonly uint RefId;

    [Access(typeof(DreamObject))]
    public int RefCount = 1; // Starts at 1 because the code creating us is considered to hold a ref to us now

    [Flags]
    private enum State : byte {
        RunningDel = 1,
        SharesStorage = 2,
        RefTaken = 4,
        SharesSlots = 8,
        DelRan = 16 // Del() already ran for losing the last ref
    }

    // A byte for all, as the bools above leave room for one
    private State _state;

    /// <summary>Other lists have the same array of items, or other objects the same arrays of vars: not to change in place</summary>
    private protected bool SharesStorage {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_state & State.SharesStorage) != 0;
        set => _state = value ? _state | State.SharesStorage : _state & ~State.SharesStorage;
    }

    /// <summary>The game got a ref() of it, and can look it up with that later</summary>
    internal bool RefTaken {
        get => (_state & State.RefTaken) != 0;
        set => _state = value ? _state | State.RefTaken : _state & ~State.RefTaken;
    }

    public virtual bool ShouldCallNew => true;

    /// <summary>
    ///     Whether this object gets deleted once nothing references it anymore.
    ///     Objects that opt out are still reference counted, they just never die of their own accord;
    ///     an explicit del() still deletes them.
    /// </summary>
    public virtual bool ShouldGarbageCollect => true;

    // Shortcuts to IoC dependencies & entity systems
    protected DreamManager DreamManager => ObjectDefinition.DreamManager;
    protected DreamRefManager DreamRefManager => ObjectDefinition.DreamRefManager;
    protected DreamObjectTree ObjectTree => ObjectDefinition.ObjectTree;
    protected AtomManager AtomManager => ObjectDefinition.AtomManager;
    protected IDreamMapManager DreamMapManager => ObjectDefinition.DreamMapManager;
    protected SharedMapSystem MapManager => ObjectDefinition.MapManager;
    protected DreamResourceManager DreamResourceManager => ObjectDefinition.DreamResourceManager;
    protected WalkManager WalkManager => ObjectDefinition.WalkManager;
    protected IEntityManager EntityManager => ObjectDefinition.EntityManager;
    protected ISerializationManager SerializationManager => ObjectDefinition.SerializationManager;
    protected ServerAppearanceSystem? AppearanceSystem => ObjectDefinition.AppearanceSystem;
    protected TransformSystem? TransformSystem => ObjectDefinition.TransformSystem;
    protected PvsOverrideSystem? PvsOverrideSystem => ObjectDefinition.PvsOverrideSystem;
    protected MetaDataSystem? MetaDataSystem => ObjectDefinition.MetaDataSystem;
    protected ServerVerbSystem? VerbSystem => ObjectDefinition.VerbSystem;
    protected ServerDreamParticlesSystem? ParticlesSystem => ObjectDefinition.ParticlesSystem;

    /// <summary>
    /// The variables this instance has actually set, as slot indices into its type's
    /// shared name table alongside the values. Defaults live on the definition and reads
    /// fall through to them.
    ///
    /// This used to be a Dictionary&lt;string, DreamValue&gt; per instance, which cost about
    /// 874 bytes to hold roughly fifteen values worth 240 - 1.6 GB across 1.9 million
    /// objects on a full station, a fifth of the heap. The slots are kept sorted so a
    /// lookup is a binary search: an instance holds only a handful of the variables its
    /// type declares, so most reads miss and fall through, and a miss has to be cheap.
    ///
    /// A list has no variables of its own: _varSlots stays null and the other two are its items.
    /// </summary>
    private int[]? _varSlots;
    private protected DreamValue[]? StoredValues;
    private protected int StoredCount;

    /// <summary>
    /// Fields that few objects use. They are kept here, not on the object, to make each object smaller.
    /// Made on first use.
    /// </summary>
    private sealed class RareFields {
        public string? Tag;

        //handle to the list of vars on this object so that it's only created once and refs to object.vars are consistent
        public DreamListVars? VarsList;

        /// <summary>Lists that drop this object when it is deleted (client.screen, client.images)</summary>
        public List<IDropsDeleted>? Holders;

#if TOOLS
        public ProfilerMemory? TracyMemory;
        public ProfilerMemory? TracyContentsMemory;
#endif
    }

    private RareFields? _rare;

    /// <summary>
    /// A list that drops an object when it is deleted, as BYOND's client.screen and client.images do.
    /// It is told before the object's entity goes.
    /// </summary>
    public interface IDropsDeleted {
        void DropDeleted(DreamObject deleted);
    }

    /// <summary>Add a holder once only</summary>
    public void AddHolder(IDropsDeleted holder) {
        ((_rare ??= new()).Holders ??= new(1)).Add(holder);
    }

    public void RemoveHolder(IDropsDeleted holder) {
        _rare?.Holders?.Remove(holder);
    }

    /// <summary>Lists that hold this object (client.screen, client.images), or null</summary>
    public List<IDropsDeleted>? Holders => _rare?.Holders;

    public bool HasHolder(IDropsDeleted holder) {
        return _rare?.Holders is { } holders && holders.Contains(holder);
    }

    private void DropFromHolders() {
        if (_rare?.Holders is not { } holders)
            return;

        _rare.Holders = null;
        foreach (var holder in holders)
            holder.DropDeleted(this);
    }

#if TOOLS
    protected ProfilerMemory? TracyMemoryId {
        get => _rare?.TracyMemory;
        set {
            if (value != null || _rare != null)
                (_rare ??= new()).TracyMemory = value;
        }
    }

    /// <summary>Tracy memory zone for the contents of a list</summary>
    protected ProfilerMemory? TracyContentsMemoryId {
        get => _rare?.TracyContentsMemory;
        set {
            if (value != null || _rare != null)
                (_rare ??= new()).TracyContentsMemory = value;
        }
    }
#endif

    private string? Tag {
        get => _rare?.Tag;
        set {
            var oldTag = _rare?.Tag;

            // Even if we're setting it to the same string we still need to remove it
            if (!string.IsNullOrEmpty(oldTag)) {
                var list = DreamRefManager.Tags[oldTag];

                if (list.Count > 1) {
                    list.Remove(this);
                } else {
                    DreamRefManager.Tags.Remove(oldTag);
                }
            }

            if (value != null || _rare != null)
                (_rare ??= new()).Tag = value;

            // Now we add it (if it's a string)
            if (!string.IsNullOrEmpty(value)) {
                if (DreamRefManager.Tags.TryGetValue(value, out var list)) {
                    list.Add(this);
                } else {
                    var newList = new List<DreamObject> {
                        this
                    };

                    DreamRefManager.Tags.Add(value, newList);
                }
            }
        }
    }

    public DreamObject(DreamObjectDefinition objectDefinition) {
        ObjectDefinition = objectDefinition;
        RefId = DreamRefManager.GetRef(this);
        objectDefinition.TreeEntry.LiveCount++;
        TraceRefChange("new", 0, RefCount, stackSkip: 1);

#if TOOLS
         //if it's not null, subclasses have done their own allocation
        TracyMemoryId ??= Profiler.BeginMemoryZone((ulong)(Unsafe.SizeOf<DreamObject>() + ObjectDefinition.Variables.Count * Unsafe.SizeOf<DreamValue>() ), "/datum");
#endif
    }

    public virtual void Initialize(DreamProcArguments args) {
        // For subtypes to implement
    }

    protected virtual void HandleDeletion() {
        // Remove the locate()-able reference to this object
        // Freeing up the slot for later reuse, as well as the .NET hard ref
        DreamRefManager.DeleteRef(RefId);
        ObjectDefinition.TreeEntry.LiveCount--;

        ObjectDefinition.NoteWrittenVars(StoredCount);
        for (var i = 0; i < StoredCount; i++)
            StoredValues![i].DecRef();

        //we release all relevant information, making this a very tiny object
        Tag = null;
        Deleted = true;
        _varSlots = null;
        StoredValues = null;
        StoredCount = 0;
        _state &= ~(State.SharesStorage | State.SharesSlots);
        if (_rare?.VarsList is { } varsList) {
            varsList.DecRef();
            varsList.Delete();
            _rare!.VarsList = null;
        }

        ObjectDefinition = null!;

#if TOOLS
        TracyMemoryId?.ReleaseMemory();
#endif
    }

    public void IncRef() {
        if (Deleted || Deleting)
            return;

        int oldRefCount = RefCount;
        RefCount++;
        if (RefTraceType != null)
            TraceRefChange("inc", oldRefCount, RefCount);
    }

    public void DecRef() {
        if (Deleted)
            return;

        int oldRefCount = RefCount;
        RefCount--;
        if (RefTraceType != null)
            TraceRefChange("dec", oldRefCount, RefCount);
        if (RefCount != 0)
            return;

        if (Deleting) {
            if ((_state & State.RunningDel) != 0)
                return;

            HandleDeletion();
            return;
        }

        if (IsManagedByQdel()) {
            // A turf stays on the map: no refs is not an end for it, also after qdel
            if (!ShouldDelete())
                return;

            Deleting = true;
            HandleDeletion();
        } else if (ShouldGarbageCollect && (_state & State.DelRan) == 0) {
            // Areas opt out of collection entirely (upstream #2679).
            if (!TryGetDelOverride(out var delProc)) {
                DefaultDel();
                return;
            }

            _state |= State.DelRan;
            RunDel(delProc);
        }
    }

    private bool IsManagedByQdel() {
        var slot = ObjectDefinition.GetGcDestroyedSlot(out var defaultTruthy);
        if (slot < 0)
            return false;

        if (_varSlots != null) {
            var index = IndexOfSlot(slot);
            if (index >= 0)
                return StoredValues![index].Type == 0 || StoredValues[index].IsTruthy(); // Type 0: a list, see StoredAt()
        }

        return defaultTruthy;
    }

    private void TraceRefChange(string op, int oldRefCount, int newRefCount, int stackSkip = 2) {
        if (RefTraceType is not { Length: > 0 })
            return;

        string type = ObjectDefinition?.Type ?? "<deleted>";
        if (!type.Contains(RefTraceType, StringComparison.Ordinal))
            return;

        if (RefTraceRefId is { Length: > 0 } refId && !RefId.ToString("x").Equals(refId, StringComparison.OrdinalIgnoreCase))
            return;

        if (RefTraceQdelOnly && !Deleting && !TraceObjectIsQdelManaged())
            return;

        if (RefTraceMaxRefCount is { } max && oldRefCount > max && newRefCount > max)
            return;

        Console.Error.WriteLine($"[OD REF TRACE] {op} {type} [{RefId:x}] {oldRefCount}->{newRefCount} deleting={Deleting} deleted={Deleted}");
        if (RefTraceStacks) {
            Console.Error.WriteLine(new StackTrace(stackSkip, fNeedFileInfo: true));
        }
    }

    private bool TraceObjectIsQdelManaged() {
        if (Deleted || ObjectDefinition is null || !ObjectDefinition.HasVariable("gc_destroyed"))
            return false;

        using var gcDestroyed = GetVariable("gc_destroyed");
        return gcDestroyed.IsTruthy();
    }

    /// <summary>
    ///     Del() the object, cleaning up its variables and refs to allow the .NET GC to collect it.
    ///     The object survives if its Del() doesn't call the parent.
    /// </summary>
    public virtual void Delete() {
        if (Deleting || Deleted)
            return;

        if (!TryGetDelOverride(out var delProc)) {
            DefaultDel();
            return;
        }

        if (RefCount > 1 || !ShouldGarbageCollect) {
            RunDel(delProc);
            return;
        }

        // Only del() itself still has a ref. BYOND drops it here, like when the last ref is lost.
        if ((_state & State.DelRan) != 0)
            return;

        _state |= State.DelRan;
        RefCount--;
        try {
            RunDel(delProc);
        } finally {
            RefCount++;
        }
    }

    /// <summary>Deletes the object even if its Del() doesn't call the parent</summary>
    public void HardDelete() {
        if (Deleting || Deleted)
            return;

        RefCount++; // Del() might drop every other ref
        RunDelOverride();
        RefCount--;
        FinishDelete();
    }

    /// <summary>Run the game's Del() if there is one</summary>
    public void RunDelOverride() {
        if (TryGetDelOverride(out var delProc))
            RunDel(delProc);
    }

    private bool TryGetDelOverride([NotNullWhen(true)] out DreamProc? delProc) {
        return TryGetProc("Del", out delProc) && delProc is not DMProc { IsDefaultDel: true };
    }

    private const int MaxDelDepth = 200;
    [ThreadStatic] private static int _delDepth;

    private void RunDel(DreamProc delProc) {
        // Each Del() runs on its own DreamThread, which can't see the depth of the others
        if (_delDepth >= MaxDelDepth)
            throw new DMError("stack depth limit reached");

        _delDepth++;
        try {
            DreamThread.Run(delProc, this, null).Dispose();
        } finally {
            _delDepth--;
        }
    }

    /// <summary>The default Del(), for types that don't override it or call the parent</summary>
    public virtual void DefaultDel() {
        FinishDelete();
    }

    private void FinishDelete() {
        if (Deleting || Deleted)
            return;

        Deleting = true;

        // Things that leave it let go of it. It must not go before the last one has.
        _state |= State.RunningDel;
        try {
            DeleteContents();
        } finally {
            _state &= ~State.RunningDel;
        }

        if (Deleted)
            return;

        DropFromHolders();
        HandleDeletion();
    }

    /// <summary>What it holds is deleted after its Del() and before it goes itself</summary>
    protected virtual void DeleteContents() {
    }

    protected virtual bool ShouldDelete() {
        return true;
    }

    public bool IsSubtypeOf(TreeEntry ancestor) {
        if(Deleted) //null deref protection, deleted objects don't have ObjectDefinition anymore
            return false;
        return ObjectDefinition.IsSubtypeOf(ancestor);
    }

    #region Variables

    public virtual bool IsSaved(string name) {
        return ObjectDefinition.Variables.ContainsKey(name)
               && !ObjectDefinition.GlobalVariables.ContainsKey(name)
               && !(ObjectDefinition.ConstVariables is not null && ObjectDefinition.ConstVariables.Contains(name))
               && !(ObjectDefinition.TmpVariables is not null && ObjectDefinition.TmpVariables.Contains(name));
    }

    /// <summary>Bytes of the var arrays, and of the plain lists that only a var of this object holds (MemoryCensus)</summary>
    public (long Vars, long Lists) MeasureVars() {
        if (_varSlots == null || StoredValues == null)
            return (0, 0);

        long lists = 0;
        for (var i = 0; i < StoredCount; i++) {
            if (StoredValues[i].Type == DreamValue.DreamValueType.DreamObject &&
                StoredValues[i].GetRawDreamObject() is DreamList { RefCount: 1 } list)
                lists += list.MeasureStorage().Bytes;
        }

        // Two arrays, 24 bytes of header each
        if (SharesStorage)
            return (0, lists);

        var slots = (_state & State.SharesSlots) != 0 ? 0 : 24 + _varSlots.Length * sizeof(int);
        return (24 + slots + StoredValues.Length * (long)Unsafe.SizeOf<DreamValue>(), lists);
    }

    /// <summary>For the census: each var this object set and if it is the type's default; then a hash of all, how many, slots</summary>
    internal (ulong Hash, int Count, int Slots) ReadStoredVars(Action<int, DreamValue, bool> read) {
        var hash = (ulong)ObjectDefinition.TreeEntry.Id;
        for (var i = 0; i < StoredCount; i++) {
            var value = StoredValues![i];
            hash = Memory.MemoryCensus.Mix(Memory.MemoryCensus.Mix(hash, (uint)_varSlots![i]), (uint)value.SameHash() + 1UL);
            read(_varSlots[i], value, ObjectDefinition.TryGetSlotDefault(_varSlots[i], out var initial) && value.IsSameAs(initial));
        }

        return (hash, StoredCount, _varSlots?.Length ?? 0);
    }

    /// <summary>
    /// Index of a slot in <see cref="_varSlots"/>, or the bitwise complement of where it
    /// would be inserted, matching Array.BinarySearch's convention.
    /// </summary>
    private int IndexOfSlot(int slot) {
        var slots = _varSlots;
        var low = 0;
        var high = StoredCount - 1;

        while (low <= high) {
            var mid = (low + high) >> 1;
            var here = slots![mid];

            if (here == slot)
                return mid;

            if (here < slot)
                low = mid + 1;
            else
                high = mid - 1;
        }

        return ~low;
    }

    /// <summary>The value this instance set, else the type's initial value. One slot lookup for both.</summary>
    private bool TryGetInstanceOrDefault(string name, out DreamValue value) {
        if (!ObjectDefinition.TryGetVarSlot(name, out var slot)) {
            value = default;
            return false;
        }

        if (_varSlots != null) {
            var index = IndexOfSlot(slot);
            if (index >= 0) {
                value = StoredAt(index);
                return true;
            }
        }

        return ObjectDefinition.TryGetSlotDefault(slot, out value);
    }

    /// <summary>
    /// Drops every variable this instance has set, so it falls back to its type's defaults
    /// again. Used when a turf changes type in place.
    /// </summary>
    protected void ClearInstanceVariables() {
        for (var i = 0; i < StoredCount; i++)
            StoredValues![i].DecRef();

        // The arrays are kept: a turf that changed type is given variables again at once.
        StoredCount = 0;
        if (SharesStorage || (_state & State.SharesSlots) != 0) {
            _varSlots = null;
            StoredValues = null;
            _state &= ~(State.SharesStorage | State.SharesSlots);
        }
    }

    /// <summary>Gives another object of the same definition each var this one set (a turf that moves to a ship)</summary>
    public void CopyInstanceVariablesTo(DreamObject other) {
        DebugTools.Assert(other.ObjectDefinition == ObjectDefinition);
        for (var i = 0; i < StoredCount; i++)
            other.SetSlotValue(_varSlots![i], StoredAt(i));
    }

    public bool HasVariable(string name) {
        DebugTools.Assert(!Deleted, "Cannot call HasVariable() on a deleted object");

        return ObjectDefinition.HasVariable(name);
    }

    [MustDisposeResource]
    public DreamValue GetVariable(string name) {
        DebugTools.Assert(!Deleted, "Cannot call GetVariable() on a deleted object");

        if (TryGetVariable(name, out var variableValue)) {
            return variableValue;
        } else {
            throw new KeyNotFoundException($"Variable {name} doesn't exist");
        }
    }

    public IEnumerable<string> GetVariableNames() {
        DebugTools.Assert(!Deleted, "Cannot call GetVariableNames() on a deleted object");

        return ObjectDefinition.Variables.Keys;
    }

    internal IEnumerable<(string Name, DreamValue Value)> EnumerateStoredVariablesForDebug() {
        for (var i = 0; _varSlots != null && i < StoredCount; i++)
            yield return (ObjectDefinition.GetVarSlotName(_varSlots![i]), StoredValues![i]);
    }

    protected virtual bool TryGetVar(string varName, [MustDisposeResource] out DreamValue value) {
        switch (varName) {
            case "type":
                value = new(ObjectDefinition.TreeEntry);
                return true;
            case "parent_type":
                if (ObjectDefinition.Parent != null)
                    value = new(ObjectDefinition.Parent.TreeEntry);
                else
                    value = DreamValue.Null;

                return true;
            case "vars":
                var varsList = (_rare ??= new()).VarsList ??= new DreamListVars(ObjectTree.List.ObjectDefinition, this);
                varsList.IncRef();
                value = new(varsList);
                return true;
            case "tag":
                value = (Tag != null) ? new(Tag) : DreamValue.Null;
                return true;
            default:
                var success =
                    (ObjectDefinition.GlobalVariables.Count != 0 && ObjectDefinition.GlobalVariables.TryGetValue(varName, out var globalIndex) && ObjectDefinition.DreamManager.Globals.TryGetValue(globalIndex, out value)) ||
                    TryGetInstanceOrDefault(varName, out value);

                value.IncRef();
                return success;
        }
    }

    protected virtual void SetVar(string varName, DreamValue value) {
        switch (varName) {
            case "type":
            case "parent_type":
            case "vars":
                throw new DMException($"Cannot set var \"{varName}\"");
            case "tag":
                value.TryGetValueAsString(out var newTag);

                Tag = newTag;
                break;
            default:
                if (ObjectDefinition.ConstVariables is not null && ObjectDefinition.ConstVariables.Contains(varName))
                    throw new DMException($"Cannot set const var \"{varName}\" on {ObjectDefinition.Type}");
                if (ObjectDefinition.GlobalVariables.Count != 0 && ObjectDefinition.GlobalVariables.TryGetValue(varName, out var globalIndex)) {
                    DreamManager.SetGlobal(globalIndex, value);
                    break;
                }

                // One name lookup gives both the check and the slot
                if (!ObjectDefinition.TryGetDeclaredVarSlot(varName, out var slot))
                    throw new DMException($"Cannot set var \"{varName}\" on {ObjectDefinition.Type}");

                SetSlotValue(slot, value);
                break;
        }
    }

    public bool TryGetVariable(string name, [MustDisposeResource] out DreamValue variableValue) {
        DebugTools.Assert(!Deleted, "Cannot call TryGetVariable() on a deleted object");

        return TryGetVar(name, out variableValue);
    }

    /// <summary>
    /// <see cref="TryGetVariable(string, out DreamValue)"/> for the interpreter. <paramref name="nameId"/> is the
    /// string id of <paramref name="name"/>; with it a plain var is read with no name lookup.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetVariable(int nameId, string name, [MustDisposeResource] out DreamValue variableValue) {
        if (ObjectDefinition is { } definition) {
            var access = definition.GetVarAccess(this, nameId, name);
            if ((access & DreamObjectDefinition.VarReadable) != 0) {
                variableValue = GetSlotValue(DreamObjectDefinition.VarAccessSlot(access));
                variableValue.IncRef();
                return true;
            }
        }

        return TryGetVar(name, out variableValue);
    }

    /// <summary><see cref="SetVariable(string, DreamValue)"/> for the interpreter, see <see cref="TryGetVariable(int, string, out DreamValue)"/></summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetVariable(int nameId, string name, DreamValue value) {
        if (ObjectDefinition is { } definition) {
            var access = definition.GetVarAccess(this, nameId, name);
            if ((access & DreamObjectDefinition.VarWritable) != 0) {
                SetSlotValue(DreamObjectDefinition.VarAccessSlot(access), value);
                return;
            }
        }

        SetVar(name, value);
    }

    /// <summary>The value of a declared slot: the instance's own, else the type's initial value</summary>
    private DreamValue GetSlotValue(int slot) {
        if (_varSlots != null) {
            var index = IndexOfSlot(slot);
            if (index >= 0)
                return StoredAt(index);
        }

        return ObjectDefinition.GetSlotDefault(slot);
    }

    /// <summary>
    /// Handles setting a variable, and special behavior by calling OnVariableSet()
    /// </summary>
    public void SetVariable(string name, DreamValue value) {
        DebugTools.Assert(!Deleted, "Cannot call SetVariable() on a deleted object");

        SetVar(name, value);
    }

    /// <summary>
    /// Directly sets a variable's value, bypassing any special behavior
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetVariableValue(string name, DreamValue value) {
        DebugTools.Assert(!Deleted, "Cannot call SetVariableValue() on a deleted object");

        SetSlotValue(ObjectDefinition.GetOrCreateVarSlot(name), value);
    }

    /// <summary>A hot reload changes the type's default: this object keeps the old one unless it set its own</summary>
    public void HotReloadKeepDefault(int slot, DreamValue oldDefault) {
        var index = IndexOfSlot(slot);
        if (index < 0) {
            oldDefault.IncRef();
            StoreSlot(slot, index, oldDefault);
        }
    }

    /// <summary>
    /// A var that is an empty list nobody has looked at yet holds a value of type 0. The list is made on the first read:
    /// on Goonstation 2.4 of 3 million lists are such vars.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private DreamValue StoredAt(int index) {
        var value = StoredValues![index];
        return value.Type != 0 ? value : MakeEmptyList(index);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private DreamValue MakeEmptyList(int index) {
        if (SharesStorage)
            OwnVars();

        // The var takes over the reference
        var value = new DreamValue(ObjectTree.CreateList());
        StoredValues![index] = value;
        return value;
    }

    /// <summary>As SetVariable() with a new list(), which is not made until something reads the var. False if it can't be.</summary>
    internal bool TrySetEmptyList(int nameId, string name) {
        if (ObjectDefinition is not { } definition)
            return false;

        var access = definition.GetVarAccess(this, nameId, name);
        if ((access & DreamObjectDefinition.VarWritable) == 0)
            return false;

        var slot = DreamObjectDefinition.VarAccessSlot(access);
        StoreSlot(slot, IndexOfSlot(slot), default);
        return true;
    }

    /// <summary>
    /// Takes empty lists that only a var of this object holds out of the vars again, and gives back room for more vars.
    /// </summary>
    /// <remarks>
    /// Objects with the same vars set to the same values then have one set of arrays: a map has hundreds of thousands of
    /// turfs that differ in nothing but their place. An object copies them before it changes a var.
    /// </remarks>
    /// <returns>How many lists</returns>
    internal int PackVars(Memory.MemoryPacker.Seen seen) {
        if (_varSlots == null)
            return 0;

        var dropped = 0;
        for (var i = 0; i < StoredCount; i++) {
            var value = StoredValues![i];
            if (value.Type != DreamValue.DreamValueType.DreamObject || value.GetRawDreamObject() is not DreamList { IsPlainEmpty: true })
                continue;

            // In place is fine: if other objects shared these vars, they'd have references to the list too
            StoredValues[i] = default;
            value.DecRef();
            dropped++;
        }

        DropDefaults();
        if (StoredCount == 0) {
            _varSlots = null;
            StoredValues = null;
            _state &= ~(State.SharesStorage | State.SharesSlots);
            return dropped;
        }

        ref var twin = ref seen.FindVars(_varSlots.AsSpan(0, StoredCount), StoredValues.AsSpan(0, StoredCount));
        if (twin == null || twin.Deleted || !HasSameVars(twin)) {
            // Room for one more var isn't worth the copy
            if (_varSlots.Length > StoredCount + 1)
                TrimVars();
            twin = this;
            ShareSlots(seen);
        } else if (!ReferenceEquals(twin.StoredValues, StoredValues)) {
            twin.TrimVars();
            twin.SharesStorage = true;
            _varSlots = twin._varSlots;
            StoredValues = twin.StoredValues;
            SharesStorage = true;
            _state &= ~State.SharesSlots;
            seen.SharedVars++;
        }

        return dropped;
    }

    /// <summary>Most objects of a type set the same vars, if not to the same values: one array of which vars will do</summary>
    private void ShareSlots(Memory.MemoryPacker.Seen seen) {
        ref var twin = ref seen.FindSlots(_varSlots.AsSpan(0, StoredCount));
        if (twin == null || twin.Deleted || twin == this || twin.StoredCount != StoredCount || twin._varSlots == null ||
            !twin._varSlots.AsSpan(0, StoredCount).SequenceEqual(_varSlots.AsSpan(0, StoredCount))) {
            twin = this;
            return;
        }

        if (ReferenceEquals(twin._varSlots, _varSlots))
            return;

        // An added var copies the slots, and then both arrays have to be as long as each other
        TrimVars();
        twin.TrimVars();
        _varSlots = twin._varSlots;
        _state |= State.SharesSlots;
        twin._state |= State.SharesSlots;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void OwnSlots() {
        _varSlots = (int[])_varSlots!.Clone();
        _state &= ~State.SharesSlots;
    }

    /// <summary>Vars that were changed and set back to the type's default</summary>
    private void DropDefaults() {
        var kept = 0;
        for (var i = 0; i < StoredCount; i++) {
            if (StoredValues![i].Type != 0 && ObjectDefinition.TryGetSlotDefault(_varSlots![i], out var initial) &&
                StoredValues[i].IsSameAs(initial)) {
                if ((_state & (State.SharesStorage | State.SharesSlots)) != 0)
                    OwnVars();
                StoredValues[i].DecRef();
                continue;
            }

            if (kept != i) {
                _varSlots![kept] = _varSlots[i];
                StoredValues[kept] = StoredValues[i];
            }

            kept++;
        }

        for (var i = kept; i < StoredCount; i++)
            StoredValues![i] = default;
        StoredCount = kept;
    }

    private void TrimVars() {
        if (_varSlots!.Length == StoredCount)
            return;

        Array.Resize(ref _varSlots, StoredCount);
        Array.Resize(ref StoredValues, StoredCount);
    }

    private bool HasSameVars(DreamObject other) {
        if (StoredCount != other.StoredCount || other._varSlots == null)
            return false;
        if (ReferenceEquals(StoredValues, other.StoredValues))
            return true;

        for (var i = 0; i < StoredCount; i++) {
            if (_varSlots![i] != other._varSlots[i] || !StoredValues![i].IsSameAs(other.StoredValues![i]))
                return false;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void OwnVars() {
        _varSlots = (int[])_varSlots!.Clone();
        StoredValues = (DreamValue[])StoredValues!.Clone();
        _state &= ~(State.SharesStorage | State.SharesSlots);
    }

    private protected bool HasRareFields => _rare != null;

    /// <summary>
    /// Drops the lists that show something of this object (vars, contents, overlays) and that nobody holds now: the next
    /// read makes a new one. Games that read them for each turf at start left millions behind.
    /// </summary>
    /// <returns>How many</returns>
    internal virtual int DropIdleLists() {
        if (_rare?.VarsList is not { IsIdleView: true } varsList)
            return 0;

        _rare.VarsList = null;
        varsList.DecRef();
        return 1;
    }

    private void SetSlotValue(int slot, DreamValue value) {
        DebugTools.Assert(this is not DreamList, "Lists have no vars");
        if (value.Type == 0)
            value = DreamValue.Null;

        var index = IndexOfSlot(slot);
        // Not set yet, and the type's default is what a read gives anyway
        if (index < 0 && ObjectDefinition.TryGetSlotDefault(slot, out var initial) && value.IsSameAs(initial))
            return;

        value.IncRef();
        StoreSlot(slot, index, value);
    }

    /// <summary>index is from IndexOfSlot(). Takes over the reference that value is.</summary>
    private void StoreSlot(int slot, int index, DreamValue value) {
        if (SharesStorage)
            OwnVars();

        if (index >= 0) {
            StoredValues![index].DecRef();
            StoredValues[index] = value;
            return;
        }

        var insertAt = ~index;
        if (_varSlots is null) {
            // The size that objects of this type usually reach (4 when not known): an object that writes 40 vars
            // while it is set up grew ten times by 4, each time with two new arrays and a copy of all of them.
            var start = Math.Clamp(ObjectDefinition.WrittenVarsHint, 4, 96);
            _varSlots = new int[start];
            StoredValues = new DreamValue[start];
        } else if (StoredCount == _varSlots.Length) {
            // By half, not double: this layout exists to keep slack small
            var grown = StoredCount + Math.Max(4, StoredCount / 2);
            Array.Resize(ref _varSlots, grown);
            Array.Resize(ref StoredValues, grown);
        }

        if ((_state & State.SharesSlots) != 0)
            OwnSlots();

        if (insertAt < StoredCount) {
            Array.Copy(_varSlots, insertAt, _varSlots, insertAt + 1, StoredCount - insertAt);
            Array.Copy(StoredValues!, insertAt, StoredValues!, insertAt + 1, StoredCount - insertAt);
        }

        _varSlots[insertAt] = slot;
        StoredValues![insertAt] = value;
        StoredCount++;
    }

    #endregion Variables

    #region Proc Helpers

    public DreamProc GetProc(string procName) {
        DebugTools.Assert(!Deleted, "Cannot call GetProc() on a deleted object");

        return ObjectDefinition.GetProc(procName);
    }

    public bool TryGetProc(string procName, [NotNullWhen(true)] out DreamProc? proc) {
        DebugTools.Assert(!Deleted, "Cannot call TryGetProc() on a deleted object");

        return ObjectDefinition.TryGetProc(procName, out proc);
    }

    public void InitSpawn([HandlesResourceDisposal] DreamProcArguments creationArguments) {
        if (ObjectDefinition.NoConstructors) {
            // Skip thread spinup.
            Initialize(creationArguments);
            creationArguments.Dispose();
            return;
        }

        var thread = new DreamThread("new " + ObjectDefinition.Type);
        var procState = InitProc(thread, null, creationArguments);

        thread.PushProcState(procState);
        thread.Resume().Dispose();
    }

    public ProcState InitProc(DreamThread thread, DreamObject? usr, [HandlesResourceDisposal] DreamProcArguments arguments) {
        DebugTools.Assert(!Deleted, "Cannot call InitProc() on a deleted object");

        if (!InitDreamObjectState.Pool.TryPop(out var state)) {
            state = new InitDreamObjectState(ObjectDefinition.DreamManager, ObjectDefinition.ObjectTree);
        }

        state.Initialize(thread, this, usr, arguments);
        return state;
    }

    [MustDisposeResource]
    public DreamValue SpawnProc(string procName, DreamObject? usr = null, params DreamValue[] arguments) {
        DebugTools.Assert(!Deleted, "Cannot call SpawnProc() on a deleted object");

        var proc = GetProc(procName);
        return DreamThread.Run(proc, this, usr, arguments);
    }

    #endregion Proc Helpers

    #region Name Helpers

    // This could probably be placed elsewhere. Not sure where tho
    /// <returns>true if \proper noun formatting should be used, false if \improper</returns>
    public static bool StringIsProper(string str) {
        if (str.Length == 0)
            return true;
        if (StringFormatEncoder.Decode(str[0], out var properMaybe)) {
            switch (properMaybe) {
                case StringFormatEncoder.FormatSuffix.Proper:
                    return true;
                case StringFormatEncoder.FormatSuffix.Improper:
                    return false;
            }
        }

        // BYOND 516: only a lowercase letter first is improper ("x", "éx"); "<b>x</b>", "1x", " x", "_x" are proper
        return !char.IsLower(str[0]);
    }

    public static bool StringStartsWithVowel(string str) {
        if (str.Length == 0)
            return false;
        char start = char.ToLower(str[0], CultureInfo.InvariantCulture);
        switch (start) {
            case 'a':
            case 'e':
            case 'i':
            case 'o':
            case 'u':
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Get the display name of this object, WITH ALL FORMATTING EVALUATED OR REMOVED!
    /// </summary>
    public virtual string GetDisplayName(StringFormatEncoder.FormatSuffix? suffix = null) {
        // /client is a little special and will return its key var
        // TODO: Maybe this should be an override to GetDisplayName()?
        if (this is DreamObjectClient client)
            return client.Connection.Key;

        var name = GetRawName();
        bool isProper = StringIsProper(name);
        name = StringFormatDecoder.RemoveFormatting(name); // TODO: Care about other formatting macros for obj names beyond \proper & \improper
        if(isProper) {
            return name;
        }

        switch(suffix) {
            case StringFormatEncoder.FormatSuffix.UpperDefiniteArticle:
                return isProper ? name : $"The {name}";
            case StringFormatEncoder.FormatSuffix.LowerDefiniteArticle:
                return isProper ? name : $"the {name}";
            default:
                return name;
        }
    }

    /// <summary>
    /// The object as text, as in "[O]" or jointext(). As in BYOND, an atom with an improper name gets "the" (or "The" at
    /// the start of a text).
    /// </summary>
    public virtual string GetTextName(bool atTextStart = false) {
        if (this is not DreamObjectAtom)
            return GetDisplayName();

        return GetDisplayName(atTextStart
            ? StringFormatEncoder.FormatSuffix.UpperDefiniteArticle
            : StringFormatEncoder.FormatSuffix.LowerDefiniteArticle);
    }

    /// <summary>
    /// Similar to <see cref="GetDisplayName"/> except it just returns the name as plaintext, with formatting removed. No article or anything.
    /// </summary>
    public string GetNameUnformatted() {
        return StringFormatDecoder.RemoveFormatting(GetRawName());
    }

    /// <summary>
    /// Returns the name of this object with no formatting evaluated
    /// </summary>
    public string GetRawName() {
        string name = ObjectDefinition.Type;

        if (this is DreamObjectAtom) {
            if (AtomManager.TryGetAppearance(this, out var appearance))
                name = appearance.Name ?? string.Empty;
        } else if (TryGetVariable("name", out DreamValue nameVar)) {
            if (nameVar.TryGetValueAsString(out var nameVarStr))
                name = nameVarStr;

            nameVar.Dispose();
        }

        return name;
    }

    #endregion Name Helpers

    #region Operators

    // +
    [MustDisposeResource]
    public virtual DreamValue OperatorAdd(DreamValue b, DMProcState state) {
        if (TryExecuteOperatorOverload(state, "operator+", new DreamProcArguments(b), out var result))
            return result;

        throw new InvalidOperationException($"Addition cannot be done between {this} and {b}");
    }

    // -
    [MustDisposeResource]
    public virtual DreamValue OperatorSubtract(DreamValue b, DMProcState state) {
        if (TryExecuteOperatorOverload(state, "operator-", new DreamProcArguments(b), out var result))
            return result;

        throw new InvalidOperationException($"Subtraction cannot be done between {this} and {b}");
    }

    // *
    [MustDisposeResource]
    public virtual DreamValue OperatorMultiply(DreamValue b, DMProcState state) {
        if (TryExecuteOperatorOverload(state, "operator*", new DreamProcArguments(b), out var result))
            return result;

        throw new InvalidOperationException($"Multiplication cannot be done between {this} and {b}");
    }

    // *=
    [MustDisposeResource]
    public virtual DreamValue OperatorMultiplyRef(DreamValue b, DMProcState state) {
        if (TryExecuteOperatorOverload(state, "operator*=", new(b), out var result))
            return result;
        if (TryExecuteOperatorOverload(state, "operator*", new(b), out result))
            return result;

        throw new InvalidOperationException($"Multiplication cannot be done between {this} and {b}");
    }

    // /
    [MustDisposeResource]
    public virtual DreamValue OperatorDivide(DreamValue b, DMProcState state) {
        if (TryExecuteOperatorOverload(state, "operator/", new DreamProcArguments(b), out var result))
            return result;

        throw new InvalidOperationException($"Division cannot be done between {this} and {b}");
    }

    // /=
    [MustDisposeResource]
    public virtual DreamValue OperatorDivideRef(DreamValue b, DMProcState state) {
        var args = new DreamProcArguments(b);
        if (TryExecuteOperatorOverload(state, "operator/=", args, out var result))
            return result;

        if (TryExecuteOperatorOverload(state, "operator/", args, out result))
            return result;

        throw new InvalidOperationException($"Division cannot be done between {this} and {b}");
    }

    // |
    [MustDisposeResource]
    public virtual DreamValue OperatorOr(DreamValue b, DMProcState state) {
        if (TryExecuteOperatorOverload(state, "operator|", new DreamProcArguments(b), out var result))
            return result;

        throw new InvalidOperationException($"Cannot or {this} and {b}");
    }

    // +=
    [MustDisposeResource]
    public virtual DreamValue OperatorAppend(DreamValue b) {
        throw new InvalidOperationException($"Cannot append {b} to {this}");
    }

    // -=
    [MustDisposeResource]
    public virtual DreamValue OperatorRemove(DreamValue b) {
        throw new InvalidOperationException($"Cannot remove {b} from {this}");
    }

    // |=
    [MustDisposeResource]
    public virtual DreamValue OperatorCombine(DreamValue b) {
        throw new InvalidOperationException($"Cannot combine {this} and {b}");
    }

    // &=
    [MustDisposeResource]
    public virtual DreamValue OperatorMask(DreamValue b) {
        throw new InvalidOperationException($"Cannot mask {this} and {b}");
    }

    // ~=
    [MustDisposeResource]
    public virtual DreamValue OperatorEquivalent(DreamValue b) {
        if (!b.TryGetValueAsDreamObject(out var bObject))
            return DreamValue.False;

        return Equals(bObject) ? DreamValue.True : DreamValue.False;
    }

    // << statement
    public virtual void OperatorOutput(DreamValue b) {
        // BYOND 516: output to a datum, obj or turf does nothing and gives no error (MISC-27)
    }

    // []
    [MustDisposeResource]
    public virtual DreamValue OperatorIndex(DreamValue index, DMProcState state) {
        if (TryExecuteOperatorOverload(state, "operator[]", new DreamProcArguments(index), out var result))
            return result;

        throw new InvalidOperationException($"Cannot index {this} with {index}");
    }

    // []=
    public virtual void OperatorIndexAssign(DreamValue index, DMProcState state, DreamValue value) {
        if (TryExecuteOperatorOverload(state, "operator[]=", new DreamProcArguments(index, value), out var result)) {
            result.Dispose();
            return;
        }

        throw new InvalidOperationException($"Cannot assign {value} to index {index} of {this}");
    }

    public bool TryOperatorStringify(DMProcState state, [MustDisposeResource] out DreamValue procResult) {
        return TryExecuteOperatorOverload(state, "operator\"\"", new DreamProcArguments(), out procResult);
    }

    #endregion Operators

    private bool TryExecuteOperatorOverload(
        DMProcState parentState,
        string operatorName,
        [HandlesResourceDisposal] DreamProcArguments arguments,
        [MustDisposeResource] out DreamValue procResult) {
        if (!TryGetProc(operatorName, out var proc)) {
            procResult = default;
            return false;
        }

        var thread = parentState.Thread;
        var operatorProcState = proc.CreateState(thread, this, parentState.Usr, arguments);
        operatorProcState.WaitFor = false;
        thread.PushProcState(operatorProcState);
        procResult = thread.ReentrantResume(parentState, out var resultStatus);

        switch (resultStatus) {
            case ProcStatus.Cancelled:
                // Throw DMError so parent .Resume() call also cancels cleanly.
                throw new DMError("Re-entrant proc cancelled");
            case ProcStatus.Returned:
                // Normal behavior, proc finished executing.
                return true;
            default:
                // This means Deferred, most likely. Which shouldn't be possible,
                // as the proc state is WaitFor = false.
                throw new Exception($"Unexpected proc result from re-entrant operator: {resultStatus}");
        }
    }

    public override string ToString() {
        if (Deleted) {
            return "<deleted>";
        }

        string name = GetNameUnformatted();
        if (!string.IsNullOrEmpty(name)) {
            return $"{ObjectDefinition.Type}{{name=\"{name}\"}}";
        }

        return ObjectDefinition.Type;
    }

    public override int GetHashCode() {
        return (int)RefId;
    }
}
