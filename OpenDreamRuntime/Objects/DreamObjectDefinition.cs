using System.Collections;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenDreamRuntime.Map;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Rendering;
using OpenDreamRuntime.Resources;
using Robust.Server.GameObjects;
using Robust.Server.GameStates;
using Robust.Server.Player;
using Robust.Shared.Map;
using Robust.Shared.Serialization.Manager;

namespace OpenDreamRuntime.Objects;

/// <remarks>
/// A type shares its parent's collections (var layout, var defaults, statics, const/tmp sets, verbs) and copies one
/// only when it first writes to it. When a child or a copy shares a collection, the source loses ownership too, so a
/// later write by either side never changes what the other side sees.
/// </remarks>
public sealed class DreamObjectDefinition {
    /// <summary>
    /// How many vars an object of this type has written when it is deleted (a running mean, rounded up; 0: not
    /// known yet). A new object's var arrays start at this size, so they do not grow write by write.
    /// </summary>
    public int WrittenVarsHint;

    /// <summary>An object of this type was deleted with this many written vars</summary>
    public void NoteWrittenVars(int count) {
        // Benign if two threads race: it is a hint
        WrittenVarsHint = WrittenVarsHint == 0 ? count : (3 * WrittenVarsHint + count + 3) / 4;
    }

    // IoC dependencies & entity systems for DreamObjects to use
    // TODO: Wow, remove this
    public readonly DreamManager DreamManager;
    public readonly DreamRefManager DreamRefManager;
    public readonly DreamObjectTree ObjectTree;
    public readonly AtomManager AtomManager;
    public readonly IDreamMapManager DreamMapManager;
    public readonly SharedMapSystem MapManager;
    public readonly DreamResourceManager DreamResourceManager;
    public readonly WalkManager WalkManager;
    public readonly IEntityManager EntityManager;
    public readonly ISerializationManager SerializationManager;
    public readonly ServerAppearanceSystem? AppearanceSystem;
    public readonly TransformSystem? TransformSystem;
    public readonly PvsOverrideSystem? PvsOverrideSystem;
    public readonly MetaDataSystem? MetaDataSystem;
    public readonly ServerVerbSystem? VerbSystem;
    public readonly ServerDreamParticlesSystem? ParticlesSystem;

    public readonly TreeEntry TreeEntry;
    public string Type => TreeEntry.Path;
    public DreamObjectDefinition? Parent => TreeEntry.ParentEntry?.ObjectDefinition;
    public int? InitializationProc;
    public bool NoConstructors {
        get {
            if (_noConstructors is not { } res)
                _noConstructors = CheckNoConstructors();

            return _noConstructors.Value;
        }
    }

    private bool? _noConstructors = null;

    // Never written. Stands in for a collection that a type does not have.
    private static readonly Dictionary<string, int> EmptyMap = new();

    [Flags]
    private enum Owned : ushort {
        None = 0,
        Layout = 1 << 0,
        Pages = 1 << 1,
        GlobalVariables = 1 << 2,
        ConstVariables = 1 << 3,
        TmpVariables = 1 << 4,
        RuntimeInitVariables = 1 << 5,
        Verbs = 1 << 6,
        Procs = 1 << 7,
        OverridingProcs = 1 << 8
    }

    private Owned _owned;

    private Dictionary<string, int>? _procs;
    private Dictionary<string, int>? _overridingProcs;

    /// <summary>Procs this type declares. Do not change it, use <see cref="SetProcDefinition"/>.</summary>
    public Dictionary<string, int> Procs => _procs ?? EmptyMap;
    /// <summary>Overrides this type declares. Do not change it, use <see cref="SetProcDefinition"/>.</summary>
    public Dictionary<string, int> OverridingProcs => _overridingProcs ?? EmptyMap;
    /// <summary>Do not change it, use <see cref="SetVerb"/>.</summary>
    public Dictionary<string, int>? Verbs { get; private set; }

    /// <summary>Variables from their name to their initial value. Use <see cref="SetVariableDefinition"/> to change one.</summary>
    public DefinitionVariables Variables => new(this);

    // Name to slot for declared variables. Shared down the tree, see VarLayout.
    private VarLayout _layout;

    // Initial values by slot, in pages of PageSize. A type that overrides a var copies only the page that holds it.
    private const int PageShift = 4;
    private const int PageSize = 1 << PageShift;
    private const int PageMask = PageSize - 1;
    private DreamValue[]?[] _pages;
    // One bit for each page in _pages that this definition owns.
    private ulong[]? _ownedPages;

    /// <summary>
    /// Slots for variables set at runtime that no type declares. They start at <see cref="ExtraSlotBase"/>, so they
    /// never collide with declared slots, which are dense from 0.
    /// </summary>
    private Dictionary<string, int>? _extraSlots;
    private List<string>? _extraNames;
    private const int ExtraSlotBase = 1 << 24;

    /// <summary>Maps /static variables from name to their index in the global variable table. Do not change it.</summary>
    public Dictionary<string, int> GlobalVariables { get; private set; }
    // Contains hashes of variables that are tagged /const.
    public HashSet<string>? ConstVariables { get; private set; }
    // Contains hashes of variables that are tagged /tmp.
    public HashSet<string>? TmpVariables { get; private set; }
    // Variables whose initial value is set at runtime, e.g. list(). initial() reports these with a placeholder.
    public HashSet<string>? RuntimeInitVariables { get; private set; }

    public DreamObjectDefinition(DreamObjectDefinition copyFrom) {
        DreamManager = copyFrom.DreamManager;
        DreamRefManager = copyFrom.DreamRefManager;
        ObjectTree = copyFrom.ObjectTree;
        AtomManager = copyFrom.AtomManager;
        DreamMapManager = copyFrom.DreamMapManager;
        MapManager = copyFrom.MapManager;
        DreamResourceManager = copyFrom.DreamResourceManager;
        WalkManager = copyFrom.WalkManager;
        EntityManager = copyFrom.EntityManager;
        SerializationManager = copyFrom.SerializationManager;
        AppearanceSystem = copyFrom.AppearanceSystem;
        TransformSystem = copyFrom.TransformSystem;
        PvsOverrideSystem = copyFrom.PvsOverrideSystem;
        MetaDataSystem = copyFrom.MetaDataSystem;
        VerbSystem = copyFrom.VerbSystem;
        ParticlesSystem = copyFrom.ParticlesSystem;

        TreeEntry = copyFrom.TreeEntry;
        InitializationProc = copyFrom.InitializationProc;

        copyFrom.Share(keepProcs: false);
        _layout = copyFrom._layout;
        _pages = copyFrom._pages;
        GlobalVariables = copyFrom.GlobalVariables;
        ConstVariables = copyFrom.ConstVariables;
        TmpVariables = copyFrom.TmpVariables;
        RuntimeInitVariables = copyFrom.RuntimeInitVariables;
        _procs = copyFrom._procs;
        _overridingProcs = copyFrom._overridingProcs;
        Verbs = copyFrom.Verbs;
    }

    public DreamObjectDefinition(DreamManager dreamManager, DreamRefManager dreamRefManager, DreamObjectTree objectTree, AtomManager atomManager, IDreamMapManager dreamMapManager, SharedMapSystem mapManager, DreamResourceManager dreamResourceManager, WalkManager walkManager, IEntityManager entityManager, ISerializationManager serializationManager, ServerAppearanceSystem? appearanceSystem, TransformSystem? transformSystem, PvsOverrideSystem? pvsOverrideSystem, MetaDataSystem? metaDataSystem, ServerVerbSystem? verbSystem, ServerDreamParticlesSystem? particlesSystem, TreeEntry? treeEntry) {
        DreamManager = dreamManager;
        DreamRefManager = dreamRefManager;
        ObjectTree = objectTree;
        AtomManager = atomManager;
        DreamMapManager = dreamMapManager;
        MapManager = mapManager;
        DreamResourceManager = dreamResourceManager;
        WalkManager = walkManager;
        EntityManager = entityManager;
        SerializationManager = serializationManager;
        AppearanceSystem = appearanceSystem;
        TransformSystem = transformSystem;
        PvsOverrideSystem = pvsOverrideSystem;
        MetaDataSystem = metaDataSystem;
        VerbSystem = verbSystem;
        ParticlesSystem = particlesSystem;

        TreeEntry = treeEntry;

        var parent = Parent;
        if (parent != null) {
            InitializationProc = parent.InitializationProc;

            // A child starts with no procs of its own, so the parent keeps its procs.
            parent.Share(keepProcs: true);
            _layout = parent._layout;
            _pages = parent._pages;
            Verbs = parent.Verbs;
            // Don't include root-level globals
            GlobalVariables = parent != ObjectTree.Root.ObjectDefinition ? parent.GlobalVariables : EmptyMap;
            ConstVariables = parent.ConstVariables;
            TmpVariables = parent.TmpVariables;
            RuntimeInitVariables = parent.RuntimeInitVariables;
        } else {
            _layout = new VarLayout(null);
            _pages = Array.Empty<DreamValue[]?>();
            GlobalVariables = EmptyMap;
            _owned = Owned.Layout;
        }
    }

    /// <summary>This definition's collections are now also used by another one. Writes copy them first.</summary>
    private void Share(bool keepProcs) {
        _owned &= keepProcs ? Owned.Procs | Owned.OverridingProcs : Owned.None;
        _ownedPages = null;
    }

    private bool CheckNoConstructors() {
        var noInit = InitializationProc is null ||
                     ObjectTree.Procs[InitializationProc.Value] is DMProc {IsNullProc: true};
        var noNew = !TryGetProc("New", out var proc) || proc is DMProc {IsNullProc: true};
        if (noInit && noNew) {
            return true;
        }

        return false;
    }

    #region Variables

    /// <summary>Sets the initial value of a variable. A name that this type does not have yet is declared here.</summary>
    public void SetVariableDefinition(string variableName, DreamValue value) {
        if (!_layout.TryGetSlot(variableName, out var slot)) {
            if ((_owned & Owned.Layout) == 0) {
                _layout = new VarLayout(_layout);
                _owned |= Owned.Layout;
            }

            slot = _layout.Add(variableName);
            InvalidateVarCaches();
        }

        SetDefault(slot, value);
        _gcDestroyedSlot = GcDestroyedUnknown;
    }

    private void SetDefault(int slot, DreamValue value) {
        var pageIndex = slot >> PageShift;
        if ((_owned & Owned.Pages) == 0 || pageIndex >= _pages.Length) {
            DreamValue[]?[] pages = new DreamValue[Math.Max(_pages.Length, pageIndex + 1)][];
            Array.Copy(_pages, pages, _pages.Length);
            _pages = pages;
            _owned |= Owned.Pages;
        }

        var word = pageIndex >> 6;
        var bit = 1UL << (pageIndex & 63);
        if (_ownedPages is null || _ownedPages.Length <= word)
            Array.Resize(ref _ownedPages, word + 1);

        if ((_ownedPages[word] & bit) == 0) {
            var page = new DreamValue[PageSize];
            if (_pages[pageIndex] is { } shared)
                Array.Copy(shared, page, PageSize);

            _pages[pageIndex] = page;
            _ownedPages[word] |= bit;
        }

        _pages[pageIndex]![slot & PageMask] = value;
    }

    /// <summary>Initial value of a declared slot.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DreamValue GetSlotDefault(int slot) {
        return _pages[slot >> PageShift]![slot & PageMask];
    }

    /// <summary>Initial value of the variable in a slot, if the slot is a declared one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetSlotDefault(int slot, out DreamValue value) {
        if (slot < ExtraSlotBase) {
            value = GetSlotDefault(slot);
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>The number of variables this type declares or inherits.</summary>
    public int VariableCount => _layout.Count;

    /// <summary>Names of all variables in slot order. Count and indexing do not enumerate.</summary>
    public IList<string> VariableNames => new VarNameList(_layout);

    public IEnumerable<KeyValuePair<string, DreamValue>> EnumerateVariables() {
        var slot = 0;
        foreach (var name in _layout.EnumerateNames()) {
            yield return new(name, GetSlotDefault(slot));
            slot++;
        }
    }

    private const int GcDestroyedUnknown = -2;
    private int _gcDestroyedSlot = GcDestroyedUnknown;
    private bool _gcDestroyedDefaultTruthy;

    /// <summary>
    /// The slot of the gc_destroyed var qdel() sets, or -1 if this type has none. Every datum checks it when its
    /// last reference goes away, so it is resolved once per type instead of by name each time.
    /// </summary>
    public int GetGcDestroyedSlot(out bool defaultTruthy) {
        if (_gcDestroyedSlot == GcDestroyedUnknown) {
            if (_layout.TryGetSlot("gc_destroyed", out var slot)) {
                _gcDestroyedSlot = slot;
                _gcDestroyedDefaultTruthy = GetSlotDefault(slot).IsTruthy();
            } else {
                _gcDestroyedSlot = -1;
            }
        }

        defaultTruthy = _gcDestroyedDefaultTruthy;
        return _gcDestroyedSlot;
    }

    /// <summary>Slot for a variable this type declares, or one that was set at runtime without a declaration.</summary>
    public bool TryGetVarSlot(string name, out int slot) {
        if (_layout.TryGetSlot(name, out slot))
            return true;

        if (_extraSlots is not null)
            return _extraSlots.TryGetValue(name, out slot);

        return false;
    }

    /// <summary>
    /// Slot for a variable, assigning one if this type does not declare it. Engine code can
    /// set variables that never appeared in the type tree, and those still need somewhere
    /// to live.
    /// </summary>
    public int GetOrCreateVarSlot(string name) {
        if (TryGetVarSlot(name, out var slot))
            return slot;

        _extraSlots ??= new(StringComparer.Ordinal);
        _extraNames ??= new();
        slot = ExtraSlotBase + _extraNames.Count;
        _extraSlots[name] = slot;
        _extraNames.Add(name);
        return slot;
    }

    public string GetVarSlotName(int slot) {
        if (slot >= ExtraSlotBase)
            return _extraNames![slot - ExtraSlotBase];

        return _layout.GetName(slot);
    }

    public bool HasVariable(string variableName) {
        return _layout.TryGetSlot(variableName, out _);
    }

    /// <summary>Slot for a variable this type declares. Unlike <see cref="TryGetVarSlot"/>, runtime-only slots do not count.</summary>
    public bool TryGetDeclaredVarSlot(string name, out int slot) {
        return _layout.TryGetSlot(name, out slot);
    }

    public bool TryGetVariable(string varName, out DreamValue value) {
        if (_layout.TryGetSlot(varName, out var slot)) {
            value = GetSlotDefault(slot);
            return true;
        }

        value = default;
        return false;
    }

    public void AddGlobalVariable(string name, int globalId) {
        if ((_owned & Owned.GlobalVariables) == 0) {
            GlobalVariables = new Dictionary<string, int>(GlobalVariables);
            _owned |= Owned.GlobalVariables;
        }

        GlobalVariables.Add(name, globalId);
        InvalidateVarCaches();
    }

    public void AddConstVariable(string name) {
        if (ConstVariables?.Contains(name) == true)
            return;

        if ((_owned & Owned.ConstVariables) == 0) {
            ConstVariables = ConstVariables is null ? new() : new HashSet<string>(ConstVariables);
            _owned |= Owned.ConstVariables;
        }

        ConstVariables!.Add(name);
        InvalidateVarCaches();
    }

    public void AddTmpVariable(string name) {
        if (TmpVariables?.Contains(name) == true)
            return;

        if ((_owned & Owned.TmpVariables) == 0) {
            TmpVariables = TmpVariables is null ? new() : new HashSet<string>(TmpVariables);
            _owned |= Owned.TmpVariables;
        }

        TmpVariables!.Add(name);
    }

    public void SetRuntimeInitVariable(string name, bool runtimeInit) {
        if ((RuntimeInitVariables?.Contains(name) == true) == runtimeInit)
            return;

        if ((_owned & Owned.RuntimeInitVariables) == 0) {
            RuntimeInitVariables = RuntimeInitVariables is null ? new() : new HashSet<string>(RuntimeInitVariables);
            _owned |= Owned.RuntimeInitVariables;
        }

        if (runtimeInit)
            RuntimeInitVariables!.Add(name);
        else
            RuntimeInitVariables!.Remove(name);
    }

    #endregion

    #region Var access cache

    // The interpreter reads and writes vars by name id. For each type, a small table maps a name id to the slot of
    // a plain var: a declared var with no special code in the object's class, not static. A hit skips the name
    // switches of the class and the name lookup. A change to any type's vars or statics clears every table.
    public const int VarReadable = 1;
    public const int VarWritable = 2;
    private const int VarSlotShift = 2;

    private static int _varCacheVersion;
    private int _vcVersion = -1;
    // The class of the objects the table is for. Objects of another class with this type use the name path.
    private Type? _vcClass;
    private int[]? _vcKeys;
    private int[]? _vcValues;
    private int _vcCount;

    // Names that the class's TryGetVar or SetVar handles itself. VarAccessCacheTests checks them against the source.
    private static readonly FrozenSet<string> DatumSpecialVars = new[] {"type", "parent_type", "vars", "tag"}
        .ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> AtomSpecialVars = DatumSpecialVars.Concat(AtomManager.AppearanceVarNames).Concat(new[] {
        // DreamObjectAtom
        "appearance", "density", "filters", "loc", "overlays", "pixloc", "underlays", "verbs", "vis_contents", "vis_locs",
        "x", "y", "z",
        // DreamObjectMovable
        "bound_height", "bound_width", "bound_x", "bound_y", "contents", "desc", "locs", "name", "particles",
        "screen_loc", "step_size",
        // DreamObjectMob
        "ckey", "client", "key", "see_invisible", "sight",
        // DreamObjectTurf
        "od_ship_block"
        // DreamObjectArea: no other names
    }).ToFrozenSet(StringComparer.Ordinal);

    private static FrozenSet<string>? SpecialVarsOf(Type objectClass) {
        if (objectClass == typeof(DreamObject))
            return DatumSpecialVars;
        if (objectClass == typeof(DreamObjectAtom) || objectClass == typeof(DreamObjectMovable) ||
            objectClass == typeof(DreamObjectMob) || objectClass == typeof(DreamObjectTurf) ||
            objectClass == typeof(DreamObjectArea))
            return AtomSpecialVars;
        return null;
    }

    /// <summary>False if objects of this class can have special code for the var, or the class is not known</summary>
    public static bool IsPlainVarName(Type objectClass, string name) {
        return SpecialVarsOf(objectClass) is { } special && !special.Contains(name);
    }

    private static void InvalidateVarCaches() {
        _varCacheVersion++;
    }

    /// <summary>
    /// How the interpreter can get to var <paramref name="name"/> (string id <paramref name="nameId"/>) of
    /// <paramref name="obj"/>: the slot shifted left by 2 with <see cref="VarReadable"/> and
    /// <see cref="VarWritable"/>, or 0 for the name path.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetVarAccess(DreamObject obj, int nameId, string name) {
        if (_vcVersion == _varCacheVersion && _vcClass == obj.GetType() && _vcKeys is { } keys) {
            var mask = keys.Length - 1;
            var key = nameId + 1;
            var i = (int)((uint)key * 0x9E3779B9u >> 16) & mask;
            while (true) {
                var here = keys[i];
                if (here == key)
                    return _vcValues![i];
                if (here == 0)
                    break;
                i = (i + 1) & mask;
            }
        }

        return FillVarAccess(obj, nameId, name);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int VarAccessSlot(int access) => access >> VarSlotShift;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int FillVarAccess(DreamObject obj, int nameId, string name) {
        if (_vcVersion != _varCacheVersion) {
            _vcVersion = _varCacheVersion;
            _vcClass = null;
            _vcKeys = null;
            _vcValues = null;
            _vcCount = 0;
        }

        var objectClass = obj.GetType();
        if (_vcClass is null)
            _vcClass = objectClass;
        else if (_vcClass != objectClass)
            return 0;

        var access = 0;
        if (IsPlainVarName(objectClass, name) && !GlobalVariables.ContainsKey(name) &&
            _layout.TryGetSlot(name, out var slot)) {
            access = (slot << VarSlotShift) | VarReadable;
            if (ConstVariables is null || !ConstVariables.Contains(name))
                access |= VarWritable;
        }

        if (_vcKeys is null) {
            _vcKeys = new int[8];
            _vcValues = new int[8];
        } else if ((_vcCount + 1) * 2 > _vcKeys.Length) {
            var oldKeys = _vcKeys;
            var oldValues = _vcValues!;
            _vcKeys = new int[oldKeys.Length * 2];
            _vcValues = new int[oldKeys.Length * 2];
            _vcCount = 0;
            for (var j = 0; j < oldKeys.Length; j++) {
                if (oldKeys[j] != 0)
                    InsertVarAccess(oldKeys[j], oldValues[j]);
            }
        }

        InsertVarAccess(nameId + 1, access);
        return access;
    }

    private void InsertVarAccess(int key, int access) {
        var keys = _vcKeys!;
        var mask = keys.Length - 1;
        var i = (int)((uint)key * 0x9E3779B9u >> 16) & mask;
        while (keys[i] != 0 && keys[i] != key)
            i = (i + 1) & mask;

        if (keys[i] == 0)
            _vcCount++;
        keys[i] = key;
        _vcValues![i] = access;
    }

    #endregion

    #region Procs

    public void SetVerb(string name, int procId) {
        if ((_owned & Owned.Verbs) == 0) {
            Verbs = Verbs is null ? new() : new Dictionary<string, int>(Verbs);
            _owned |= Owned.Verbs;
        }

        Verbs![name] = procId;
    }

    public void SetProcDefinition(string procName, int procId, bool replace = false) {
        _procVersion++;
        if (HasProc(procName) && !replace) {
            var proc = ObjectTree.Procs[procId];
            proc.SuperProc = GetProc(procName);
            if ((_owned & Owned.OverridingProcs) == 0) {
                _overridingProcs = _overridingProcs is null ? new() : new(_overridingProcs);
                _owned |= Owned.OverridingProcs;
            }

            _overridingProcs![procName] = procId;
        } else {
            if ((_owned & Owned.Procs) == 0) {
                _procs = _procs is null ? new() : new(_procs);
                _owned |= Owned.Procs;
            }

            _procs![procName] = procId;
        }
    }

    public DreamProc GetProc(string procName) {
        if (TryGetProc(procName, out DreamProc? proc)) {
            return proc;
        } else {
            throw new DMException("Object type '" + Type + "' does not have a proc named '" + procName + "'");
        }
    }

    // Resolving a proc by name walks the type's ancestry with two lookups per level, and every New(), Del() and
    // obj.proc() call does it, so results (misses too) are cached per type. A child's answer depends on its
    // ancestors' procs, so any change to any type's procs clears every cache.
    private static int _procVersion;
    private int _procCacheVersion = -1;
    private Dictionary<string, DreamProc?>? _procCache;

    public bool TryGetProc(string procName, [NotNullWhen(true)] out DreamProc? proc) {
        if (_procCacheVersion != _procVersion) {
            _procCache?.Clear();
            _procCacheVersion = _procVersion;
        }

        _procCache ??= new(StringComparer.Ordinal);
        if (_procCache.TryGetValue(procName, out proc))
            return proc != null;

        var found = TryGetProcUncached(procName, out proc);
        _procCache[procName] = proc;
        return found;
    }

    private bool TryGetProcUncached(string procName, [NotNullWhen(true)] out DreamProc? proc) {
        if (_overridingProcs != null && _overridingProcs.TryGetValue(procName, out var procId)) {
            proc = ObjectTree.Procs[procId];
            return true;
        } else if (_procs != null && _procs.TryGetValue(procName, out procId)) {
            proc = ObjectTree.Procs[procId];
            return true;
        } else if (Parent != null) {
            return Parent.TryGetProc(procName, out proc);
        } else {
            proc = null;
            return false;
        }
    }

    public bool HasProc(string procName) {
        if (_procs != null && _procs.ContainsKey(procName)) {
            return true;
        } else if (Parent != null) {
            return Parent.HasProc(procName);
        } else {
            return false;
        }
    }

    #endregion

    #region Hot reload

    /// <summary>A hot reload sets this type's own procs of a name: its declaration and its last override (null: none)</summary>
    public void HotReloadSetOwnProcs(string procName, int? declaration, int? lastOverride) {
        _procVersion++;
        _noConstructors = null;
        if ((_owned & Owned.Procs) == 0) {
            _procs = _procs is null ? new() : new(_procs);
            _owned |= Owned.Procs;
        }

        if ((_owned & Owned.OverridingProcs) == 0) {
            _overridingProcs = _overridingProcs is null ? new() : new(_overridingProcs);
            _owned |= Owned.OverridingProcs;
        }

        if (declaration is { } decl)
            _procs![procName] = decl;
        else
            _procs!.Remove(procName);

        if (lastOverride is { } over)
            _overridingProcs![procName] = over;
        else
            _overridingProcs!.Remove(procName);
    }

    /// <summary>A hot reload changed procs somewhere: every type resolves its procs again</summary>
    public static void HotReloadProcsChanged() {
        _procVersion++;
    }

    /// <summary>A hot reload changed procs or vars: constructors and var caches are worked out again</summary>
    public void HotReloadReset() {
        _noConstructors = null;
        _gcDestroyedSlot = GcDestroyedUnknown;
        InvalidateVarCaches();
    }

    /// <summary>
    /// A hot reload declares a var on a type that exists: every definition in <paramref name="subtree"/> gets it.
    /// Slots are dense down each chain of layouts, so a layout that others build on cannot take a new name: the
    /// definitions on it get a new layout on top. Slots already used keep their numbers, so objects keep their values.
    /// </summary>
    public static void HotReloadDeclareVar(List<DreamObjectDefinition> subtree, IEnumerable<DreamObjectDefinition> all, string name) {
        var inSubtree = new HashSet<DreamObjectDefinition>(subtree);
        var parents = new HashSet<VarLayout>();
        var users = new Dictionary<VarLayout, List<DreamObjectDefinition>>();
        foreach (var def in all) {
            if (def._layout.Parent is { } parent)
                parents.Add(parent);
            if (!users.TryGetValue(def._layout, out var list))
                users[def._layout] = list = new();
            list.Add(def);
        }

        foreach (var def in subtree) {
            var layout = def._layout;
            if (layout.TryGetSlot(name, out _))
                continue;

            var onLayout = users[layout];
            if (!parents.Contains(layout) && onLayout.TrueForAll(inSubtree.Contains)) {
                layout.Add(name);
                continue;
            }

            var fresh = new VarLayout(layout);
            fresh.Add(name);
            var moved = onLayout.FindAll(inSubtree.Contains);
            foreach (var user in moved) {
                user._layout = fresh;
                user._owned |= Owned.Layout;
            }

            onLayout.RemoveAll(inSubtree.Contains);
            parents.Add(layout);
            users[fresh] = moved;
        }

        InvalidateVarCaches();
    }

    public void HotReloadSetConst(string name, bool isConst) {
        if (isConst) {
            AddConstVariable(name);
        } else if (ConstVariables?.Contains(name) == true) {
            ConstVariables = new HashSet<string>(ConstVariables);
            _owned |= Owned.ConstVariables;
            ConstVariables.Remove(name);
            InvalidateVarCaches();
        }
    }

    public void HotReloadSetTmp(string name, bool isTmp) {
        if (isTmp) {
            AddTmpVariable(name);
        } else if (TmpVariables?.Contains(name) == true) {
            TmpVariables = new HashSet<string>(TmpVariables);
            _owned |= Owned.TmpVariables;
            TmpVariables.Remove(name);
        }
    }

    public void HotReloadAddStatic(string name, int globalId) {
        if (GlobalVariables.TryGetValue(name, out var id) && id == globalId)
            return;
        if ((_owned & Owned.GlobalVariables) == 0) {
            GlobalVariables = new Dictionary<string, int>(GlobalVariables);
            _owned |= Owned.GlobalVariables;
        }

        GlobalVariables[name] = globalId;
        InvalidateVarCaches();
    }

    public void HotReloadRemoveVerb(string name) {
        if (Verbs is null || !Verbs.ContainsKey(name))
            return;

        if ((_owned & Owned.Verbs) == 0) {
            Verbs = new Dictionary<string, int>(Verbs);
            _owned |= Owned.Verbs;
        }

        Verbs.Remove(name);
    }

    #endregion

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsSubtypeOf(TreeEntry ancestor) {
        return TreeEntry.IsSubtypeOf(ancestor);
    }
}

/// <summary>
/// Read-only view of a definition's variables and their initial values, in declaration order.
/// </summary>
public readonly struct DefinitionVariables(DreamObjectDefinition definition) : IEnumerable<KeyValuePair<string, DreamValue>> {
    public int Count => definition.VariableCount;

    public IEnumerable<string> Keys => definition.VariableNames;

    public DreamValue this[string name] =>
        definition.TryGetVariable(name, out var value)
            ? value
            : throw new KeyNotFoundException($"The given key '{name}' was not present in the dictionary.");

    public bool ContainsKey(string name) => definition.HasVariable(name);

    public bool TryGetValue(string name, out DreamValue value) => definition.TryGetVariable(name, out value);

    public IEnumerator<KeyValuePair<string, DreamValue>> GetEnumerator() => definition.EnumerateVariables().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Maps declared variable names to dense slots. A layout holds only the names one type adds; the slots of its
/// ancestors' layouts come first. Types that declare nothing new use their parent's layout.
/// One index for the whole tree maps each name to every layout that declares it, so a lookup is one hash probe
/// and a check that the declaring layout is in this layout's chain.
/// </summary>
internal sealed class VarLayout {
    public readonly VarLayout? Parent;
    // Ancestors from the root, with this layout last. _chain[l._depth] == l for every ancestor l.
    private readonly VarLayout[] _chain;
    private readonly int _depth;
    // Creation order. Types load parents first, so this is a pre-order of the layout tree.
    private readonly int _order;
    // First slot that this layout adds
    private readonly int _base;
    private readonly List<string> _names = new();
    private readonly SharedIndex _index;

    private readonly record struct VarDecl(VarLayout Layout, int Slot);

    private sealed class SharedIndex {
        // Declarations of each name, sorted by layout order
        public readonly Dictionary<string, VarDecl[]> Names = new(StringComparer.Ordinal);
        public int NextOrder;
    }

    public int Count => _base + _names.Count;

    public VarLayout(VarLayout? parent) {
        Parent = parent;
        if (parent is null) {
            _chain = [this];
            _index = new();
        } else {
            _depth = parent._depth + 1;
            _chain = new VarLayout[_depth + 1];
            Array.Copy(parent._chain, _chain, parent._chain.Length);
            _chain[_depth] = this;
            _base = parent.Count;
            _index = parent._index;
        }

        _order = _index.NextOrder++;
    }

    public int Add(string name) {
        var slot = Count;
        _names.Add(name);

        ref var decls = ref CollectionsMarshal.GetValueRefOrAddDefault(_index.Names, name, out _);
        if (decls is null) {
            decls = [new(this, slot)];
        } else {
            var insertAt = decls.Length;
            while (insertAt > 0 && decls[insertAt - 1].Layout._order > _order)
                insertAt--;

            decls = [..decls.AsSpan(0, insertAt), new(this, slot), ..decls.AsSpan(insertAt)];
        }

        return slot;
    }

    private bool IsAncestorOrSelf(VarLayout layout) {
        var depth = layout._depth;
        return depth < _chain.Length && _chain[depth] == layout;
    }

    public bool TryGetSlot(string name, out int slot) {
        if (_index.Names.TryGetValue(name, out var decls)) {
            if (decls.Length <= 4) {
                foreach (var decl in decls) {
                    if (IsAncestorOrSelf(decl.Layout)) {
                        slot = decl.Slot;
                        return true;
                    }
                }
            } else {
                // A name has at most one declaration in a chain, and declarations of one name never nest. In
                // pre-order, the one that holds this layout is the last one at or before it.
                var low = 0;
                var high = decls.Length - 1;
                while (low <= high) {
                    var mid = (low + high) >> 1;
                    if (decls[mid].Layout._order <= _order)
                        low = mid + 1;
                    else
                        high = mid - 1;
                }

                if (high >= 0 && IsAncestorOrSelf(decls[high].Layout)) {
                    slot = decls[high].Slot;
                    return true;
                }

                // A layout made after load can break the pre-order. Check them all.
                foreach (var decl in decls) {
                    if (IsAncestorOrSelf(decl.Layout)) {
                        slot = decl.Slot;
                        return true;
                    }
                }
            }
        }

        slot = 0;
        return false;
    }

    public string GetName(int slot) {
        for (VarLayout? layout = this; layout != null; layout = layout.Parent) {
            if (slot >= layout._base)
                return layout._names[slot - layout._base];
        }

        throw new ArgumentOutOfRangeException(nameof(slot));
    }

    /// <summary>Every name in slot order.</summary>
    public IEnumerable<string> EnumerateNames() {
        foreach (var layout in _chain) {
            foreach (var name in layout._names)
                yield return name;
        }
    }
}

/// <summary>Read-only list of a layout's names, so LINQ Count() and ElementAt() do not walk every name.</summary>
internal sealed class VarNameList(VarLayout layout) : IList<string>, IReadOnlyList<string> {
    public int Count => layout.Count;
    public bool IsReadOnly => true;

    public string this[int index] {
        get => (uint)index < (uint)layout.Count ? layout.GetName(index) : throw new ArgumentOutOfRangeException(nameof(index));
        set => throw new NotSupportedException();
    }

    public IEnumerator<string> GetEnumerator() => layout.EnumerateNames().GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Contains(string item) => layout.TryGetSlot(item, out _);
    public int IndexOf(string item) => layout.TryGetSlot(item, out var slot) ? slot : -1;

    public void CopyTo(string[] array, int arrayIndex) {
        foreach (var name in layout.EnumerateNames())
            array[arrayIndex++] = name;
    }

    public void Add(string item) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Remove(string item) => throw new NotSupportedException();
    public void Insert(int index, string item) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}
