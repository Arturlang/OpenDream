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
                if (cExcluded.Contains(cid) || Procs[cid].Bytecode is not { } code)
                    continue;
                int owner = cid;
                BytecodeWalker.Walk(code, (kind, id) => {
                    if (kind == IdKind.Global && id >= 0 && id < cCount && cKeys[id] == null && cOwner[id] == -1)
                        cOwner[id] = owner;
                    return id;
                });
            }

            ProcStaticKeys(cKeys, cOwner, cNames, owner => _procKey[owner]);

            _liveGlobalKeys = LiveGlobalKeys();
            var liveByKey = new Dictionary<string, int>();
            foreach (var (id, key) in _liveGlobalKeys)
                liveByKey.TryAdd(key, id);

            _globalMap = new int[cCount];
            int next = _dm.Globals.Length;
            for (int g = 0; g < cCount; g++) {
                var key = cKeys[g] ?? $"G:{cNames[g]}";
                if (liveByKey.Remove(key, out var live)) {
                    _globalMap[g] = live;
                } else {
                    _globalMap[g] = next++;
                    _newGlobals.Add(g);
                }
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
            var result = new Dictionary<int, string>(count);
            for (int g = 0; g < count; g++)
                result[g] = keys[g] ?? $"G:{_dm.GlobalNames[g]}";
            return result;
        }

        private Dictionary<DMProc, string> LiveProcKeys() {
            var keys = new Dictionary<DMProc, string>();
            foreach (var type in _tree.Types) {
                foreach (var name in reloader.LiveOwnProcNames(type)) {
                    var list = reloader.LiveOwnProcs(type, name);
                    for (int k = 0; k < list.Count; k++)
                        keys[list[k]] = $"{type.Path}|{name}|{k}";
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
                    Problem($"The initial value of global {globals.Names[g]} changed: it takes the new value after a world reboot");
            }

            NewGlobals();
        }

        // Vars of types that are in both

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
                        if (!def.TryGetVariable(name, out var live)) {
                            VarChanged(i, type, name, VarChange.NewVar, value);
                            continue;
                        }

                        if (atom && name is "name" or "text" && value is not JsonElement { ValueKind: JsonValueKind.String })
                            continue;
                        if (!JsonValues.Same(value, live, Types, Procs))
                            VarChanged(i, type, name, VarChange.Default, value);
                        else if ((ct.RuntimeInitVariables?.Contains(name) ?? false) != (def.RuntimeInitVariables?.Contains(name) ?? false))
                            VarChanged(i, type, name, VarChange.Default, value);
                    }
                }

                // An override that the new code no longer has: the type takes its parent's value
                if (type.ParentEntry is { } parentType) {
                    var parentDef = parentType.ObjectDefinition;
                    int count = parentDef.VariableCount;
                    for (int slot = 0; slot < count; slot++) {
                        if (SameValue(def.GetSlotDefault(slot), parentDef.GetSlotDefault(slot)))
                            continue;
                        var name = def.GetVarSlotName(slot);
                        if (ct.Variables?.ContainsKey(name) == true || (atom && name is "name" or "text"))
                            continue;
                        VarChanged(i, type, name, VarChange.OverrideRemoved, null);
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

        private enum VarChange {
            NewVar,
            Default,
            OverrideRemoved,
            Const,
            Tmp
        }

        private void VarChanged(int cType, TreeEntry type, string name, VarChange change, object? value) {
            var what = change switch {
                VarChange.NewVar => "is a new var",
                VarChange.Default => "has a new default",
                VarChange.OverrideRemoved => "no longer has its own default",
                VarChange.Const => "changed const",
                _ => "changed tmp"
            };

            Problem($"{type.Path}: var {name} {what}; hot reload does not change vars yet", HotReloadProblem.NeedsReboot);
        }

        private void NewTypes() {
            foreach (var i in _newTypes)
                Problem($"{Types[i].Path} is a new type; hot reload does not add types yet");
        }

        private void TypeParentChanged(int cType, TreeEntry type, string? parentPath) {
            Problem($"The parent type of {type.Path} changed to {parentPath}; hot reload does not change parent_type yet");
        }

        private void InitProcAddedOrRemoved(int cType, TreeEntry type, int? cInit, DMProc? liveInit) {
            Problem($"{type.Path}: the var initializers changed (an init proc came or went); hot reload does not change vars yet");
        }

        private void NewGlobals() {
            foreach (var g in _newGlobals)
                Problem($"{json.Globals!.Names[g]} is a new global or static var; hot reload does not add vars yet");
        }

        private void GlobalInitChanged(ProcDefinitionJson? cInit, byte[] liveCode, byte[] newCode) {
            int at = 0;
            while (at < liveCode.Length && at < newCode.Length && liveCode[at] == newCode[at])
                at++;

            string file = string.Empty;
            int line = 0;
            if (cInit != null) {
                foreach (var info in cInit.SourceInfo) {
                    if (info.Offset > at)
                        break;
                    if (info.File is { } f)
                        file = json.Strings[f];
                    line = info.Line;
                }
            }

            Problem("A global or static var initializer changed: it runs again after a world reboot", HotReloadProblem.NeedsReboot, file, line);
        }
    }
}
