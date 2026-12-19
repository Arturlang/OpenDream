using System.Linq;
using System.Text.Json;
using DMCompiler.Json;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.HotReload;

public sealed partial class HotReloader {
    private sealed partial class Plan {
        /// <summary>
        /// The fixed order: strings, new types, new globals, procs (new, swapped, moved lines, ..() links), vars of
        /// types that exist (parents first), vars and procs of new types, init procs, type proc lists, global procs,
        /// verbs, caches. Initializers of new globals run last: they are DM code and may use anything the reload adds.
        /// </summary>
        public void Apply() {
            if (_tree.Procs.Count != _firstNewProc)
                throw new InvalidOperationException("The proc table changed between the plan and the apply");

            _tree.Strings.AddRange(_newStrings);
            var addedTypes = AddTypes();
            AddGlobals();
            var replaced = ApplyProcs();
            ApplyVarEdits(addedTypes);
            FillNewTypes(addedTypes);
            AddStatics();
            ApplyInitProcs(addedTypes);

            Relink(addedTypes);
            if (_globalProcIds != null)
                _tree.HotReloadSetGlobalProcIds(_globalProcIds);

            DreamObjectDefinition.HotReloadProcsChanged();
            UpdateVerbs();
            foreach (var type in _tree.Types)
                type.ObjectDefinition.HotReloadReset();
            reloader._atomManager.HotReloadClearCaches();
            _dm.HotReloadRefreshProcs();
            result.CodeChanged = replaced > 0 || _lineMoves.Count > 0 || _addedProcs.Count > 0 || _relinks.Count > 0;

            ReloadResources();
            RunNewGlobalInitializers();
        }

        /// <summary>Changed files are read again and the clients told: appearances that use them draw them anew</summary>
        private void ReloadResources() {
            var resources = reloader._resourceManager;
            foreach (var resource in _changedResources) {
                if (resource == resources.InterfaceFile)
                    _dm.HotReloadInterface();
                else if (resource.FilePath is { } path)
                    _dm.HotReloadResource(path);
            }
        }

        private List<TreeEntry> AddTypes() {
            var added = new List<TreeEntry>();
            // Parents first: a new type's parent may be new too
            foreach (var i in _newTypes.OrderBy(i => _typeMap[i])) {
                var parent = _tree.GetTreeEntry(Types[Types[i].Parent!.Value].Path);
                var type = _tree.HotReloadAddType(Types[i].Path, parent);
                if (type.Id != _typeMap[i])
                    throw new InvalidOperationException($"New type {type.Path} would not get id {_typeMap[i]}");
                added.Add(type);
            }

            if (added.Count > 0)
                _tree.HotReloadFinishTypes();
            return added;
        }

        private void AddGlobals() {
            if (_newGlobals.Count == 0)
                return;

            var globals = json.Globals!;
            var added = new List<(string, string?, int?)>();
            var values = new List<object?>();
            foreach (var g in _newGlobals) {
                int? initProc = null;
                if (globals.InitProcs != null && globals.InitProcs.TryGetValue(g, out var cInit))
                    initProc = _procMap[cInit];
                else if (_newGlobalInitProcs.TryGetValue(g, out var made))
                    initProc = made;

                globals.Globals.TryGetValue(g, out var value);
                string? canon = value is JsonElement e ? JsonValues.Canon(e, Types, Procs) : null;
                added.Add((globals.Names[g], canon, initProc));
                values.Add(value);
            }

            _dm.HotReloadAddGlobals(added, i => _tree.GetDreamValueFromJsonElement(RelocateElement(values[i])));
        }

        /// <summary>A json value of the new compile with the running world's type and proc ids</summary>
        private object? RelocateElement(object? value) {
            if (value is not JsonElement element)
                return value;
            var text = RelocateValueJson(element.GetRawText());
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }

        private int ApplyProcs() {
            foreach (var cid in _addedProcs)
                AddProcAt(_procMap[cid], _relocated[cid]!);
            foreach (var (id, procJson) in _extraProcs)
                AddProcAt(id, procJson);

            var replaced = new List<DreamProc>();
            foreach (var (old, procJson) in _swaps) {
                var proc = (DMProc)_tree.LoadProcJson(old.Id, procJson);
                proc.SuperProc = old.SuperProc;
                _tree.Procs[old.Id] = proc;
                old.ReplacedBy = proc;
                replaced.Add(old);
                result.Replaced.Add((old, proc));
            }

            foreach (var (proc, lines) in _lineMoves) {
                proc.SourceInfo.Clear();
                proc.SourceInfo.AddRange(lines);
            }

            // ..() of every proc (and of the old procs still running) goes to the newest code
            foreach (var proc in _tree.Procs.Concat(replaced)) {
                if (proc.SuperProc?.ReplacedBy != null)
                    proc.SuperProc = proc.SuperProc.Current;
            }

            return replaced.Count;
        }

        private void AddProcAt(int id, ProcDefinitionJson procJson) {
            if (_tree.Procs.Count != id)
                throw new InvalidOperationException($"New proc {procJson.Name} would not get id {id}");
            _tree.Procs.Add(_tree.LoadProcJson(id, procJson));
        }

        // Vars

        private Dictionary<DreamObjectDefinition, List<DreamObject>>? _objectsByDef;

        /// <summary>Every live object by its type, to keep old defaults in the objects that exist</summary>
        private List<DreamObject> ObjectsOf(DreamObjectDefinition def) {
            if (_objectsByDef == null) {
                _objectsByDef = new();
                foreach (var refType in new[] {
                             RefType.DreamObjectTurf, RefType.DreamObjectMovable, RefType.DreamObjectMob, RefType.DreamObjectArea,
                             RefType.DreamObjectClient, RefType.DreamObjectImage, RefType.DreamObjectDatum, RefType.DreamObjectFilter,
                             RefType.DreamObjectCallee, RefType.DreamObjectVector, RefType.DreamObjectSavefile
                         }) {
                    foreach (var obj in reloader._refManager.EnumerateType(refType)) {
                        if (obj.Deleted)
                            continue;
                        if (!_objectsByDef.TryGetValue(obj.ObjectDefinition, out var list))
                            _objectsByDef[obj.ObjectDefinition] = list = new();
                        list.Add(obj);
                    }
                }
            }

            return _objectsByDef.GetValueOrDefault(def) ?? new List<DreamObject>();
        }

        /// <summary>The type and its subtypes that get this type's value of the var in the new compile (they set none)</summary>
        private List<TreeEntry> Inheriting(TreeEntry type, string name) {
            var list = new List<TreeEntry> { type };
            var stack = new Stack<TreeEntry>();
            stack.Push(type);
            while (stack.Count > 0) {
                var at = stack.Pop();
                if (at.InheritingTypes == null)
                    continue;
                foreach (var childId in at.InheritingTypes) {
                    var child = _tree.Types[childId];
                    if (_cTypeIndex.TryGetValue(child.Path, out var c) && Types[c].Variables?.ContainsKey(name) == true)
                        continue;
                    list.Add(child);
                    stack.Push(child);
                }
            }

            return list;
        }

        private void ApplyVarEdits(List<TreeEntry> addedTypes) {
            var added = new HashSet<TreeEntry>(addedTypes);
            var allDefs = _tree.Types.Select(t => t.ObjectDefinition).ToList();
            foreach (var edit in _varEdits.OrderBy(e => e.Type.TreeIndex)) {
                var type = edit.Type;
                var name = edit.Name;
                switch (edit.Change) {
                    case VarChange.Const:
                        type.ObjectDefinition.HotReloadSetConst(name, Effective(edit.CType, _cConsts, t => t.ConstVariables).Contains(name));
                        continue;
                    case VarChange.Tmp:
                        type.ObjectDefinition.HotReloadSetTmp(name, Effective(edit.CType, _cTmps, t => t.TmpVariables).Contains(name));
                        continue;
                }

                if (edit.Change == VarChange.NewVar) {
                    var subtree = _tree.GetAllDescendants(type).Select(t => t.ObjectDefinition)
                        .Where(d => !d.HasVariable(name)).ToList();
                    DreamObjectDefinition.HotReloadDeclareVar(subtree, allDefs, name);
                }

                using var value = _tree.GetDreamValueFromJsonElement(RelocateElement(edit.Value));
                bool runtimeInit = Types[edit.CType].RuntimeInitVariables?.Contains(name) == true;
                bool appearanceVar = AtomManager.AppearanceVarNames.Contains(name) && type.ObjectDefinition.IsSubtypeOf(_tree.Atom);
                foreach (var target in Inheriting(type, name)) {
                    var def = target.ObjectDefinition;
                    // Objects that exist keep the default they were made with
                    if (edit.Change != VarChange.NewVar && !added.Contains(target) && !appearanceVar &&
                        def.TryGetDeclaredVarSlot(name, out var slot)) {
                        var old = def.GetSlotDefault(slot);
                        if (!SameValue(old, value)) {
                            foreach (var obj in ObjectsOf(def))
                                obj.HotReloadKeepDefault(slot, old);
                        }
                    }

                    def.SetVariableDefinition(name, value);
                    def.SetRuntimeInitVariable(name, runtimeInit);
                }
            }
        }

        private void FillNewTypes(List<TreeEntry> addedTypes) {
            foreach (var type in addedTypes) {
                var ct = Types[_cTypeIndex[type.Path]];
                var relocated = new DreamTypeJson {
                    Path = ct.Path,
                    Variables = ct.Variables?.ToDictionary(v => v.Key, v => RelocateElement(v.Value)!),
                    GlobalVariables = ct.GlobalVariables?.ToDictionary(v => v.Key, v => _globalMap[v.Value]),
                    ConstVariables = ct.ConstVariables,
                    TmpVariables = ct.TmpVariables,
                    RuntimeInitVariables = ct.RuntimeInitVariables
                };
                _tree.HotReloadLoadVariables(type, relocated);

                // As the json load: an atom with no name of its own up its chain is named after its type
                var def = type.ObjectDefinition;
                if (!def.IsSubtypeOf(_tree.Atom))
                    continue;
                int c = _cTypeIndex[type.Path];
                if (EffectiveDefault(c, "name") is not JsonElement { ValueKind: JsonValueKind.String })
                    def.SetVariableDefinition("name", new DreamValue(type.Name.Replace("_", " ")));
                if (EffectiveDefault(c, "text") is not JsonElement { ValueKind: JsonValueKind.String } &&
                    def.Variables["name"].TryGetValueAsString(out var name))
                    def.SetVariableDefinition("text", new DreamValue(string.IsNullOrEmpty(name) ? string.Empty : name[..1]));
            }
        }

        /// <summary>New statics of types that exist: the type and its subtypes find them by name</summary>
        private void AddStatics() {
            foreach (var g in _newGlobals) {
                var key = CGlobalKey(g);
                if (!key.StartsWith("T:") || TypeOfKey(key) is not { } path || !_tree.TryGetTreeEntry(path, out var type))
                    continue;
                var name = json.Globals!.Names[g];
                var targets = type == _tree.Root ? new[] { type } : _tree.GetAllDescendants(type);
                foreach (var target in targets)
                    target.ObjectDefinition.HotReloadAddStatic(name, _globalMap[g]);
            }
        }

        /// <summary>Each type's var initializer proc: its own, else its parent's; an own one calls its parent's first</summary>
        private void ApplyInitProcs(List<TreeEntry> addedTypes) {
            var own = new Dictionary<TreeEntry, DreamProc?>();
            foreach (var type in _tree.Types)
                own[type] = OwnInitProc(type);
            foreach (var type in addedTypes) {
                var ct = Types[_cTypeIndex[type.Path]];
                own[type] = ct.InitProc is { } c ? _tree.Procs[_procMap[c]] : null;
            }

            foreach (var (type, cInit) in _initChanges)
                own[type] = cInit is { } c ? _tree.Procs[_procMap[c]] : null;
            if (addedTypes.Count == 0 && _initChanges.Count == 0)
                return;

            foreach (var type in _tree.GetAllDescendants(_tree.Root)) {
                var def = type.ObjectDefinition;
                int? parentInit = type.ParentEntry?.ObjectDefinition.InitializationProc;
                if (own[type] is { } init) {
                    def.InitializationProc = init.Id;
                    init.SuperProc = parentInit is { } p ? _tree.Procs[p] : null;
                } else {
                    def.InitializationProc = parentInit;
                }
            }
        }

        /// <summary>Types whose definitions of a name changed get their list again, then ..() is linked down the tree</summary>
        private void Relink(List<TreeEntry> addedTypes) {
            if (_relinks.Count == 0)
                return;

            var names = new HashSet<string>();
            foreach (var group in _relinks) {
                names.Add(group.Name);
                var type = _tree.GetTreeEntry(group.TypePath);
                var def = type.ObjectDefinition;
                var old = reloader.LiveOwnChain(type, group.Name);
                var bottom = group.NativeBottom ? old.Take(1).ToList() : new List<DreamProc>();
                var natives = old.Skip(bottom.Count).Where(p => p is not DMProc).ToList();
                var chain = bottom.Concat(group.NewIds.Select(cid => _tree.Procs[_procMap[cid]])).Concat(natives).ToList();
                if (chain.Count == 0) {
                    def.HotReloadSetOwnProcs(group.Name, null, null);
                    continue;
                }

                for (int i = 1; i < chain.Count; i++)
                    chain[i].SuperProc = chain[i - 1];

                int? declaration = null;
                if (group.FirstIsDeclaration && (group.NewIds.Count > 0 || group.NativeBottom)) {
                    declaration = chain[0].Id;
                    chain[0].SuperProc = null;
                }

                int? lastOverride = chain.Count > 1 || declaration == null ? chain[^1].Id : null;
                def.HotReloadSetOwnProcs(group.Name, declaration, lastOverride);
            }

            DreamObjectDefinition.HotReloadProcsChanged();

            // The first own definition of each type that overrides takes what its parent has now
            foreach (var type in _tree.GetAllDescendants(_tree.Root)) {
                var def = type.ObjectDefinition;
                foreach (var name in names) {
                    var chain = reloader.LiveOwnChain(type, name);
                    if (chain.Count == 0)
                        continue;
                    bool declares = def.Procs.TryGetValue(name, out var declId) && declId == chain[0].Id;
                    if (declares)
                        continue;
                    DreamProc? super = null;
                    type.ParentEntry?.ObjectDefinition.TryGetProc(name, out super);
                    chain[0].SuperProc = super;
                }
            }
        }

        private void UpdateVerbs() {
            var verbSystem = reloader._entitySystemManager.TryGetEntitySystem<ServerVerbSystem>(out var system) ? system : null;
            bool changed = false;
            if (verbSystem != null) {
                foreach (var (old, _) in _swaps) {
                    var proc = old.Current;
                    if (proc.IsVerb) {
                        verbSystem.ReplaceVerb(old, proc);
                        changed = true;
                    }
                }

                foreach (var cid in _addedProcs) {
                    var proc = _tree.Procs[_procMap[cid]];
                    if (proc.IsVerb) {
                        verbSystem.RegisterVerb(proc);
                        changed = true;
                    }
                }
            }

            // Each type's verbs: its parent's, and the verbs the new compile gives it (as the json load does)
            var verbsOf = new Dictionary<TreeEntry, Dictionary<string, int>>();
            foreach (var type in _tree.GetAllDescendants(_tree.Root)) {
                var want = type.ParentEntry != null && verbsOf.TryGetValue(type.ParentEntry, out var parentVerbs)
                    ? new Dictionary<string, int>(parentVerbs)
                    : new Dictionary<string, int>();
                if (_cTypeIndex.TryGetValue(type.Path, out var c) && Types[c].Verbs is { } verbs) {
                    foreach (var name in verbs) {
                        if (type.ObjectDefinition.TryGetProc(name, out var verb))
                            want[name] = verb.Id;
                    }
                }

                verbsOf[type] = want;
                var def = type.ObjectDefinition;
                var have = def.Verbs ?? new Dictionary<string, int>();
                foreach (var (name, id) in want) {
                    if (!have.TryGetValue(name, out var haveId) || haveId != id) {
                        def.SetVerb(name, id);
                        changed = true;
                    }
                }

                foreach (var name in have.Keys.Where(n => !want.ContainsKey(n)).ToList()) {
                    def.HotReloadRemoveVerb(name);
                    changed = true;
                }
            }

            if (changed && verbSystem != null) {
                foreach (var client in _dm.Clients) {
                    if (client is DreamObjectClient dreamClient)
                        verbSystem.UpdateClientVerbs(dreamClient);
                }
            }
        }

        private void RunNewGlobalInitializers() {
            for (int i = 0; i < _newGlobals.Count; i++) {
                int id = _globalMap[_newGlobals[i]];
                if (_dm.GlobalInitProcs[id] == null)
                    continue;
                try {
                    _dm.GetGlobal(id).Dispose();
                } catch (Exception e) {
                    reloader._sawmill.Error($"Hot reload: the initializer of the new global {_dm.GlobalNames[id]} failed: {e.Message}");
                }
            }
        }
    }
}
