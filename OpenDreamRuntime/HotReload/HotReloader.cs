using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using DMCompiler.Bytecode;
using DMCompiler.DM;
using DMCompiler.Json;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.HotReload;

/// <summary>
/// Hot reload: a running world takes a new compile of its code. The new json is compared with what is loaded
/// (the plan), the whole plan is checked, and it is applied at once or not at all.
///
/// The new compile numbers its strings, types, procs and globals in its own way, and the running world has its
/// own numbers (natives come after the json's procs, Byondapi adds strings). Each table is matched by name (a
/// type by path, a proc by its type, name and place among the type's definitions of that name, a global by its
/// owner and name), and the code of each new or changed proc is relocated: every id operand is rewritten to
/// the running world's number. New strings, procs and globals are appended; nothing that runs is renumbered.
/// A changed proc becomes a new proc object in the same slot, so calls that run keep the old code.
/// </summary>
public sealed partial class HotReloader {
    [Dependency] private DreamManager _dreamManager = default!;
    [Dependency] private DreamObjectTree _objectTree = default!;
    [Dependency] private AtomManager _atomManager = default!;
    [Dependency] private IEntitySystemManager _entitySystemManager = default!;
    [Dependency] private DreamRefManager _refManager = default!;
    [Dependency] private Resources.DreamResourceManager _resourceManager = default!;

    /// <summary>The code of a proc without the debugger's breakpoint opcodes</summary>
    public Func<DMProc, byte[]>? CleanBytecode;

    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.hotreload");

    public HotReloader() {
        IoCManager.InjectDependencies(this);
    }

    /// <summary>Reads a compiled json. Touches no world state, so it can run off the game thread.</summary>
    public static DreamCompiledJson? ReadJson(string path, out string error) {
        if (!File.Exists(path)) {
            error = $"The compiled json {path} was not found";
            return null;
        }

        try {
            using var stream = File.OpenRead(path);
            var json = JsonSerializer.Deserialize<DreamCompiledJson>(stream);
            error = json == null ? $"The compiled json {path} holds null" : string.Empty;
            return json;
        } catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) {
            error = $"The compiled json {path} could not be read: {e.Message}";
            return null;
        }
    }

    public HotReloadResult Reload(string path) {
        var watch = Stopwatch.StartNew();
        var json = ReadJson(path, out var error);
        if (json == null)
            throw new IOException(error);

        return Reload(path, json, watch.ElapsedMilliseconds);
    }

    /// <summary>Plans, checks and applies a new compile. Runs on the game thread, between ticks or at a stop.</summary>
    public HotReloadResult Reload(string path, DreamCompiledJson json, long readMs) {
        var result = new HotReloadResult();
        result.Ms["read"] = readMs;
        path = Path.GetFullPath(path);
        var loaded = _dreamManager.JsonPath;
        result.NextBoot = loaded;

        var runtimeHash = OpcodeVerifier.GetOpcodesHash();
        if (json.Metadata?.Version != runtimeHash) {
            result.Problems.Add(new HotReloadProblem {
                File = path,
                Message = $"The json was made by another DMCompiler (opcode hash {json.Metadata?.Version ?? "none"}, this server {runtimeHash}): " +
                          "compile with the DMCompiler of this OpenDream build",
                Needs = HotReloadProblem.NeedsRebuild
            });
            return result;
        }

        if (loaded == null || !string.Equals(Path.GetDirectoryName(loaded), Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase)) {
            result.Problems.Add(new HotReloadProblem {
                File = path,
                Message = $"The json must be in the folder of the running json ({loaded}): resource paths are relative to it",
                Needs = HotReloadProblem.NeedsRebuild
            });
            return result;
        }

        var watch = Stopwatch.StartNew();
        var plan = new Plan(this, json, result, Path.GetDirectoryName(loaded)!);
        bool planned = false;
        try {
            plan.Build();
            planned = true;
        } catch (Exception e) {
            _sawmill.Error($"Hot reload plan failed: {e}");
            result.Problems.Add(new HotReloadProblem {
                File = path,
                Message = $"Hot reload could not compare the new compile with the running world: {e.Message}",
                Needs = HotReloadProblem.NeedsReboot
            });
        }

        result.Ms["plan"] = watch.ElapsedMilliseconds;
        if (planned && result.Problems.Count == 0) {
            watch.Restart();
            plan.Apply();
            result.Applied = true;
            result.Ms["apply"] = watch.ElapsedMilliseconds;
        }

        if (!string.Equals(path, loaded, StringComparison.OrdinalIgnoreCase))
            PromoteForNextBoot(path, loaded, result);
        if (!result.Applied)
            result.Counts.Keys.ToList().ForEach(k => result.Counts[k] = 0);

        _sawmill.Info($"Hot reload of {path}: applied {result.Applied}, " +
                      string.Join(", ", result.Counts.Where(c => c.Value != 0).Select(c => $"{c.Key} {c.Value}")) +
                      $", {result.Problems.Count} problems; read {readMs} ms, plan {result.Ms["plan"]} ms" +
                      (result.Applied ? $", apply {result.Ms["apply"]} ms" : string.Empty));
        foreach (var problem in result.Problems)
            _sawmill.Info($"Hot reload problem: {problem}");
        return result;
    }

    /// <summary>The next world start (world.Reboot() under the host, or the debugger's launch) reads the new json</summary>
    private void PromoteForNextBoot(string path, string loaded, HotReloadResult result) {
        var temp = Path.Combine(Path.GetDirectoryName(loaded)!, $".{Path.GetFileName(loaded)}.{Environment.ProcessId}.tmp");
        try {
            File.Copy(path, temp, true);
            File.Move(temp, loaded, true);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            _sawmill.Error($"Hot reload: could not write {loaded} for the next world start: {e.Message}");
            result.Problems.Add(new HotReloadProblem {
                File = loaded,
                Message = $"The json for the next world start could not be written: {e.Message}",
                Needs = HotReloadProblem.NeedsRebuild
            });
            File.Delete(temp);
        }
    }

    // Helpers on the running world

    /// <summary>The DM procs a type itself defines with a name, first to last (natives left out)</summary>
    private List<DMProc> LiveOwnProcs(TreeEntry type, string name) {
        var list = new List<DMProc>();
        foreach (var proc in LiveOwnChain(type, name)) {
            if (proc is DMProc dm)
                list.Add(dm);
        }

        return list;
    }

    /// <summary>Every proc a type itself defines with a name, natives too, first to last</summary>
    private List<DreamProc> LiveOwnChain(TreeEntry type, string name) {
        var def = type.ObjectDefinition;
        var procs = _objectTree.Procs;
        DreamProc? top = null;
        if (def.OverridingProcs.TryGetValue(name, out var id) && procs[id].OwningType == type)
            top = procs[id];
        else if (def.Procs.TryGetValue(name, out id) && procs[id].OwningType == type)
            top = procs[id];

        var chain = new List<DreamProc>();
        while (top != null && top.OwningType == type) {
            chain.Add(top);
            top = top.SuperProc;
        }

        chain.Reverse();
        return chain;
    }

    private IEnumerable<string> LiveOwnProcNames(TreeEntry type) {
        var def = type.ObjectDefinition;
        var procs = _objectTree.Procs;
        var names = new HashSet<string>();
        foreach (var (name, id) in def.Procs) {
            if (procs[id].OwningType == type)
                names.Add(name);
        }

        foreach (var (name, id) in def.OverridingProcs) {
            if (procs[id].OwningType == type)
                names.Add(name);
        }

        return names;
    }

    private byte[] Clean(DMProc proc) => CleanBytecode?.Invoke(proc) ?? proc.Bytecode;

    private string LiveFile(DMProc proc) {
        foreach (var info in proc.SourceInfo) {
            if (info.File is { } file && file >= 0 && file < _objectTree.Strings.Count)
                return _objectTree.Strings[file];
        }

        return string.Empty;
    }

    private static int FirstLine(List<SourceInfoJson> info) => info.Count > 0 ? info[0].Line : 0;
}
