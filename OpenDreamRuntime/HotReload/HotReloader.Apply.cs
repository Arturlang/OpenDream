using System.Linq;
using DMCompiler.DM;
using DMCompiler.Json;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.HotReload;

public sealed partial class HotReloader {
    private sealed partial class Plan {
        /// <summary>
        /// The fixed order: strings, new procs, swapped procs, moved lines, ..() links, type proc lists, global
        /// procs, verbs, caches. Nothing in it runs DM code, so no call sees half of it.
        /// </summary>
        public void Apply() {
            if (_tree.Procs.Count != _firstNewProc)
                throw new InvalidOperationException("The proc table changed between the plan and the apply");

            _tree.Strings.AddRange(_newStrings);

            foreach (var cid in _addedProcs) {
                var proc = _tree.LoadProcJson(_procMap[cid], _relocated[cid]!);
                if (_tree.Procs.Count != proc.Id)
                    throw new InvalidOperationException($"New proc {proc} would not get id {proc.Id}");
                _tree.Procs.Add(proc);
            }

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

            if (_tree.GlobalInitProc?.SuperProc?.ReplacedBy != null)
                _tree.GlobalInitProc.SuperProc = _tree.GlobalInitProc.SuperProc.Current;

            Relink();
            if (_globalProcIds != null)
                _tree.HotReloadSetGlobalProcIds(_globalProcIds);

            DreamObjectDefinition.HotReloadProcsChanged();
            UpdateVerbs();
            foreach (var type in _tree.Types)
                type.ObjectDefinition.HotReloadReset();
            reloader._atomManager.HotReloadClearCaches();
            _dm.HotReloadRefreshProcs();

            result.CodeChanged = _swaps.Count > 0 || _lineMoves.Count > 0 || _addedProcs.Count > 0 || _relinks.Count > 0;
        }

        /// <summary>Types whose definitions of a name changed get their list again, then ..() is linked down the tree</summary>
        private void Relink() {
            if (_relinks.Count == 0)
                return;

            var names = new HashSet<string>();
            foreach (var group in _relinks) {
                names.Add(group.Name);
                var def = group.Type.ObjectDefinition;
                var natives = reloader.LiveOwnChain(group.Type, group.Name).Where(p => p is not DMProc).ToList();
                var chain = group.NewIds.Select(cid => _tree.Procs[_procMap[cid]]).Concat(natives).ToList();
                if (chain.Count == 0) {
                    def.HotReloadSetOwnProcs(group.Name, null, null);
                    continue;
                }

                for (int i = 1; i < chain.Count; i++)
                    chain[i].SuperProc = chain[i - 1];

                int? declaration = null;
                if (group.FirstIsDeclaration && group.NewIds.Count > 0) {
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
            var cTypes = new Dictionary<string, DreamTypeJson>(Types.Length);
            foreach (var t in Types)
                cTypes[t.Path] = t;

            var verbsOf = new Dictionary<TreeEntry, Dictionary<string, int>>();
            foreach (var type in _tree.GetAllDescendants(_tree.Root)) {
                var want = type.ParentEntry != null && verbsOf.TryGetValue(type.ParentEntry, out var parentVerbs)
                    ? new Dictionary<string, int>(parentVerbs)
                    : new Dictionary<string, int>();
                if (cTypes.TryGetValue(type.Path, out var cType) && cType.Verbs != null) {
                    foreach (var name in cType.Verbs) {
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
    }
}
