using System.IO;
using System.Linq;
using System.Text;
using DMCompiler.Bytecode;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs.DebugAdapter.Protocol;
using OpenDreamRuntime.Resources;
using Robust.Server;

namespace OpenDreamRuntime.Procs.DebugAdapter;

internal sealed partial class DreamDebugManager : IDreamDebugManager {
    [Dependency] private DreamManager _dreamManager = default!;
    [Dependency] private DreamObjectTree _objectTree = default!;
    [Dependency] private DreamResourceManager _resourceManager = default!;
    [Dependency] private ProcScheduler _procScheduler = default!;
    [Dependency] private IBaseServer _server = default!;
    [Dependency] private Robust.Shared.Configuration.IConfigurationManager _cfg = default!;

    /// <summary>Read by DMProcState before each instruction: a step, a pause or a queued request needs the game thread</summary>
    public static volatile bool InstructionHooks;

    /// <summary>Read by DMProcState when a proc starts: function breakpoints or stop on entry</summary>
    public static volatile bool FirstResumeHooks;

    private ISawmill _sawmill = default!;

    // Setup
    private DebugAdapter? _adapter;
    private System.Threading.Thread? _gameThread;
    private string RootPath => _resourceManager.RootPath ?? throw new Exception("No RootPath yet!");
    private bool _stopOnEntry;

    // State
    private bool _stopped;
    private bool _terminated;
    private bool _pauseRequested;
    private bool _pauseWaitedTick;
    private readonly HashSet<DreamThread> _steppingThreads = new();
    private (DMProcState? State, int Pc) _stoppedAt;

    public enum StepMode {
        StepOver,  // aka "next"
        StepIn,
        StepOut,
    }

    public struct ThreadStepMode {
        public StepMode Mode;
        public int Depth;
        public int FrameId;
        public int StartPc;
        public int StartLine;
        public string? Granularity;
    }

    // Breakpoint storage
    private const string ExceptionFilterRuntimes = "runtimes";
    private bool _breakOnRuntimes;

    private sealed class ActiveBreakpoint {
        public int Id;
        public string? Condition;
        public string? HitCondition;
        public string? LogMessage;
        public int Hits;
    }

    /// <summary>A breakpoint opcode written into a proc</summary>
    private sealed class Patch(DMProc proc, int offset, ActiveBreakpoint breakpoint) {
        public readonly DMProc Proc = proc;
        public readonly int Offset = offset;
        public readonly byte OriginalOpcode = proc.Bytecode[offset];
        public readonly ActiveBreakpoint Breakpoint = breakpoint;
    }

    private int _breakpointIdCounter = 1;

    /// <summary>Normalized file -> line -> the procs with code that starts on it, at their first offset there</summary>
    private Dictionary<string, Dictionary<int, List<(DMProc Proc, int Offset)>>>? _lineCode;
    private readonly Dictionary<(DMProc, int), Patch> _patches = new();
    private readonly Dictionary<string, List<Patch>> _patchesByFile = new();
    /// <summary>The last breakpoints asked for in each file, placed again after a hot reload</summary>
    private readonly Dictionary<string, (Source Source, SourceBreakpoint[]? Breakpoints)> _requestedBreakpoints = new();
    private Dictionary<(string Type, string Proc), List<ActiveBreakpoint>>? _functionBreakpoints;
    private readonly Dictionary<DMProc, bool[]> _lineStarts = new();
    private readonly Dictionary<int, DMProc> _disassemblyProcs = new();

    // Temporary data for a given Stop
    private Exception? _exception;
    private string? _exceptionStack;

    private readonly Dictionary<int, WeakReference<ProcState>> _stackFramesById = new();

    private int _variablesIdCounter;
    private readonly Dictionary<int, Func<RequestVariables, IEnumerable<Variable>>> _variableReferences = new();

    private int AllocVariableRef(Func<RequestVariables, IEnumerable<Variable>> func) {
        int id = ++_variablesIdCounter;
        _variableReferences[id] = func;
        return id;
    }

    private bool OnGameThread => System.Threading.Thread.CurrentThread == _gameThread;

    // Lifecycle
    public void Initialize(int port) {
        _sawmill = Logger.GetSawmill("opendream.debugger");
        _gameThread = System.Threading.Thread.CurrentThread;
        // A paused game (world.sleep_offline with no players, /tg/ after init) runs no ticks, so no request would be served
        _cfg.SetCVar(Robust.Shared.CVars.GameAutoPauseEmpty, false);
        _adapter = new DebugAdapter();

        _adapter.OnClientConnected += OnClientConnected;
        _adapter.ConnectOut(port: port);
    }

    public void Update() {
        if (_adapter == null)
            return;

        _adapter.HandleMessages();
        CheckLost();
        FinishHotReload();
        if (_rebootReason is { } reason) {
            _rebootReason = null;
            _dreamManager.WorldInstance.SpawnProc("Reboot", usr: null, new DreamValue(reason)).Dispose();
        }

        // A step that ran off the end of its thread becomes a continue
        _steppingThreads.RemoveWhere(t => {
            if (t.StackDepth != 0)
                return false;
            t.StepMode = null;
            return true;
        });

        if (_pauseRequested) {
            // No DM code ran for a whole tick since the pause: stop between ticks
            if (_pauseWaitedTick) {
                _pauseRequested = false;
                _pauseWaitedTick = false;
                Stop(null, new StoppedEvent {
                    Reason = StoppedEvent.ReasonPause,
                    Description = "Paused between ticks",
                });
            } else {
                _pauseWaitedTick = true;
            }
        }

        if (!CanStop()) {
            _stopped = false;
        }

        UpdateHooks();
    }

    public void Shutdown() {
        _breakpointIdCounter = 0;
        InstructionHooks = false;
        FirstResumeHooks = false;
        _adapter?.Shutdown();
    }

    /// <summary>The debugger went away (VS Code stopped or crashed): a launched server ends with it</summary>
    private void CheckLost() {
        if (_adapter is not { Lost: true } || _terminated)
            return;

        _sawmill.Info("The debug adapter disconnected; shutting down");
        Terminate("The debug adapter disconnected");
    }

    private void Terminate(string reason) {
        _terminated = true;
        _stopped = false;
        _pauseRequested = false;
        foreach (var thread in _steppingThreads)
            thread.StepMode = null;
        _steppingThreads.Clear();
        UpdateHooks();
        _server.Shutdown(reason);
    }

    private void UpdateHooks() {
        InstructionHooks = !_terminated && (_pauseRequested || _steppingThreads.Count > 0 ||
                                            (_adapter?.HasQueuedMessages() ?? false));
        FirstResumeHooks = !_terminated && (_stopOnEntry || _functionBreakpoints is { Count: > 0 } && _anyFunctionBreakpoints);
    }

    private bool _anyFunctionBreakpoints;

    // Callbacks from the runtime
    public void HandleReboot(int reason) {
        _adapter?.SendAll(new ODRebootingEvent(reason));
    }

    public void HandleOutput(LogLevel logLevel, string message) {
        string category = logLevel switch {
            LogLevel.Fatal or LogLevel.Error => OutputEvent.CategoryStderr,
            _ => OutputEvent.CategoryStdout,
        };

        Output(message, category);
    }

    public void HandleFirstResume(DMProcState state) {
        if (!OnGameThread)
            return;

        if (_stopOnEntry) {
            _stopOnEntry = false;
            UpdateHooks();
            Stop(state.Thread, new StoppedEvent {
                Reason = StoppedEvent.ReasonEntry,
            });
            return;
        }

        if (_functionBreakpoints == null ||
            !_functionBreakpoints.TryGetValue((state.Proc.OwningType.Path, state.Proc.Name), out var list) || list.Count == 0)
            return;

        List<int>? hit = null;
        foreach (var bp in list) {
            if (TestBreakpoint(bp, state)) {
                hit ??= new(1);
                hit.Add(bp.Id);
            }
        }

        if (hit != null) {
            Output($"Function breakpoint hit at {state.Proc.OwningType.Path}::{state.Proc.Name}");
            Stop(state.Thread, new StoppedEvent {
                Reason = StoppedEvent.ReasonFunctionBreakpoint,
                HitBreakpointIds = hit
            });
        }
    }

    public void HandleInstruction(DMProcState state) {
        if (!OnGameThread || _adapter == null)
            return;

        // Requests that came in while DM code runs (a long loop never reaches the tick's Update)
        if (_adapter.HasQueuedMessages()) {
            _adapter.HandleMessages();
            CheckLost();
        }

        if (_pauseRequested) {
            _pauseRequested = false;
            _pauseWaitedTick = false;
            UpdateHooks();
            _stoppedAt = (state, state.ProgramCounter);
            Stop(state.Thread, new StoppedEvent {
                Reason = StoppedEvent.ReasonPause,
                Description = "Paused",
            });
            return;
        }

        if (state.Thread.StepMode is { } step && ShouldStopOnStep(state, step)) {
            state.Thread.StepMode = null;
            _steppingThreads.Remove(state.Thread);
            UpdateHooks();
            _stoppedAt = (state, state.ProgramCounter);
            Stop(state.Thread, new StoppedEvent {
                Reason = StoppedEvent.ReasonStep,
            });
            return;
        }

        UpdateHooks();
    }

    private bool ShouldStopOnStep(DMProcState state, ThreadStepMode step) {
        // Where the step started: a stop before that line's first opcode must not stop there again
        if (state.Id == step.FrameId && state.ProgramCounter == step.StartPc)
            return false;

        bool instruction = step.Granularity == SteppingGranularity.Instruction;
        if (!instruction) {
            if (!IsLineStart(state.Proc, state.ProgramCounter))
                return false;
            // A line can have several source entries; the step goes on to another line
            if (state.Id == step.FrameId && state.Proc.GetSourceAtOffset(state.ProgramCounter).Line == step.StartLine)
                return false;
        }

        int depth = state.Thread.StackDepth;
        return step.Mode switch {
            StepMode.StepIn => true,
            StepMode.StepOver => depth <= step.Depth,
            StepMode.StepOut => depth < step.Depth,
            _ => false
        };
    }

    /// <summary>
    /// The line a stopped frame is on. A step or pause stops before the line's first opcode; a breakpoint, a
    /// call or a runtime after the opcode at ProgramCounter - 1.
    /// </summary>
    private (string Source, int Line) CurrentSource(DMProcState state) {
        int pc = state.ProgramCounter;
        bool beforeOpcode = _stoppedAt.State == state && _stoppedAt.Pc == pc;
        return state.Proc.GetSourceAtOffset(beforeOpcode ? pc : Math.Max(pc - 1, 0));
    }

    private bool IsLineStart(DMProc proc, int offset) {
        if (!_lineStarts.TryGetValue(proc, out var starts)) {
            starts = new bool[proc.Bytecode.Length + 1];
            foreach (var info in proc.SourceInfo) {
                if (info.Offset >= 0 && info.Offset < starts.Length)
                    starts[info.Offset] = true;
            }

            _lineStarts[proc] = starts;
        }

        return offset >= 0 && offset < starts.Length && starts[offset];
    }

    public ProcStatus HandleBreakpoint(DMProcState state) {
        // Subtract 1 because it was advanced before running the opcode
        int offset = state.ProgramCounter - 1;
        if (!_patches.TryGetValue((state.Proc, offset), out var patch))
            throw new Exception($"No breakpoint at {state.Proc} offset {offset}");

        // A step or pause that stopped just before this opcode already showed this line
        bool alreadyStopped = _stoppedAt.State == state && _stoppedAt.Pc == offset;
        _stoppedAt = default;

        if (!alreadyStopped && OnGameThread && TestBreakpoint(patch.Breakpoint, state)) {
            var source = state.Proc.GetSourceAtOffset(offset);
            Output($"Breakpoint hit at {source.Source}:{source.Line}");
            Stop(state.Thread, new StoppedEvent {
                Reason = StoppedEvent.ReasonBreakpoint,
                HitBreakpointIds = new[] { patch.Breakpoint.Id }
            });
        }

        // Execute the original opcode
        unsafe {
            return DMProcState.OpcodeHandlersTable[patch.OriginalOpcode](state);
        }
    }

    public void HandleException(DreamThread thread, Exception exception) {
        if (!_breakOnRuntimes || !CanStop() || !OnGameThread)
            return;

        _exception = exception;
        var stack = new StringBuilder();
        thread.AppendStackTrace(stack);
        _exceptionStack = stack.ToString();
        Output($"Runtime error: {exception.Message}", OutputEvent.CategoryStderr);
        Stop(thread, new StoppedEvent {
            Reason = StoppedEvent.ReasonException,
            Description = "Runtime error",
            Text = exception.Message,
        });
        _exception = null;
        _exceptionStack = null;
    }

    private bool TestBreakpoint(ActiveBreakpoint bp, DMProcState state) {
        if (bp.Condition is { Length: > 0 } condition) {
            try {
                if (!EvaluateCondition(condition, state))
                    return false;
            } catch (Exception e) {
                Output($"Breakpoint condition \"{condition}\" failed: {e.Message}", OutputEvent.CategoryStderr);
                return true;
            }
        }

        bp.Hits++;
        if (bp.HitCondition is { Length: > 0 } hitCondition && !TestHitCondition(hitCondition, bp.Hits))
            return false;

        if (bp.LogMessage is { } logMessage) {
            Output(InterpolateLogMessage(logMessage, state));
            return false;
        }

        return true;
    }

    /// <summary>"5" or ">= 5": from the 5th hit on; "== 5": the 5th only; "% 5": every 5th; "> 5": after the 5th</summary>
    private static bool TestHitCondition(string text, int hits) {
        text = text.Trim();
        string op = new string(text.TakeWhile(c => c is '<' or '>' or '=' or '%' or '!').ToArray());
        if (!int.TryParse(text[op.Length..].Trim(), out int n))
            return true;

        return op switch {
            "" or ">=" => hits >= n,
            "==" or "=" => hits == n,
            ">" => hits > n,
            "<" => hits < n,
            "<=" => hits <= n,
            "%" => n > 0 && hits % n == 0,
            _ => true
        };
    }

    // Utilities
    private void Output(string message, string category = OutputEvent.CategoryConsole) {
        _adapter?.SendAll(new OutputEvent(category, $"{message}\n"));
    }

    private bool CanStop() => _adapter != null && _adapter.AnyClientsConnected() && !_terminated;

    private void Stop(DreamThread? thread, StoppedEvent stoppedEvent) {
        if (_adapter == null || !CanStop() || !OnGameThread)
            return;

        stoppedEvent.ThreadId = thread?.Id ?? 0;
        stoppedEvent.AllThreadsStopped = true;
        _adapter.SendAll(stoppedEvent);

        _stopped = true;
        StallSampler.Hold(true);

        // Only the game thread waits here: the network, PVS and DAP reader threads go on.
        // Requests are served from this loop; no time passes for DM (world.time is the tick count).
        try {
            while (_stopped) {
                DebugAdapterClient.MessageArrived.WaitOne(_pendingReload != null ? 20 : 250);
                _adapter.HandleMessages();
                CheckLost();
                FinishHotReload();
                if (_terminated)
                    break;
            }
        } finally {
            StallSampler.Hold(false);
        }

        _stackFramesById.Clear();
        _variableReferences.Clear();
        UpdateHooks();
    }

    private void Resume() {
        _stopped = false;
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/').ToLowerInvariant();

    // DAP request handlers
    private void OnClientConnected(DebugAdapterClient client) {
        client.OnRequest += OnRequest;
        client.OnMessageQueued = () => InstructionHooks = true;
    }

    private void OnRequest(DebugAdapterClient client, Request req) {
        try {
            DispatchRequest(client, req);
        } catch (Exception e) {
            _sawmill.Error($"Debug adapter request \"{req.Command}\" failed: {e}");
            req.RespondError(client, $"{req.Command} failed: {e.Message}");
        }
    }

    private void DispatchRequest(DebugAdapterClient client, Request req) {
        switch (req) {
            case RequestInitialize reqInit:
                HandleRequestInitialize(client, reqInit);
                break;
            case RequestLaunch reqLaunch:
                HandleRequestLaunch(client, reqLaunch);
                break;
            case RequestDisconnect reqDisconnect:
                reqDisconnect.Respond(client);
                Terminate("A shutdown was initiated by the debug adapter");
                break;
            case RequestTerminate reqTerminate:
                reqTerminate.Respond(client);
                Terminate("The debug adapter asked to terminate");
                break;
            case RequestSetBreakpoints reqSetBreakpoints:
                HandleRequestSetBreakpoints(client, reqSetBreakpoints);
                break;
            case RequestSetFunctionBreakpoints reqFuncBreakpoints:
                HandleRequestSetFunctionBreakpoints(client, reqFuncBreakpoints);
                break;
            case RequestSetExceptionBreakpoints requestSetExceptionBreakpoints:
                _breakOnRuntimes = requestSetExceptionBreakpoints.Arguments.Filters.Contains(ExceptionFilterRuntimes);
                requestSetExceptionBreakpoints.Respond(client, null);
                break;
            case RequestConfigurationDone reqConfigDone:
                HandleRequestConfigurationDone(client, reqConfigDone);
                break;
            case RequestThreads reqThreads:
                HandleRequestThreads(client, reqThreads);
                break;
            case RequestContinue reqContinue:
                Resume();
                reqContinue.Respond(client, allThreadsContinued: true);
                break;
            case RequestPause reqPause:
                // "The debug adapter first sends the response and then a stopped event (with reason pause)"
                reqPause.Respond(client);
                if (!_stopped) {
                    _pauseRequested = true;
                    _pauseWaitedTick = false;
                }

                break;
            case RequestStackTrace requestStackTrace:
                HandleRequestStackTrace(client, requestStackTrace);
                break;
            case RequestScopes requestScopes:
                HandleRequestScopes(client, requestScopes);
                break;
            case RequestVariables requestVariables:
                HandleRequestVariables(client, requestVariables);
                break;
            case RequestEvaluate requestEvaluate:
                HandleRequestEvaluate(client, requestEvaluate);
                break;
            case RequestExceptionInfo requestExceptionInfo:
                HandleRequestExceptionInfo(client, requestExceptionInfo);
                break;
            case RequestStepIn requestStepIn:
                StartStep(requestStepIn.Arguments.ThreadId, StepMode.StepIn, requestStepIn.Arguments.Granularity);
                requestStepIn.Respond(client);
                break;
            case RequestNext requestNext:
                StartStep(requestNext.Arguments.ThreadId, StepMode.StepOver, requestNext.Arguments.Granularity);
                requestNext.Respond(client);
                break;
            case RequestStepOut requestStepOut:
                StartStep(requestStepOut.Arguments.ThreadId, StepMode.StepOut, requestStepOut.Arguments.Granularity);
                requestStepOut.Respond(client);
                break;
            case RequestDisassemble requestDisassemble:
                HandleRequestDisassemble(client, requestDisassemble);
                break;
            case RequestHotReloadInterface requestHotReloadInterface:
                HandleRequestHotReloadInterface(client, requestHotReloadInterface);
                break;
            case RequestHotReloadResource requestHotReloadResource:
                HandleRequestHotReloadResource(client, requestHotReloadResource);
                break;
            case RequestHotReload requestHotReload:
                HandleRequestHotReload(client, requestHotReload);
                break;
            case RequestReboot requestReboot:
                requestReboot.Respond(client);
                // DM code runs between ticks, not inside the request (it can come in while DM code runs)
                _rebootReason = requestReboot.Arguments?.Reason ?? 0;
                Resume();
                break;
            case RequestReconnectClients requestReconnectClients:
                requestReconnectClients.Respond(client, ReconnectClients());
                break;
            default:
                req.RespondError(client, $"Unknown request \"{req.Command}\"");
                break;
        }

        UpdateHooks();
    }

    private void HandleRequestInitialize(DebugAdapterClient client, RequestInitialize reqInit) {
        var args = reqInit.Arguments;

        // Verify this is an OpenDream adapter
        if (args.AdapterId != "opendream") {
            reqInit.RespondError(client, "Expected an adapter id of \"opendream\"");
            client.Close();
            return;
        }

        reqInit.Respond(client, new Capabilities {
            SupportsConfigurationDoneRequest = true,
            SupportsFunctionBreakpoints = true,
            SupportsConditionalBreakpoints = true,
            SupportsHitConditionalBreakpoints = true,
            SupportsLogPoints = true,
            SupportsEvaluateForHovers = true,
            SupportsExceptionInfoRequest = true,
            SupportsTerminateRequest = true,
            // As the DreamMaker extension: one filter, off until the user ticks it
            ExceptionBreakpointFilters = new[] {
                new ExceptionBreakpointsFilter(ExceptionFilterRuntimes, "Runtime errors") { Default = false },
            },
            SupportsDisassembleRequest = true,
            SupportsSteppingGranularity = true,
        });
        // ... opportunity to do stuff that might take time here if needed ...
        client.SendMessage(new InitializedEvent());
    }

    private void HandleRequestLaunch(DebugAdapterClient client, RequestLaunch reqLaunch) {
        if (reqLaunch.Arguments.JsonPath == null) {
            reqLaunch.RespondError(client, "No json_path was given");
            client.Close();
            return;
        }

        if (!_dreamManager.PreInitialize(reqLaunch.Arguments.JsonPath)) {
            reqLaunch.RespondError(client, "The compiled json did not load: see the server log");
            client.Close();
            return;
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        InitializeLineCode();
        _functionBreakpoints = new();
        foreach (var proc in _objectTree.Procs)
            _functionBreakpoints.TryAdd((proc.OwningType.Path, proc.Name), new List<ActiveBreakpoint>());
        _sawmill.Info($"Breakpoint tables built in {watch.ElapsedMilliseconds} ms ({_lineCode!.Count} files)");

        _stopOnEntry = reqLaunch.Arguments.StopOnEntry is true;
        reqLaunch.Respond(client);
    }

    private void InitializeLineCode() {
        _lineCode = new();

        foreach (var proc in _objectTree.Procs.Concat(new[] { _objectTree.GlobalInitProc }).OfType<DMProc>()) {
            string? source = null;
            foreach (var sourceInfo in proc.SourceInfo) {
                if (sourceInfo.File != null)
                    source = NormalizePath(_objectTree.Strings[sourceInfo.File.Value]);
                if (source == null)
                    continue;

                if (!_lineCode.TryGetValue(source, out var lines)) {
                    lines = new();
                    _lineCode.Add(source, lines);
                }

                if (!lines.TryGetValue(sourceInfo.Line, out var code)) {
                    code = new(1);
                    lines.Add(sourceInfo.Line, code);
                }

                // The first offset of the line in each proc
                if (!code.Exists(c => c.Proc == proc))
                    code.Add((proc, sourceInfo.Offset));
            }
        }
    }

    private void HandleRequestConfigurationDone(DebugAdapterClient client, RequestConfigurationDone reqConfigDone) {
        reqConfigDone.Respond(client);
        _dreamManager.StartWorld();
        if (!_terminated) {
            client.SendMessage(new ODReadyEvent(IoCManager.Resolve<Robust.Shared.Network.IServerNetManager>().Port,
                ServerRebooter.Boot, _dreamManager.JsonPath));
        }
    }

    private void HandleRequestSetBreakpoints(DebugAdapterClient client, RequestSetBreakpoints reqSetBreakpoints) {
        Source source = reqSetBreakpoints.Arguments.Source;
        string? sourcePath = source.Path ?? source.Name;
        if (sourcePath == null) {
            reqSetBreakpoints.RespondError(client, "A breakpoint source was not given");
            return;
        }

        var setBreakpoints = reqSetBreakpoints.Arguments.Breakpoints;

        string file = NormalizePath(Path.IsPathRooted(sourcePath) ? Path.GetRelativePath(RootPath, sourcePath) : sourcePath);
        _requestedBreakpoints[file] = (source, setBreakpoints);
        reqSetBreakpoints.Respond(client, PlaceBreakpoints(file, source, setBreakpoints));
    }

    /// <summary>The breakpoints of a file, placed on the code that starts on their lines (or the next line with code)</summary>
    private Breakpoint[] PlaceBreakpoints(string file, Source source, SourceBreakpoint[]? setBreakpoints) {
        var responseBreakpoints = new Breakpoint[setBreakpoints?.Length ?? 0];

        // Remove this file's breakpoints
        if (_patchesByFile.Remove(file, out var oldPatches)) {
            foreach (var patch in oldPatches) {
                patch.Proc.Bytecode[patch.Offset] = patch.OriginalOpcode;
                _patches.Remove((patch.Proc, patch.Offset));
            }
        }

        if (_lineCode is null || !_lineCode.TryGetValue(file, out var lines)) {
            // File isn't known - every breakpoint is invalid.
            for (int i = 0; i < responseBreakpoints.Length; ++i) {
                responseBreakpoints[i] = new Breakpoint(message: $"No compiled code in \"{file}\"") { Line = setBreakpoints![i].Line };
            }

            return responseBreakpoints;
        }

        if (setBreakpoints != null) {
            var newPatches = new List<Patch>();
            for (int i = 0; i < setBreakpoints.Length; i++) {
                SourceBreakpoint setBreakpoint = setBreakpoints[i];

                // A line with no code (comment, var block, blank) moves down to the next line with code
                int line = setBreakpoint.Line;
                List<(DMProc Proc, int Offset)>? code = null;
                for (int l = line; l < line + 20 && !lines.TryGetValue(l, out code); l++) { }

                if (code == null) {
                    responseBreakpoints[i] = new(message: $"No code on line {setBreakpoint.Line}") { Line = setBreakpoint.Line };
                    continue;
                }

                line = code[0].Proc.GetSourceAtOffset(code[0].Offset).Line;
                var bp = new ActiveBreakpoint {
                    Id = ++_breakpointIdCounter,
                    Condition = setBreakpoint.Condition,
                    HitCondition = setBreakpoint.HitCondition,
                    LogMessage = setBreakpoint.LogMessage,
                };

                foreach (var (proc, offset) in code) {
                    if (_patches.ContainsKey((proc, offset)))
                        continue;

                    var patch = new Patch(proc, offset, bp);
                    _patches.Add((proc, offset), patch);
                    newPatches.Add(patch);
                    // Replace the opcode with DebuggerBreakpoint so we know when we trip it
                    proc.Bytecode[offset] = (byte)DreamProcOpcode.DebuggerBreakpoint;
                }

                responseBreakpoints[i] = new(bp.Id, source, line);
            }

            _patchesByFile[file] = newPatches;
        }

        return responseBreakpoints;
    }

    private void HandleRequestSetFunctionBreakpoints(DebugAdapterClient client, RequestSetFunctionBreakpoints reqFuncBreakpoints) {
        var input = reqFuncBreakpoints.Arguments.Breakpoints;
        var output = new Breakpoint[input.Length];
        _anyFunctionBreakpoints = false;

        if (_functionBreakpoints == null) {
            reqFuncBreakpoints.RespondError(client, "The world is not loaded yet");
            return;
        }

        foreach (var v in _functionBreakpoints.Values) {
            v.Clear();
        }

        for (int i = 0; i < input.Length; ++i) {
            var bp = input[i];

            string name = bp.Name.Replace("/proc/", "/").Replace("/verb/", "/");
            int last = name.LastIndexOf('/');
            string type = last > 0 ? name[..last] : "/";
            string proc = name[(last + 1)..];

            if (_functionBreakpoints.GetValueOrDefault((type, proc)) is { } list) {
                int id = ++_breakpointIdCounter;
                output[i] = new(id, verified: true);
                list.Add(new ActiveBreakpoint {
                    Id = id,
                    Condition = bp.Condition,
                    HitCondition = bp.HitCondition,
                });
                _anyFunctionBreakpoints = true;
            } else {
                output[i] = new(message: $"No proc {type}::{proc}");
            }
        }

        reqFuncBreakpoints.Respond(client, output);
    }

    private IEnumerable<DreamThread> InspectThreads() {
        return DreamThread.InspectExecutingThreads().Concat(_procScheduler.InspectThreads());
    }

    private void HandleRequestThreads(DebugAdapterClient client, RequestThreads reqThreads) {
        var threads = new List<Thread>();
        foreach (var thread in DreamThread.InspectExecutingThreads().Distinct()) {
            threads.Add(new Thread(thread.Id, thread.Name));
        }

        if (threads.Count == 0) {
            threads.Add(new Thread(0, "Between ticks"));
        }

        reqThreads.Respond(client, threads);
    }

    private void StartStep(int threadId, StepMode mode, string? granularity) {
        var thread = InspectThreads().FirstOrDefault(t => t.Id == threadId);
        if (thread != null) {
            var top = thread.InspectStack().FirstOrDefault();
            var topDm = top as DMProcState;
            int startLine = topDm != null ? CurrentSource(topDm).Line : -1;
            thread.StepMode = new ThreadStepMode {
                Mode = mode,
                Depth = thread.StackDepth,
                FrameId = top?.Id ?? -1,
                StartPc = topDm?.ProgramCounter ?? -1,
                StartLine = startLine,
                Granularity = granularity,
            };
            _steppingThreads.Add(thread);
        }

        Resume();
    }

    private void HandleRequestExceptionInfo(DebugAdapterClient client, RequestExceptionInfo requestExceptionInfo) {
        if (_exception is null) {
            requestExceptionInfo.RespondError(client, "No exception");
            return;
        }

        // VSC shows exceptionId, description, stackTrace in that order.
        requestExceptionInfo.Respond(client, new RequestExceptionInfo.ExceptionInfoResponse {
            ExceptionId = "Runtime error",
            Description = _exception.Message,
            BreakMode = RequestExceptionInfo.ExceptionInfoResponse.BreakModeAlways,
            Details = new ExceptionDetails {
                Message = _exception.Message,
                TypeName = _exception.GetType().Name,
                StackTrace = _exceptionStack,
            },
        });
    }

    private void HandleRequestStackTrace(DebugAdapterClient client, RequestStackTrace reqStackTrace) {
        var thread = InspectThreads().FirstOrDefault(t => t.Id == reqStackTrace.Arguments.ThreadId);
        if (thread is null) {
            // Paused between ticks: no DM code runs
            reqStackTrace.Respond(client, Array.Empty<StackFrame>(), 0);
            return;
        }

        var output = new List<StackFrame>();
        var nameBuilder = new StringBuilder();
        foreach (var frame in thread.InspectStack()) {
            nameBuilder.Clear();
            frame.AppendStackFrame(nameBuilder);

            var outputFrame = new StackFrame {
                Id = frame.Id,
                Name = nameBuilder.ToString(),
            };

            if (frame is DMProcState dm) {
                var sourceInfo = CurrentSource(dm);

                outputFrame.InstructionPointerReference = EncodeInstructionPointer(dm.Proc, dm.ProgramCounter);
                outputFrame.Source = TranslateSource(sourceInfo.Source);
                outputFrame.Line = sourceInfo.Line;
            }

            output.Add(outputFrame);
            _stackFramesById[frame.Id] = new WeakReference<ProcState>(frame);
        }

        int start = reqStackTrace.Arguments.StartFrame ?? 0;
        int levels = reqStackTrace.Arguments.Levels is > 0 ? reqStackTrace.Arguments.Levels.Value : output.Count;
        reqStackTrace.Respond(client, output.Skip(start).Take(levels).ToList(), output.Count);
    }

    private Source? TranslateSource(string? source) {
        if (source is null)
            return null;

        var fName = Path.GetFileName(source);
        if (Path.IsPathRooted(source)) {
            return new Source(fName, source);
        } else {
            return new Source(fName, Path.GetFullPath(Path.Join(RootPath, source)));
        }
    }

    private void HandleRequestScopes(DebugAdapterClient client, RequestScopes requestScopes) {
        if (!_stackFramesById.TryGetValue(requestScopes.Arguments.FrameId, out var weak) || !weak.TryGetTarget(out var frame)) {
            requestScopes.RespondError(client, $"No frame with ID {requestScopes.Arguments.FrameId}");
            return;
        }

        if (frame is not DMProcState dmFrame) {
            requestScopes.RespondError(client, $"Cannot inspect native frame");
            return;
        }

        var scopes = new List<Scope>(4);
        var stack = dmFrame.DebugStack();
        if (stack.Length > 0) {
            // Only show the Stack as a scope if there is anything worth showing,
            // which will usually only be when stepping by instruction.
            scopes.Add(new Scope {
                Name = "Stack",
                VariablesReference = AllocVariableRef(req => ExpandStack(req, stack)),
                PresentationHint = Scope.PresentationHintRegisters,
            });
        }

        scopes.Add(new Scope {
            Name = "Arguments",
            PresentationHint = Scope.PresentationHintArguments,
            VariablesReference = AllocVariableRef(req => ExpandArguments(req, dmFrame)),
        });
        scopes.Add(new Scope {
            Name = "Locals",
            PresentationHint = Scope.PresentationHintLocals,
            VariablesReference = AllocVariableRef(req => ExpandLocals(req, dmFrame)),
        });
        scopes.Add(new Scope {
            Name = "Globals",
            VariablesReference = AllocVariableRef(req => ExpandGlobals(req)),
            Expensive = true,
        });

        requestScopes.Respond(client, scopes);
    }

    private IEnumerable<Variable> ExpandArguments(RequestVariables req, DMProcState dmFrame) {
        if (dmFrame.Proc.OwningType != _objectTree.Root) {
            yield return DescribeValue("src", new(dmFrame.Instance), "src");
        }

        yield return DescribeValue("usr", new(dmFrame.Usr), "usr");

        foreach (var (name, value) in dmFrame.DebugArguments()) {
            yield return DescribeValue(name, value, name);
        }
    }

    private IEnumerable<Variable> ExpandLocals(RequestVariables req, DMProcState dmFrame) {
        foreach (var (name, value) in dmFrame.DebugLocals()) {
            yield return DescribeValue(name, value, name);
        }
    }

    private IEnumerable<Variable> ExpandGlobals(RequestVariables req) {
        foreach ((string name, DreamValue value) in _dreamManager.GlobalNames.Zip(_dreamManager.Globals).OrderBy(kv => kv.First)) {
            yield return DescribeValue(name, value, $"global.{name}");
        }
    }

    private IEnumerable<Variable> ExpandStack(RequestVariables req, ReadOnlyMemory<DreamValue> stack) {
        for (int i = stack.Length - 1; i >= 0; --i) {
            yield return DescribeValue($"{i}", stack.Span[i]);
        }
    }

    private Variable DescribeValue(string name, DreamValue value, string? evaluateName = null) {
        var varDesc = new Variable { Name = name, Value = value.ToString(), EvaluateName = evaluateName };

        if (value.TryGetValueAsDreamList(out var list)) {
            if (list.GetLength() > 0) {
                varDesc.VariablesReference = AllocVariableRef(req => ExpandList(req, list, evaluateName));
                varDesc.IndexedVariables = list.GetLength() * (list.IsAssociative ? 2 : 1);
            }
        } else if (value.TryGetValueAsDreamObject(out var obj) && obj != null) {
            varDesc.VariablesReference = AllocVariableRef(req => ExpandObject(req, obj, evaluateName));
            varDesc.NamedVariables = obj.ObjectDefinition?.Variables.Count;
        }

        return varDesc;
    }

    private IEnumerable<Variable> ExpandList(RequestVariables req, DreamList list, string? parentName) {
        if (list.IsAssociative) {
            var assoc = list.GetAssociativeValues();
            foreach (var (i, key) in list.EnumerateValues().Select((v, i) => (i + 1, v)).Skip((req.Arguments.Start ?? 0) / 2).Take((req.Arguments.Count ?? int.MaxValue) / 2)) {
                assoc.TryGetValue(key, out var value);
                yield return DescribeValue($"keys[{i}]", key, parentName != null ? $"{parentName}[{i}]" : null);
                yield return DescribeValue($"vals[{i}]", value);
            }
        } else {
            foreach (var (i, value) in list.EnumerateValues().Select((v, i) => (i + 1, v)).Skip(req.Arguments.Start ?? 0).Take(req.Arguments.Count ?? int.MaxValue)) {
                yield return DescribeValue($"[{i}]", value, parentName != null ? $"{parentName}[{i}]" : null);
            }
        }
    }

    private IEnumerable<Variable> ExpandObject(RequestVariables req, DreamObject obj, string? parentName) {
        if (obj.Deleted)
            yield break;

        foreach (var name in obj.GetVariableNames().OrderBy(k => k)) {
            Variable described;

            try {
                using var value = obj.GetVariable(name);

                described = DescribeValue(name, value, parentName != null ? $"{parentName}.{name}" : null);
            } catch (Exception ex) {
                _sawmill.Log(LogLevel.Error, ex, $"Error in GetVariable({name})");

                described = new Variable {
                    Name = name,
                    Value = $"<error: {ex.Message}>",
                };
            }

            yield return described;
        }
    }

    private void HandleRequestVariables(DebugAdapterClient client, RequestVariables requestVariables) {
        if (!_variableReferences.TryGetValue(requestVariables.Arguments.VariablesReference, out var varFunc)) {
            // When stepping quickly, we may receive such requests for old scopes we've already dropped.
            // Fail silently instead of loudly to avoid spamming error messages.
            requestVariables.Respond(client, Enumerable.Empty<Variable>());
            return;
        }

        requestVariables.Respond(client, varFunc(requestVariables).ToList());
    }

    private void HandleRequestDisassemble(DebugAdapterClient client, RequestDisassemble requestDisassemble) {
        var (proc, pc) = DecodeInstructionPointer(requestDisassemble.Arguments.MemoryReference);
        // If the user scrolled really far up/down, serve nothing forever.
        if (proc == null) {
            if (pc == 0xffffffff) {
                requestDisassemble.Respond(client, Enumerable.Repeat(HighInstruction, requestDisassemble.Arguments.InstructionCount));
            } else {
                requestDisassemble.Respond(client, Enumerable.Repeat(LowInstruction, requestDisassemble.Arguments.InstructionCount));
            }

            return;
        }

        // Just disassemble the whole function...
        List<DisassembledInstruction> output = new();
        foreach (var (offset, instruction) in new ProcDecoder(_objectTree.Strings, proc.Bytecode).Disassemble()) {
            var disassembled = new DisassembledInstruction {
                Address = EncodeInstructionPointer(proc, offset),
                Instruction = ProcDecoder.Format(instruction, type => _objectTree.Types[type].Path.ToString()),
            };

            var sourceInfo = proc.GetSourceAtOffset(offset);
            disassembled.Location = TranslateSource(sourceInfo.Source);
            disassembled.Line = sourceInfo.Line;

            output.Add(disassembled);
        }

        // ... and THEN strip everything outside the requested range.
        int requestedPoint = output.FindIndex(di => di.Address == requestDisassemble.Arguments.MemoryReference);
        requestDisassemble.Respond(client, DisassemblySkipTake(output, requestedPoint, requestDisassemble.Arguments.InstructionOffset ?? 0, requestDisassemble.Arguments.InstructionCount));
    }

    private void HandleRequestHotReloadInterface(DebugAdapterClient client, RequestHotReloadInterface requestHotReloadInterface) {
        _sawmill.Debug("Debug adapter triggered interface hot reload");
        try {
            _dreamManager.HotReloadInterface();
            requestHotReloadInterface.Respond(client);
        } catch (Exception e) {
            requestHotReloadInterface.RespondError(client, e.Message);
        }
    }

    private void HandleRequestHotReloadResource(DebugAdapterClient client, RequestHotReloadResource requestHotReloadResource) {
        if (string.IsNullOrWhiteSpace(requestHotReloadResource.Arguments.FilePath)) {
            _sawmill.Error("Debug adapter requested a resource hot reload but didn't provide a file");
            requestHotReloadResource.RespondError(client, "No file provided for a hot reload");
            return;
        }

        _sawmill.Debug("Debug adapter triggered resource hot reload for "+requestHotReloadResource.Arguments.FilePath);
        try {
            _dreamManager.HotReloadResource(requestHotReloadResource.Arguments.FilePath);
            requestHotReloadResource.Respond(client);
        } catch (Exception e) {
            requestHotReloadResource.RespondError(client, e.Message);
        }
    }

    private IEnumerable<DisassembledInstruction> DisassemblySkipTake(List<DisassembledInstruction> list, int midpoint, int offset, int count) {
        for (int i = midpoint + offset; i < midpoint + offset + count; ++i) {
            if (i < 0) {
                yield return LowInstruction;
            } else if (i < list.Count) {
                yield return list[i];
            } else {
                yield return HighInstruction;
            }
        }
    }

    private static readonly DisassembledInstruction LowInstruction = new DisassembledInstruction { Address = "0x1", Instruction = "" };
    private static readonly DisassembledInstruction HighInstruction = new DisassembledInstruction { Address = "0xffffffffffffffff", Instruction = "" };

    private string EncodeInstructionPointer(DMProc proc, int pc) {
        // VSCode requires that the instruction pointer is parseable as a BigInt
        // so that it can use lt/gt/eq comparisons to avoid refetching memory.
        // Otherwise it will think they're all the same and never refetch.
        int procId = proc.GetHashCode();
        _disassemblyProcs[procId] = proc;
        ulong ip = ((ulong)(uint)procId << 32) | (uint)pc;
        return "0x" + ip.ToString("x");
    }

    private (DMProc? proc, uint pc) DecodeInstructionPointer(string ip) {
        ulong ip2 = ulong.Parse(ip[2..], System.Globalization.NumberStyles.HexNumber);
        _disassemblyProcs.TryGetValue((int)((ip2 & 0xffffffff00000000) >> 32), out var proc);
        return (proc, (uint)(ip2 & 0xffffffff));
    }
}

public interface IDreamDebugManager {
    public void Initialize(int port);
    public void Update();
    public void Shutdown();

    public void HandleOutput(LogLevel logLevel, string message);
    public void HandleReboot(int reason);
    public void HandleFirstResume(DMProcState dMProcState);
    public void HandleInstruction(DMProcState dMProcState);
    public ProcStatus HandleBreakpoint(DMProcState state);
    public void HandleException(DreamThread dreamThread, Exception exception);
}
