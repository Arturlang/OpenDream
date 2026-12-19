using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DMCompiler.Json;
using OpenDreamRuntime.HotReload;
using OpenDreamRuntime.Procs.DebugAdapter.Protocol;
using OpenDreamShared;
using Robust.Server.Player;

namespace OpenDreamRuntime.Procs.DebugAdapter;

internal sealed partial class DreamDebugManager {
    private sealed class PendingReload(DebugAdapterClient client, RequestHotReload request, string path, Task<(DreamCompiledJson? Json, string Error)> read) {
        public readonly DebugAdapterClient Client = client;
        public readonly RequestHotReload Request = request;
        public readonly string Path = path;
        public readonly Task<(DreamCompiledJson? Json, string Error)> Read = read;
        public readonly System.Diagnostics.Stopwatch Watch = System.Diagnostics.Stopwatch.StartNew();
    }

    private PendingReload? _pendingReload;
    private int? _rebootReason;
    private HotReloader? _hotReloader;

    private void HandleRequestHotReload(DebugAdapterClient client, RequestHotReload request) {
        if (request.Arguments?.Json is not { Length: > 0 } json) {
            request.RespondError(client, "hotreload needs { \"json\": \"<path of the new compiled json>\" }");
            return;
        }

        if (_dreamManager.JsonPath == null) {
            request.RespondError(client, "The world is not loaded yet");
            return;
        }

        if (_pendingReload != null) {
            request.RespondError(client, "A hot reload is running: wait for its response");
            return;
        }

        var path = Path.GetFullPath(Path.IsPathRooted(json) ? json : Path.Join(RootPath, json));
        // The json is read off the game thread: a /tg/ compile takes seconds to parse
        _pendingReload = new PendingReload(client, request, path, Task.Run(() => {
            var read = HotReloader.ReadJson(path, out var error);
            DebugAdapterClient.MessageArrived.Set();
            return (read, error);
        }));
    }

    /// <summary>A hot reload whose json is read is planned and applied here: between ticks, or at a stop</summary>
    private void FinishHotReload() {
        if (_pendingReload is not { Read.IsCompleted: true } pending)
            return;

        _pendingReload = null;
        // Completed: Result does not wait
#pragma warning disable RA0004
        var (json, error) = pending.Read.Result;
#pragma warning restore RA0004
        if (json == null) {
            pending.Request.RespondError(pending.Client, error);
            return;
        }

        HotReloadResult result;
        try {
            _hotReloader ??= new HotReloader { CleanBytecode = CleanBytecode };
            result = _hotReloader.Reload(pending.Path, json, pending.Watch.ElapsedMilliseconds);
        } catch (Exception e) {
            _sawmill.Error($"Hot reload failed: {e}");
            pending.Request.RespondError(pending.Client, $"Hot reload failed: {e.Message}");
            return;
        }

        if (result.Applied && result.CodeChanged)
            AfterHotReload(result);
        pending.Request.Respond(pending.Client, result);
        Output(DescribeHotReload(result));
    }

    private static string DescribeHotReload(HotReloadResult result) {
        var counts = string.Join(", ", result.Counts.Where(c => c.Value != 0).Select(c => $"{c.Value} {c.Key}"));
        if (result.Applied)
            return $"Hot reload applied: {(counts.Length > 0 ? counts : "no changes")}";

        var needs = result.Problems.Any(p => p.Needs == HotReloadProblem.NeedsRebuild) ? "a restart of the server" : "a world reboot";
        return $"Hot reload not applied ({result.Problems.Count} problems, needs {needs}): " +
               string.Join("; ", result.Problems.Take(5).Select(p => p.Message));
    }

    /// <summary>A proc's code as compiled, without the breakpoint opcodes written into it</summary>
    private byte[] CleanBytecode(DMProc proc) {
        byte[]? code = null;
        foreach (var patch in _patches.Values) {
            if (patch.Proc != proc)
                continue;
            code ??= (byte[])proc.Bytecode.Clone();
            code[patch.Offset] = patch.OriginalOpcode;
        }

        return code ?? proc.Bytecode;
    }

    /// <summary>Line tables of the new code; each file's breakpoints are placed again by the lines last asked for</summary>
    private void AfterHotReload(HotReloadResult result) {
        foreach (var (old, _) in result.Replaced)
            _lineStarts.Remove(old);
        _lineStarts.Clear();
        InitializeLineCode();
        foreach (var (file, (source, breakpoints)) in _requestedBreakpoints.ToList())
            PlaceBreakpoints(file, source, breakpoints);

        if (_functionBreakpoints != null) {
            foreach (var proc in _objectTree.Procs)
                _functionBreakpoints.TryAdd((proc.OwningType.Path, proc.Name), new List<ActiveBreakpoint>());
        }
    }

    /// <summary>Each client leaves with the reboot reason, so it joins again at once and loads the interface again</summary>
    private int ReconnectClients() {
        var players = IoCManager.Resolve<IPlayerManager>();
        int count = 0;
        foreach (var session in players.Sessions.ToList()) {
            session.Channel.Disconnect($"{ServerReboot.DisconnectReason} (reconnect asked by the debugger)");
            count++;
        }

        return count;
    }
}
