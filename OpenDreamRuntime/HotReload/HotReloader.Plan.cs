using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DMCompiler.DM;
using DMCompiler.Json;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.HotReload;

public sealed partial class HotReloader {
    /// <summary>One hot reload: the new compile matched against the running world, and what changes</summary>
    private sealed partial class Plan(HotReloader reloader, DreamCompiledJson json, HotReloadResult result, string root) {
        private readonly DreamObjectTree _tree = reloader._objectTree;
        private readonly DreamManager _dm = reloader._dreamManager;
        private DreamTypeJson[] Types => json.Types;
        private ProcDefinitionJson[] Procs => json.Procs;

        // New compile id -> running world id. New things get the ids they will have once appended.
        private int[] _typeMap = default!;
        private int[] _procMap = default!;
        private int[] _globalMap = default!;
        private int[] _stringMap = default!;
        private DMProc?[] _procLive = default!;
        private bool[] _procNative = default!;
        private string?[] _procKey = default!;
        private ProcDefinitionJson?[] _relocated = default!;

        private Dictionary<string, int> _liveStrings = default!;
        private readonly List<string> _newStrings = new();
        private int _nextProc;
        private int _firstNewProc;

        private readonly List<(DMProc Old, ProcDefinitionJson Json)> _swaps = new();
        private readonly List<(DMProc Proc, List<SourceInfoJson> Lines)> _lineMoves = new();
        private readonly List<int> _addedProcs = new(); // new compile ids, in the order of their new ids
        private readonly List<Group> _relinks = new();
        private Dictionary<string, int>? _globalProcIds;
        private readonly HashSet<int> _globalVarInitProcs = new(); // new compile ids

        /// <summary>A type's definitions of one proc name whose list changed: added, removed or turned into an override</summary>
        private sealed record Group(string TypePath, string Name, List<int> NewIds, bool FirstIsDeclaration, bool NativeBottom = false);

        public void Build() {
            MapTypes();
            _procMap = Enumerable.Repeat(-1, Procs.Length).ToArray();
            _procLive = new DMProc?[Procs.Length];
            _procNative = new bool[Procs.Length];
            _procKey = new string?[Procs.Length];
            _relocated = new ProcDefinitionJson?[Procs.Length];
            _nextProc = _firstNewProc = _tree.Procs.Count;

            PairTypeProcs();
            PairGlobalProcs();
            PairInitProcs();
            MapGlobals();
            PairGlobalVarInitProcs();
            for (int i = 0; i < Procs.Length; i++) {
                if (_procMap[i] == -1) {
                    reloader._sawmill.Debug($"Hot reload: {CPath(i)} has no place: added");
                    AddProc(i);
                }
            }

            MapStrings();
            CompareProcs();
            CompareGlobalInit();
            CompareVars();
            CompareGlobals();
            CompareResources();
        }

        // Resources and the interface: files written since they were read

        private List<Resources.DreamResource> _changedResources = new();

        private void CompareResources() {
            var resources = reloader._resourceManager;
            var liveInterface = resources.InterfaceFile?.ResourcePath;
            var newInterface = string.IsNullOrEmpty(json.Interface) ? null : json.Interface;
            if (!string.Equals(JsonValues.NormalizeResource(liveInterface), JsonValues.NormalizeResource(newInterface), StringComparison.OrdinalIgnoreCase))
                Problem($"The interface file is another one now ({newInterface}): it comes in after a world reboot", HotReloadProblem.NeedsReboot, newInterface ?? string.Empty);

            _changedResources = resources.HotReloadChangedResources();
            foreach (var resource in _changedResources)
                result.Count(resource == resources.InterfaceFile ? "interface" : "resources");
        }

        private void Problem(string message, string needs = HotReloadProblem.NeedsReboot, string file = "", int line = 0) {
            result.Problems.Add(new HotReloadProblem {
                File = file.Length == 0 ? string.Empty : Path.GetFullPath(Path.Combine(root, file)),
                Line = line,
                Message = message,
                Needs = needs
            });
        }

        private void ProcProblem(int cid, string message, string needs = HotReloadProblem.NeedsReboot) {
            var (file, line) = CSource(Procs[cid].SourceInfo);
            Problem(message, needs, file, line);
        }

        private (string File, int Line) CSource(List<SourceInfoJson> info) {
            foreach (var entry in info) {
                if (entry.File is { } file && file >= 0 && file < json.Strings.Count)
                    return (json.Strings[file], entry.Line);
            }

            return (string.Empty, 0);
        }

        private string CFile(int cid) => CSource(Procs[cid].SourceInfo).File;

        private string CPath(int cid) => JsonValues.ProcPath(Procs[cid], Types);

        // Types

        private readonly List<int> _newTypes = new();

        private void MapTypes() {
            _typeMap = new int[Types.Length];
            int next = _tree.Types.Length;
            for (int i = 0; i < Types.Length; i++) {
                if (_tree.TryGetTreeEntry(Types[i].Path, out var type)) {
                    _typeMap[i] = type.Id;
                    var parentPath = Types[i].Parent is { } parent ? Types[parent].Path : null;
                    if (type.ParentEntry?.Path != parentPath)
                        TypeParentChanged(i, type, parentPath);
                } else {
                    _typeMap[i] = next++;
                    _newTypes.Add(i);
                }
            }

            NewTypes();
        }

        // Procs

        private void PairTypeProcs() {
            for (int i = 0; i < Types.Length; i++) {
                var cGroups = new Dictionary<string, List<int>>();
                if (Types[i].Procs is { } lists) {
                    foreach (var list in lists) {
                        if (list.Count > 0)
                            cGroups[Procs[list[0]].Name] = list;
                    }
                }

                if (!_tree.TryGetTreeEntry(Types[i].Path, out var type)) {
                    foreach (var (name, list) in cGroups) {
                        for (int k = 0; k < list.Count; k++) {
                            _procKey[list[k]] = $"{Types[i].Path}|{name}|{k}";
                            AddProc(list[k]);
                        }

                        _relinks.Add(new Group(Types[i].Path, name, list, (Procs[list[0]].Attributes & ProcAttributes.IsOverride) == 0));
                    }

                    continue;
                }

                var names = new HashSet<string>(cGroups.Keys);
                names.UnionWith(reloader.LiveOwnProcNames(type));
                foreach (var name in names)
                    PairGroup(type, name, cGroups.GetValueOrDefault(name) ?? new List<int>());
            }
        }

        private void PairGroup(TreeEntry type, string name, List<int> cIds) {
            var live = reloader.LiveOwnProcs(type, name);
            for (int k = 0; k < cIds.Count; k++)
                _procKey[cIds[k]] = $"{type.Path}|{name}|{k}";

            // A native that took the place of the type's DM declaration stands for the new compile's declaration
            bool nativeBottom = false;
            var chain = reloader.LiveOwnChain(type, name);
            if (chain.Count > 0 && chain[0] is not DMProc && live.Count > 0 && cIds.Count > 0 &&
                (Procs[cIds[0]].Attributes & ProcAttributes.IsOverride) == 0) {
                _procMap[cIds[0]] = chain[0].Id;
                _procNative[cIds[0]] = true;
                cIds = cIds.Skip(1).ToList();
                nativeBottom = true;
            }

            // A native put in place of the DM stub: the stub's code never runs
            if (live.Count == 0 && cIds.Count > 0 && reloader.LiveOwnChain(type, name) is { Count: > 0 } natives) {
                foreach (var cid in cIds) {
                    _procMap[cid] = natives[^1].Id;
                    _procNative[cid] = true;
                }

                return;
            }

            var liveFor = Align(live, cIds);
            if (liveFor == null) {
                ProcProblem(cIds[0], $"The order of the definitions of {type.Path}/{name}() changed: a fresh start would run them in another order");
                liveFor = new int[cIds.Count];
                Array.Fill(liveFor, -1);
            }

            var paired = new HashSet<int>();
            for (int k = 0; k < cIds.Count; k++) {
                if (liveFor[k] >= 0) {
                    paired.Add(liveFor[k]);
                    _procMap[cIds[k]] = live[liveFor[k]].Id;
                    _procLive[cIds[k]] = live[liveFor[k]];
                } else {
                    AddProc(cIds[k]);
                }
            }

            int removed = live.Count - paired.Count;
            bool liveDeclares = live.Count > 0 && type.ObjectDefinition.Procs.TryGetValue(name, out var declId) && declId == live[0].Id;
            bool cDeclares = cIds.Count > 0 && (Procs[cIds[0]].Attributes & ProcAttributes.IsOverride) == 0;
            bool added = paired.Count < cIds.Count;
            bool declarationChanged = !nativeBottom && cIds.Count > 0 && live.Count > 0 && cDeclares != liveDeclares;
            if (added || removed > 0 || declarationChanged) {
                _relinks.Add(new Group(type.Path, name, cIds, nativeBottom || cDeclares, nativeBottom));
                result.Count("procsRemoved", removed);
            }
        }

        /// <summary>
        /// Which running proc each new definition is (index into live, -1 for a new one). Definitions are matched
        /// within their file by order and closest line. Null when the order of the matched ones changed.
        /// </summary>
        private int[]? Align(List<DMProc> live, List<int> cIds) {
            var result = new int[cIds.Count];
            Array.Fill(result, -1);
            if (live.Count == cIds.Count) {
                for (int k = 0; k < cIds.Count; k++)
                    result[k] = k;
            } else {
                var liveFiles = live.Select(reloader.LiveFile).ToList();
                var cFiles = cIds.Select(CFile).ToList();
                foreach (var file in cFiles.Distinct()) {
                    var l = Enumerable.Range(0, live.Count).Where(i => liveFiles[i] == file).ToList();
                    var c = Enumerable.Range(0, cIds.Count).Where(i => cFiles[i] == file).ToList();
                    foreach (var (ci, li) in MatchByLine(l.Select(i => FirstLine(live[i].SourceInfo)).ToList(),
                                 c.Select(i => FirstLine(Procs[cIds[i]].SourceInfo)).ToList()))
                        result[c[ci]] = l[li];
                }
            }

            // Matched definitions keep their order, and the files theirs
            int last = -1;
            foreach (var li in result) {
                if (li < 0)
                    continue;
                if (li < last)
                    return null;
                last = li;
            }

            return result;
        }

        /// <summary>Pairs two ordered lists of lines keeping their order, as many pairs as can be, least line distance</summary>
        private static List<(int C, int L)> MatchByLine(List<int> liveLines, List<int> cLines) {
            int a = liveLines.Count, b = cLines.Count, pairs = Math.Min(a, b);
            // cost[i, j]: best cost with i live and j new lines looked at, all of the shorter side matched so far
            var cost = new long[a + 1, b + 1];
            for (int i = 0; i <= a; i++) {
                for (int j = 0; j <= b; j++) {
                    if (i == 0 || j == 0) {
                        cost[i, j] = (a <= b ? i : j) == 0 ? 0 : long.MaxValue / 2;
                        continue;
                    }

                    long match = cost[i - 1, j - 1] + Math.Abs(liveLines[i - 1] - cLines[j - 1]);
                    long skip = a <= b ? cost[i, j - 1] : cost[i - 1, j];
                    cost[i, j] = Math.Min(match, skip);
                }
            }

            var matched = new List<(int, int)>();
            int x = a, y = b;
            while (x > 0 && y > 0 && matched.Count < pairs) {
                long match = cost[x - 1, y - 1] + Math.Abs(liveLines[x - 1] - cLines[y - 1]);
                if (cost[x, y] == match) {
                    matched.Add((y - 1, x - 1));
                    x--;
                    y--;
                } else if (a <= b) {
                    y--;
                } else {
                    x--;
                }
            }

            matched.Reverse();
            return matched;
        }

        private void AddProc(int cid) {
            if (_procMap[cid] != -1)
                return;

            _procMap[cid] = _nextProc++;
            _addedProcs.Add(cid);

            result.Count("procsAdded");
        }

        private void PairGlobalProcs() {
            var cIds = new Dictionary<string, int>();
            foreach (var id in json.GlobalProcs ?? Array.Empty<int>())
                cIds[Procs[id].Name] = id;

            var liveIds = _tree.GlobalProcIds;
            var names = new HashSet<string>(cIds.Keys);
            names.UnionWith(liveIds.Keys);
            foreach (var name in names) {
                bool inC = cIds.TryGetValue(name, out var cid);
                bool inLive = liveIds.TryGetValue(name, out var liveId);
                if (inC)
                    _procKey[cid] = $"/|{name}|0";

                if (inC && inLive) {
                    _procMap[cid] = liveId;
                    if (_tree.Procs[liveId] is DMProc dm)
                        _procLive[cid] = dm;
                    else
                        _procNative[cid] = true;
                } else if (inC) {
                    AddProc(cid);
                    _globalProcIds ??= new Dictionary<string, int>(liveIds);
                    _globalProcIds[name] = _procMap[cid];
                } else if (_tree.Procs[liveId] is DMProc) {
                    _globalProcIds ??= new Dictionary<string, int>(liveIds);
                    _globalProcIds.Remove(name);
                    result.Count("procsRemoved");
                }
            }
        }

        private void PairInitProcs() {
            for (int i = 0; i < Types.Length; i++) {
                int? cInit = Types[i].InitProc;
                if (cInit is { } c)
                    _procKey[c] = $"{Types[i].Path}|<init>|0";
                if (!_tree.TryGetTreeEntry(Types[i].Path, out var type))
                    continue;

                var liveInit = OwnInitProc(type);
                if (cInit is { } cid && liveInit != null) {
                    _procMap[cid] = liveInit.Id;
                    _procLive[cid] = liveInit;
                } else if (cInit != null || liveInit != null) {
                    InitProcAddedOrRemoved(i, type, cInit, liveInit);
                }
            }
        }

        private DMProc? OwnInitProc(TreeEntry type) {
            if (type.ObjectDefinition.InitializationProc is { } id && _tree.Procs[id] is DMProc dm && dm.OwningType == type)
                return dm;
            return null;
        }

        // Strings

        private void MapStrings() {
            var strings = _tree.Strings;
            _liveStrings = new Dictionary<string, int>(strings.Count);
            for (int i = 0; i < strings.Count; i++)
                _liveStrings.TryAdd(strings[i], i);

            _stringMap = new int[json.Strings.Count];
            for (int i = 0; i < json.Strings.Count; i++)
                _stringMap[i] = LiveString(json.Strings[i]);
        }

        private int LiveString(string text) {
            if (_liveStrings.TryGetValue(text, out var id))
                return id;

            id = _tree.Strings.Count + _newStrings.Count;
            _newStrings.Add(text);
            _liveStrings.Add(text, id);
            return id;
        }

        private int MapId(IdKind kind, int id) {
            return kind switch {
                IdKind.String => _stringMap[id],
                IdKind.Type => _typeMap[id],
                IdKind.Proc => _procMap[id],
                IdKind.Global => _globalMap[id],
                IdKind.ModifiedTypeJson => LiveString(RelocateValueJson(json.Strings[id])),
                _ => id
            };
        }

        /// <summary>A json value with the new compile's type and proc ids, written with the running world's</summary>
        private string RelocateValueJson(string text) {
            var node = JsonNode.Parse(text);
            return node != null && RelocateNode(node) ? node.ToJsonString() : text;
        }

        private bool RelocateNode(JsonNode node) {
            bool changed = false;
            if (node is JsonObject obj) {
                if (obj["type"] is JsonValue typeValue && typeValue.TryGetValue(out int kind) && obj["value"] is JsonValue idValue &&
                    idValue.TryGetValue(out int id) && kind is (int)JsonVariableType.Type or (int)JsonVariableType.Proc) {
                    int mapped = kind == (int)JsonVariableType.Type ? _typeMap[id] : _procMap[id];
                    if (mapped != id) {
                        obj["value"] = mapped;
                        changed = true;
                    }
                }

                foreach (var (_, child) in obj.ToList()) {
                    if (child != null)
                        changed |= RelocateNode(child);
                }
            } else if (node is JsonArray array) {
                foreach (var child in array) {
                    if (child != null)
                        changed |= RelocateNode(child);
                }
            }

            return changed;
        }

        private ProcDefinitionJson? Relocate(ProcDefinitionJson proc, int cid) {
            var code = proc.Bytecode is { } bytes ? (byte[])bytes.Clone() : Array.Empty<byte>();
            if (!BytecodeWalker.Walk(code, MapId)) {
                if (cid >= 0)
                    ProcProblem(cid, $"The code of {CPath(cid)} does not decode", HotReloadProblem.NeedsRebuild);
                else
                    Problem("The global init code does not decode", HotReloadProblem.NeedsRebuild);
                return null;
            }

            var lines = new List<SourceInfoJson>(proc.SourceInfo.Count);
            foreach (var info in proc.SourceInfo) {
                lines.Add(new SourceInfoJson {
                    Offset = info.Offset,
                    File = info.File is { } file ? _stringMap[file] : null,
                    Line = info.Line
                });
            }

            return new ProcDefinitionJson {
                OwningTypeId = _typeMap[proc.OwningTypeId],
                Name = proc.Name,
                Attributes = proc.Attributes,
                MaxVariableId = proc.MaxVariableId,
                MaxStackSize = proc.MaxStackSize,
                Arguments = proc.Arguments,
                Locals = proc.Locals,
                SourceInfo = lines,
                Bytecode = code,
                IsVerb = proc.IsVerb,
                VerbSrc = proc.VerbSrc,
                VerbSrcRange = proc.VerbSrcRange,
                VerbName = proc.VerbName,
                VerbCategory = proc.VerbCategory,
                VerbDesc = proc.VerbDesc,
                Invisibility = proc.Invisibility
            };
        }

        private void CompareProcs() {
            for (int cid = 0; cid < Procs.Length; cid++) {
                if (_procNative[cid])
                    continue;

                var relocated = Relocate(Procs[cid], cid);
                if (relocated == null)
                    continue;

                _relocated[cid] = relocated;
                if (_procLive[cid] is not { } live)
                    continue;

                if (!SameCode(live, relocated)) {
                    if (_globalVarInitProcs.Contains(cid)) {
                        ProcProblem(cid, "The initializer of an existing global or static var changed: it runs again after a world reboot");
                        continue;
                    }

                    _swaps.Add((live, relocated));
                    result.Count("procs");
                    if (live.IsVerb || relocated.IsVerb)
                        result.Count("verbs");
                } else if (!SameLines(live.SourceInfo, relocated.SourceInfo)) {
                    _lineMoves.Add((live, relocated.SourceInfo));
                    result.Count("lines");
                }
            }
        }

        private bool SameCode(DMProc live, ProcDefinitionJson c) {
            if (!reloader.Clean(live).AsSpan().SequenceEqual(c.Bytecode))
                return false;
            if (live.Attributes != c.Attributes || live.IsVerb != c.IsVerb || live.VerbSrc != c.VerbSrc ||
                live.VerbSrcRange != c.VerbSrcRange ||
                live.VerbDesc != c.VerbDesc || live.Invisibility != c.Invisibility)
                return false;
            if (live.VerbName != (c.VerbName ?? c.Name.Replace('_', ' ')))
                return false;

            string? category = string.Empty;
            if (c.VerbCategory is { } cat)
                category = cat == string.Empty ? null : cat;
            if (live.VerbCategory != category)
                return false;
            if (live.LocalCount != c.MaxVariableId || live.MaxStackSize != c.MaxStackSize)
                return false;

            var args = c.Arguments ?? new List<ProcArgumentJson>();
            int liveArgs = live.ArgumentNames?.Count ?? 0;
            if (liveArgs != args.Count)
                return false;
            for (int i = 0; i < args.Count; i++) {
                if (live.ArgumentNames![i] != args[i].Name)
                    return false;
                if (live.ArgumentTypes != null && (DMValueType)live.ArgumentTypes[i] != args[i].Type)
                    return false;
                if ((live.ArgumentsExcludingUsr?[i] ?? false) != args[i].ExcludesUsr)
                    return false;
                if ((live.ArgumentsIn?[i] ?? VerbArgumentIn.Anything) != args[i].In)
                    return false;
                if (live.ArgumentRanges?[i] != args[i].Range)
                    return false;
                if ((live.ArgumentsNotMenuTarget?[i] ?? false) != args[i].NotMenuTarget)
                    return false;
            }

            var locals = c.Locals ?? new List<LocalVariableJson>();
            if (live.LocalNames.Count != locals.Count)
                return false;
            for (int i = 0; i < locals.Count; i++) {
                var a = live.LocalNames[i];
                var b = locals[i];
                if (a.Offset != b.Offset || a.Remove != b.Remove || a.Add != b.Add)
                    return false;
            }

            return true;
        }

        private static bool SameLines(List<SourceInfoJson> a, List<SourceInfoJson> b) {
            if (a.Count != b.Count)
                return false;
            for (int i = 0; i < a.Count; i++) {
                if (a[i].Offset != b[i].Offset || a[i].File != b[i].File || a[i].Line != b[i].Line)
                    return false;
            }

            return true;
        }
    }
}
