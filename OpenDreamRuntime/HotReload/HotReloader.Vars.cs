using System.Linq;
using System.Text.Json;
using DMCompiler.Json;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.HotReload;

public sealed partial class HotReloader {
    private sealed partial class Plan {
        // Globals: type and root statics by their type and name, proc statics by their proc and name

        private readonly List<int> _newGlobals = new(); // new compile ids, in the order of their new ids
        private string?[]? _cGlobalKeys;
        private Dictionary<int, string> _liveGlobalKeys = default!;

        private void MapGlobals() {
            int cCount = json.Globals?.GlobalCount ?? 0;
            var cNames = json.Globals?.Names ?? new List<string>();
            var cKeys = new string?[cCount];
            for (int i = 0; i < Types.Length; i++) {
                if (Types[i].GlobalVariables is not { } statics)
                    continue;
                foreach (var (name, id) in statics)
                    cKeys[id] = $"T:{Types[i].Path}:{name}";
            }

            var cExcluded = new HashSet<int>(json.Globals?.InitProcs?.Values ?? Enumerable.Empty<int>());
            var cOwner = new int[cCount];
            Array.Fill(cOwner, -1);
            for (int cid = 0; cid < Procs.Length; cid++) {
                // Only procs with a place own statics, as on the running side
                if (cExcluded.Contains(cid) || _procKey[cid] == null || Procs[cid].Bytecode is not { } code)
                    continue;
                int owner = cid;
                BytecodeWalker.Walk(code, (kind, id) => {
                    if (kind == IdKind.Global && id >= 0 && id < cCount && cKeys[id] == null && cOwner[id] == -1)
                        cOwner[id] = owner;
                    return id;
                });
            }

            ProcStaticKeys(cKeys, cOwner, cNames, owner => _procKey[owner]);
            NumberKeyless(cKeys, cNames);
            _cGlobalKeys = cKeys;

            _liveGlobalKeys = LiveGlobalKeys();
            var liveByKey = new Dictionary<string, int>();
            foreach (var (id, key) in _liveGlobalKeys)
                liveByKey.TryAdd(key, id);

            _globalMap = new int[cCount];
            int next = _dm.Globals.Length;
            for (int g = 0; g < cCount; g++) {
                var key = cKeys[g]!;
                if (liveByKey.Remove(key, out var live)) {
                    _globalMap[g] = live;
                    _globalMapped.Add(live);
                } else {
                    _globalMap[g] = next++;
                    _newGlobals.Add(g);
                }
            }
        }

        /// <summary>Globals with no type and no proc: by name and their order among those of that name</summary>
        private static void NumberKeyless(string?[] keys, IReadOnlyList<string> names) {
            var seen = new Dictionary<string, int>();
            for (int g = 0; g < keys.Length; g++) {
                if (keys[g] != null)
                    continue;
                seen.TryGetValue(names[g], out var n);
                seen[names[g]] = n + 1;
                keys[g] = $"G:{names[g]}#{n}";
            }
        }

        private static void ProcStaticKeys(string?[] keys, int[] owners, IReadOnlyList<string> names, Func<int, string?> procKey) {
            var ordinal = new Dictionary<(int, string), int>();
            for (int g = 0; g < keys.Length; g++) {
                if (keys[g] != null || owners[g] < 0 || procKey(owners[g]) is not { } owner)
                    continue;
                var at = (owners[g], names[g]);
                ordinal.TryGetValue(at, out var n);
                ordinal[at] = n + 1;
                keys[g] = $"P:{owner}:{names[g]}#{n}";
            }
        }

        private Dictionary<int, string> LiveGlobalKeys() {
            int count = _dm.Globals.Length;
            var keys = new string?[count];
            foreach (var type in _tree.Types) {
                var statics = type.ObjectDefinition.GlobalVariables;
                var parent = type.ParentEntry?.ObjectDefinition.GlobalVariables;
                foreach (var (name, id) in statics) {
                    if (id < count && (parent == null || !parent.TryGetValue(name, out var parentId) || parentId != id))
                        keys[id] = $"T:{type.Path}:{name}";
                }
            }

            var procKeys = LiveProcKeys();
            var excluded = new HashSet<int>(_dm.GlobalInitProcs.Where(p => p != null).Select(p => p!.Value));
            var owners = new int[count];
            Array.Fill(owners, -1);
            foreach (var (proc, _) in procKeys.OrderBy(p => p.Key.Id)) {
                if (excluded.Contains(proc.Id))
                    continue;
                int owner = proc.Id;
                BytecodeWalker.Walk(reloader.Clean(proc), (kind, id) => {
                    if (kind == IdKind.Global && id >= 0 && id < count && keys[id] == null && owners[id] == -1)
                        owners[id] = owner;
                    return id;
                });
            }

            var byId = procKeys.ToDictionary(p => p.Key.Id, p => p.Value);
            ProcStaticKeys(keys, owners, _dm.GlobalNames, owner => byId.GetValueOrDefault(owner));
            NumberKeyless(keys, _dm.GlobalNames);
            var result = new Dictionary<int, string>(count);
            for (int g = 0; g < count; g++)
                result[g] = keys[g]!;
            return result;
        }

        private Dictionary<DMProc, string> LiveProcKeys() {
            var keys = new Dictionary<DMProc, string>();
            foreach (var type in _tree.Types) {
                foreach (var name in reloader.LiveOwnProcNames(type)) {
                    // Counted with natives, as a native in place of the declaration stands for it
                    var chain = reloader.LiveOwnChain(type, name);
                    for (int k = 0; k < chain.Count; k++) {
                        if (chain[k] is DMProc dm)
                            keys[dm] = $"{type.Path}|{name}|{k}";
                    }
                }

                if (OwnInitProc(type) is { } init)
                    keys[init] = $"{type.Path}|<init>|0";
            }

            foreach (var (name, id) in _tree.GlobalProcIds) {
                if (_tree.Procs[id] is DMProc dm)
                    keys[dm] = $"/|{name}|0";
            }

            return keys;
        }

        private void PairGlobalVarInitProcs() {
            if (json.Globals?.InitProcs is not { } initProcs)
                return;

            foreach (var (g, cid) in initProcs) {
                _procKey[cid] = $"<init of {json.Globals.Names[g]}>";
                _globalVarInitProcs.Add(cid);
                int live = _globalMap[g];
                if (live < _dm.Globals.Length && _dm.GlobalInitProcs[live] is { } liveProc && _tree.Procs[liveProc] is DMProc dm) {
                    _procMap[cid] = liveProc;
                    _procLive[cid] = dm;
                } else {
                    AddProc(cid);
                    if (live < _dm.Globals.Length)
                        ProcProblem(cid, $"The initializer of global {json.Globals.Names[g]} changed: it runs again after a world reboot");
                }
            }
        }


        private void CompareGlobals() {
            if (json.Globals is not { } globals)
                return;

            var initial = _dm.GlobalInitialJson;
            for (int g = 0; g < globals.GlobalCount; g++) {
                int live = _globalMap[g];
                if (live >= _dm.Globals.Length)
                    continue;

                string? value = null;
                if (globals.Globals.TryGetValue(g, out var element) && element is JsonElement e)
                    value = JsonValues.Canon(e, Types, Procs);
                string? liveValue = live < initial.Length ? initial[live] : null;
                if (value != liveValue)
                    GlobalProblem(g, $"The initial value of global {globals.Names[g]} changed: it takes the new value after a world reboot");
            }

            foreach (var g in _newGlobals) {
                var key = CGlobalKey(g);
                // A var that turned static: its objects hold it per object, the code now reads one global
                if (key.StartsWith("T:") && TypeOfKey(key) is { } typePath && _tree.TryGetTreeEntry(typePath, out var type) &&
                    type.ObjectDefinition.HasVariable(globals.Names[g]))
                    GlobalProblem(g, $"{typePath}: var {globals.Names[g]} became static; hot reload does not move a var into the global table");
            }

            foreach (var (id, key) in _liveGlobalKeys) {
                if (!key.StartsWith("T:") || !_globalMapped.Add(id) || TypeOfKey(key) is not { } typePath)
                    continue;
                // A static that the new code has as an instance var
                var name = key[(key.LastIndexOf(':') + 1)..];
                if (_cTypeIndex.TryGetValue(typePath, out var ct) && Types[ct].Variables?.ContainsKey(name) == true)
                    VarProblem(ct, name, $"{typePath}: var {name} is no longer static; hot reload does not move a global into objects");
            }

            NewGlobals();
        }

        private readonly HashSet<int> _globalMapped = new();
        private Dictionary<string, int>? _cTypeIndexCache;

        private Dictionary<string, int> _cTypeIndex {
            get {
                if (_cTypeIndexCache == null) {
                    _cTypeIndexCache = new Dictionary<string, int>(Types.Length);
                    for (int i = 0; i < Types.Length; i++)
                        _cTypeIndexCache[Types[i].Path] = i;
                }

                return _cTypeIndexCache;
            }
        }

        private static string? TypeOfKey(string key) {
            // T:<path>:<name>
            int last = key.LastIndexOf(':');
            return last > 2 ? key[2..last] : null;
        }

        private string CGlobalKey(int g) {
            if (_cGlobalKeys != null && g < _cGlobalKeys.Length && _cGlobalKeys[g] is { } key)
                return key;
            return $"G:{json.Globals!.Names[g]}";
        }

        // Vars of types in both

        private readonly Dictionary<int, HashSet<string>> _cConsts = new();
        private readonly Dictionary<int, HashSet<string>> _cTmps = new();

        private HashSet<string> Effective(int type, Dictionary<int, HashSet<string>> memo, Func<DreamTypeJson, HashSet<string>?> own) {
            if (memo.TryGetValue(type, out var set))
                return set;

            var parent = Types[type].Parent is { } p ? Effective(p, memo, own) : new HashSet<string>();
            set = own(Types[type]) is { Count: > 0 } mine ? new HashSet<string>(parent.Concat(mine)) : parent;
            memo[type] = set;
            return set;
        }

        /// <summary>The default the new compile gives a type: the nearest type up its chain that sets the var</summary>
        private object? EffectiveDefault(int type, string name) {
            for (int? t = type; t is { } i; t = Types[i].Parent) {
                if (Types[i].Variables != null && Types[i].Variables!.TryGetValue(name, out var value))
                    return value;
            }

            return null;
        }

        private enum VarChange {
            NewVar,
            Default,
            Const,
            Tmp,
            RuntimeInit
        }

        /// <summary>A var of a type that exists changes; applied parents first. Value is a json value of the new compile.</summary>
        private sealed record VarEdit(TreeEntry Type, int CType, string Name, VarChange Change, object? Value);

        private readonly List<VarEdit> _varEdits = new();

        private void CompareVars() {
            for (int i = 0; i < Types.Length; i++) {
                if (!_tree.TryGetTreeEntry(Types[i].Path, out var type))
                    continue;
                var parentPath = Types[i].Parent is { } parent ? Types[parent].Path : null;
                if (type.ParentEntry?.Path != parentPath)
                    continue;

                var ct = Types[i];
                var def = type.ObjectDefinition;
                bool atom = def.IsSubtypeOf(_tree.Atom);
                if (ct.Variables != null) {
                    foreach (var (name, value) in ct.Variables) {
                        if (ct.GlobalVariables?.ContainsKey(name) == true)
                            continue;
                        if (!def.TryGetVariable(name, out var live)) {
                            VarChanged(i, type, name, VarChange.NewVar, value);
                            continue;
                        }

                        if (atom && name is "name" or "text" && value is not JsonElement { ValueKind: JsonValueKind.String })
                            continue;
                        if (!JsonValues.Same(value, live, Types, Procs))
                            VarChanged(i, type, name, VarChange.Default, value);
                        else if ((ct.RuntimeInitVariables?.Contains(name) ?? false) != (def.RuntimeInitVariables?.Contains(name) ?? false))
                            VarChanged(i, type, name, VarChange.RuntimeInit, value);
                    }
                }

                // An override that the new code no longer has: the type takes the value it inherits now
                if (type.ParentEntry is { } parentType) {
                    var parentDef = parentType.ObjectDefinition;
                    int count = parentDef.VariableCount;
                    for (int slot = 0; slot < count; slot++) {
                        if (SameValue(def.GetSlotDefault(slot), parentDef.GetSlotDefault(slot)))
                            continue;
                        var name = def.GetVarSlotName(slot);
                        if (ct.Variables?.ContainsKey(name) == true || (atom && name is "name" or "text"))
                            continue;
                        VarChanged(i, type, name, VarChange.Default, EffectiveDefault(i, name));
                    }
                }

                var consts = Effective(i, _cConsts, t => t.ConstVariables);
                var liveConsts = def.ConstVariables ?? new HashSet<string>();
                foreach (var name in consts.Except(liveConsts).Concat(liveConsts.Except(consts)).Distinct())
                    VarChanged(i, type, name, VarChange.Const, null);

                var tmps = Effective(i, _cTmps, t => t.TmpVariables);
                var liveTmps = def.TmpVariables ?? new HashSet<string>();
                foreach (var name in tmps.Except(liveTmps).Concat(liveTmps.Except(tmps)).Distinct())
                    VarChanged(i, type, name, VarChange.Tmp, null);
            }
        }

        private static bool SameValue(DreamValue a, DreamValue b) {
            if (a.Type != b.Type)
                return false;
            if (a.TryGetValueAsFloat(out var fa) && b.TryGetValueAsFloat(out var fb))
                return fa.Equals(fb);
            if (a.TryGetValueAsString(out var sa) && b.TryGetValueAsString(out var sb))
                return sa == sb;
            return a.Equals(b);
        }

        private void VarChanged(int cType, TreeEntry type, string name, VarChange change, object? value) {
            // World settings are read when the world starts
            if (type.ObjectDefinition.IsSubtypeOf(_tree.World) && change is VarChange.Default or VarChange.NewVar) {
                VarProblem(cType, name, $"/world: var {name} changed; world settings are read at the start: it comes in after a world reboot");
                return;
            }

            _varEdits.Add(new VarEdit(type, cType, name, change, value));
            if (change == VarChange.NewVar)
                result.Count("vars");
            else
                result.Count("defaults");
        }

        private void NewTypes() {
            result.Count("types", _newTypes.Count);
            foreach (var i in _newTypes) {
                if (Types[i].Parent == null)
                    Problem($"{Types[i].Path} is a new type with no parent");
            }
        }

        private void TypeParentChanged(int cType, TreeEntry type, string? parentPath) {
            var message = $"The parent type of {type.Path} changed to {parentPath}; hot reload does not move a type in the tree: it comes in after a world reboot";
            if (Types[cType].VarLocations?.ContainsKey("parent_type") == true)
                VarProblem(cType, "parent_type", message);
            else if (Types[cType].Procs is { Count: > 0 } procs && procs[0].Count > 0)
                ProcProblem(procs[0][0], message);
            else
                Problem(message);
        }

        /// <summary>Types whose var initializer proc came or went: path, and the new compile's init proc (null: none)</summary>
        private readonly List<(TreeEntry Type, int? CInit)> _initChanges = new();

        private void InitProcAddedOrRemoved(int cType, TreeEntry type, int? cInit, DMProc? liveInit) {
            _initChanges.Add((type, cInit));
            if (cInit is { } c)
                AddProc(c);
            else if (liveInit != null)
                result.Count("procsRemoved");
        }

        /// <summary>A problem at the line that declares or sets the var: the type's, else the nearest parent's</summary>
        private void VarProblem(int cType, string name, string message, string needs = HotReloadProblem.NeedsReboot) {
            for (int? t = cType; t is { } i; t = Types[i].Parent) {
                if (Types[i].VarLocations?.TryGetValue(name, out var location) != true)
                    continue;
                int colon = location!.LastIndexOf(':');
                int.TryParse(location[(colon + 1)..], out var line);
                Problem(message, needs, colon > 0 ? location[..colon] : location, line);
                return;
            }

            Problem(message, needs);
        }

        /// <summary>A problem at a global's declaration when it is a type's or the root's</summary>
        private void GlobalProblem(int g, string message) {
            var key = CGlobalKey(g);
            if (key.StartsWith("T:") && TypeOfKey(key) is { } path && _cTypeIndex.TryGetValue(path, out var type))
                VarProblem(type, json.Globals!.Names[g], message);
            else
                Problem(message);
        }

        private void NewGlobals() {
            result.Count("vars", _newGlobals.Count);
            foreach (var g in _newGlobals)
                reloader._sawmill.Debug($"Hot reload: new global {json.Globals!.Names[g]} ({CGlobalKey(g)})");
        }
    }
}
