using System.Linq;
using DMCompiler.Bytecode;
using DMCompiler.DM;
using DMCompiler.Json;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.HotReload;

public sealed partial class HotReloader {
    private sealed partial class Plan {
        /// <summary>The initializer code of one global in the global init proc: [Start, End), ending with its assignment</summary>
        private sealed record Segment(int Global, int Start, int End, List<int> Globals) {
            public bool Shared => Globals.Count > 1;
            public string Key => string.Join(",", Globals.Order());
        }

        /// <summary>Procs made here (initializers of new globals), after the new compile's own new procs</summary>
        private readonly List<(int Id, ProcDefinitionJson Json)> _extraProcs = new();

        /// <summary>New global (new compile id) -> its initializer proc's id</summary>
        private readonly Dictionary<int, int> _newGlobalInitProcs = new();

        /// <summary>
        /// The global init proc is each initializer one after another, each ending in an assignment to its global.
        /// Split so, the running world's and the new compile's are compared per global: a changed initializer of a
        /// global that exists waits for a reboot, and a new global's initializer becomes a proc of its own.
        /// </summary>
        private void CompareGlobalInit() {
            var live = _tree.GlobalInitProc as DMProc;
            var cInit = json.GlobalInitProc;
            var liveSegments = new Dictionary<string, byte[]>();
            var liveGlobals = new HashSet<int>();
            if (live != null) {
                var code = reloader.Clean(live);
                foreach (var segment in Split(code) ?? new List<Segment>()) {
                    liveSegments[segment.Key] = Rebase(code, segment);
                    liveGlobals.UnionWith(segment.Globals);
                }
            }

            if (cInit == null)
                return;

            var relocated = Relocate(cInit, -1);
            if (relocated == null)
                return;

            var newCode = relocated.Bytecode!;
            var segments = Split(newCode);
            if (segments == null) {
                Problem("The global init code does not decode", HotReloadProblem.NeedsRebuild);
                return;
            }

            var liveCount = _dm.Globals.Length;
            var newGlobals = new Dictionary<int, int>();
            foreach (var g in _newGlobals)
                newGlobals[_globalMap[g]] = g;

            var seen = new HashSet<int>();
            foreach (var segment in segments) {
                var (file, line) = SourceAt(cInit, segment.Start);
                var name = segment.Global < liveCount ? _dm.GlobalNames[segment.Global] : json.Globals?.Names[newGlobals.GetValueOrDefault(segment.Global)];
                seen.UnionWith(segment.Globals);
                var bytes = Rebase(newCode, segment);
                // Constant initializers of several globals in one instruction: compared as one
                if (segment.Shared) {
                    if (!liveSegments.TryGetValue(segment.Key, out var sharedBytes) || !sharedBytes.AsSpan().SequenceEqual(bytes))
                        Problem($"The initializers of {name} and others changed: they run again after a world reboot",
                            HotReloadProblem.NeedsReboot, file, line);
                    continue;
                }

                if (segment.Global < liveCount) {
                    if (!liveSegments.TryGetValue(segment.Key, out var liveBytes) || !liveBytes.AsSpan().SequenceEqual(bytes))
                        Problem($"The initializer of global {name} changed: it runs again after a world reboot", HotReloadProblem.NeedsReboot, file, line);
                    continue;
                }

                if (!newGlobals.TryGetValue(segment.Global, out var cGlobal))
                    continue;

                var lines = new List<SourceInfoJson>();
                int? lastFile = null;
                int lastLine = 0;
                foreach (var info in relocated.SourceInfo) {
                    if (info.Offset <= segment.Start) {
                        lastFile = info.File ?? lastFile;
                        lastLine = info.Line;
                    } else if (info.Offset < segment.End) {
                        if (lines.Count == 0)
                            lines.Add(new SourceInfoJson { Offset = 0, File = lastFile, Line = lastLine });
                        lines.Add(new SourceInfoJson { Offset = info.Offset - segment.Start, File = info.File, Line = info.Line });
                    }
                }

                if (lines.Count == 0)
                    lines.Add(new SourceInfoJson { Offset = 0, File = lastFile, Line = lastLine });

                int id = _nextProc++;
                _extraProcs.Add((id, new ProcDefinitionJson {
                    OwningTypeId = _tree.Root.Id,
                    Name = $"<init of {name}>",
                    MaxVariableId = relocated.MaxVariableId,
                    MaxStackSize = relocated.MaxStackSize,
                    SourceInfo = lines,
                    Bytecode = bytes
                }));
                _newGlobalInitProcs[cGlobal] = id;
            }

            foreach (var g in liveGlobals) {
                if (!seen.Contains(g) && _globalMapped.Contains(g))
                    Problem($"The initializer of global {_dm.GlobalNames[g]} was removed: it takes its new start after a world reboot");
            }
        }

        private (string File, int Line) SourceAt(ProcDefinitionJson proc, int offset) {
            string file = string.Empty;
            int line = 0;
            foreach (var info in proc.SourceInfo) {
                if (info.Offset > offset)
                    break;
                if (info.File is { } f && f < json.Strings.Count)
                    file = json.Strings[f];
                line = info.Line;
            }

            return (file, line);
        }

        /// <summary>The segment's bytes with jump targets counted from its start</summary>
        private static byte[] Rebase(byte[] code, Segment segment) {
            var bytes = code.AsSpan(segment.Start, segment.End - segment.Start).ToArray();
            BytecodeWalker.Walk(bytes, (kind, id) => kind == IdKind.Label ? id - segment.Start : id);
            return bytes;
        }

        private static List<Segment>? Split(byte[] code) {
            var instructions = BytecodeWalker.Instructions(code);
            if (instructions == null)
                return null;

            var segments = new List<Segment>();
            int start = 0;
            for (int i = 0; i < instructions.Count; i++) {
                var (at, end, opcode) = instructions[i];
                var globals = new List<int>();
                if (opcode is DreamProcOpcode.Assign or DreamProcOpcode.AssignNoPush or DreamProcOpcode.PushFloatAssign or
                    DreamProcOpcode.NPushFloatAssign) {
                    BytecodeWalker.Step(code, at, (kind, id) => {
                        if (kind == IdKind.Global)
                            globals.Add(id);
                        return id;
                    });
                }

                if (globals.Count == 0)
                    continue;

                if (i + 1 < instructions.Count && instructions[i + 1].Opcode == DreamProcOpcode.Pop)
                    end = instructions[++i].End;
                segments.Add(new Segment(globals[0], start, end, globals));
                start = end;
            }

            return segments;
        }
    }
}
