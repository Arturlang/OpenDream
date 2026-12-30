using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DMCompiler.DM;
using JetBrains.Annotations;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Procs.DebugAdapter;
using OpenDreamShared.Dream;

namespace OpenDreamRuntime {
    public enum ProcStatus {
        Continue,
        Cancelled,
        Returned,
        Deferred,
        Called,
    }

    public abstract class DreamProc {
        public readonly int Id;
        public readonly TreeEntry OwningType;
        public readonly string Name;
        public readonly bool IsVerb;

        // This is currently publicly settable because the loading code doesn't know what our super is until after we are instantiated
        public DreamProc? SuperProc;

        /// <summary>Set by a hot reload that gave this proc new code; calls already running keep this one</summary>
        public DreamProc? ReplacedBy;

        /// <summary>This proc, or the one a hot reload put in its place (a proc value kept in a var gets the new code)</summary>
        public DreamProc Current {
            get {
                var proc = this;
                while (proc.ReplacedBy != null)
                    proc = proc.ReplacedBy;
                return proc;
            }
        }

        public readonly ProcAttributes Attributes;

        public readonly List<string>? ArgumentNames;

        public readonly List<DreamValueType>? ArgumentTypes;

        /// <summary>Per argument: "in oview()" or "in orange()", so usr is not a choice</summary>
        public bool[]? ArgumentsExcludingUsr;

        /// <summary>Per argument: "in usr" or "in usr.loc"</summary>
        public VerbArgumentIn[]? ArgumentsIn;

        /// <summary>Per argument: the number in "in view(1)"</summary>
        public int?[]? ArgumentRanges;

        /// <summary>Per argument: "as anything", so a right-click on an atom does not fill it</summary>
        public bool[]? ArgumentsNotMenuTarget;

        public int? VerbId = null; // Null until registered as a verb in ServerVerbSystem
        public string VerbName => _verbName ?? Name.Replace('_', ' '); // BYOND shows "my_verb" as "my verb"
        public readonly string? VerbDesc;
        public readonly string? VerbCategory = string.Empty;
        public readonly VerbSrc? VerbSrc;

        /// <summary>The number in "set src in view(1)"</summary>
        public int? VerbSrcRange;

        public readonly sbyte Invisibility;

        private readonly string? _verbName;

        protected DreamProc(int id, TreeEntry owningType, string name, DreamProc? superProc, ProcAttributes attributes, List<string>? argumentNames, List<DreamValueType>? argumentTypes, VerbSrc? verbSrc, string? verbName, string? verbCategory, string? verbDesc, sbyte invisibility, bool isVerb = false) {
            Id = id;
            OwningType = owningType;
            Name = name;
            IsVerb = isVerb;
            SuperProc = superProc;
            Attributes = attributes;
            ArgumentNames = argumentNames;
            ArgumentTypes = argumentTypes;

            VerbSrc = verbSrc;
            _verbName = verbName;
            if (verbCategory is not null) {
                // (de)serialization meme to reduce JSON size
                // It's string.Empty by default but we invert it to null to prevent serialization
                // Explicit null becomes treated as string.Empty
                VerbCategory = verbCategory == string.Empty ? null : verbCategory;
            }

            VerbDesc = verbDesc;
            Invisibility = invisibility;
        }

        public abstract ProcState CreateState(DreamThread thread, DreamObject? src, DreamObject? usr, [HandlesResourceDisposal] DreamProcArguments arguments);

        // Execute this proc. This will behave as if the proc has `set waitfor = 0`
        [MustDisposeResource]
        public DreamValue Spawn(DreamObject? src, [HandlesResourceDisposal] DreamProcArguments arguments, DreamObject? usr = null) {
            var context = new DreamThread(ToString());
            // A built-in proc (list.Add from a Byondapi library) has no state: it runs at once
            if (this is NativeProc nativeProc)
                return nativeProc.Call(context, src, usr, arguments);

            var state = CreateState(context, src, usr, arguments);
            context.PushProcState(state);
            return context.Resume();
        }

        public DreamValue GetField(string field) {
            // TODO: Figure out what byond does when these are null
            switch (field) {
                case "name":
                    return new DreamValue(VerbName);
                case "category":
                    // No category is null on BYOND 516 (OD keeps it as ""; a "set category = \"\"" also gives null here)
                    return !string.IsNullOrEmpty(VerbCategory) ? new DreamValue(VerbCategory) : DreamValue.Null;
                case "desc":
                    return (VerbDesc != null) ? new DreamValue(VerbDesc) : DreamValue.Null;
                case "invisibility":
                    return new DreamValue(Invisibility);
                case "hidden":
                    return new DreamValue((Attributes & ProcAttributes.Hidden) == ProcAttributes.Hidden ? 1 : 0);
                case "type": // BYOND 516: text, the same as "[proc]"
                    return new DreamValue(ToString());
                default:
                    throw new DMException($"Cannot get field \"{field}\" from {OwningType}.{Name}()");
            }
        }

        public override string ToString() {
            var procElement = (SuperProc == null) ? (IsVerb ? "verb/" : "proc/") : string.Empty; // Has "proc/" only if it's not an override

            return $"{OwningType.Path}{(OwningType.Path.EndsWith('/') ? string.Empty : "/")}{procElement}{Name}";
        }
    }

    [Virtual]
    internal class DMThrowException : Exception {
        public readonly DreamValue Value;

        public DMThrowException(DreamValue value) : base(GetRuntimeMessage(value))  {
            Value = value;
            Value.IncRef(); // Better hope we're gracefully caught!
        }

        private static string GetRuntimeMessage(DreamValue value) {
            string? name;

            value.TryGetValueAsDreamObject(out var dreamObject);
            if (dreamObject?.TryGetVariable("name", out var nameVar) == true) {
                name = nameVar.TryGetValueAsString(out name) ? name : string.Empty;
                nameVar.Dispose();
            } else {
                name = string.Empty;
            }

            return name;
        }
    }

    internal sealed class DMCrashRuntime(string message) : Exception(message);

    /// <summary>
    /// This exception instantly terminates the entire thread of the proc.
    /// </summary>
    internal sealed class DMError(string message) : Exception(message);

    public abstract class ProcState : IDisposable {
        private static int _idCounter;

        public int Id { get; private set; }
        public DreamThread Thread { get; set; } = default!;

        #if TOOLS
        public abstract (string SourceFile, int Line) TracyLocationId { get; }
        public ProfilerZone? TracyZoneId { get; set; }
        #endif

        [Access(typeof(ProcScheduler))]
        public DreamValue Result = DreamValue.Null;

        public bool WaitFor { get; set; } = true;

        /// <summary> This stores our 'src' value. May be null!</summary>
        public DreamObject? Instance;

        public DreamObject? Usr;
        public int ArgumentCount;
        public abstract DreamProc? Proc { get; }
        public ProcState? Caller { get; set; }

        protected void Initialize(DreamThread thread, bool waitFor) {
            Thread = thread;
            WaitFor = waitFor;
            Id = _idCounter++;
        }

        public abstract ProcStatus Resume();

        /// <summary>
        /// Returns whether or not the proc is currently in a try catch block.
        /// </summary>
        public virtual bool IsCatching() => false;

        public virtual void CatchException(Exception exception) {
            throw new InvalidOperationException(
                $"Called {nameof(CatchException)} on a {nameof(ProcState)} that isn't catching!");
        }

        public abstract void AppendStackFrame(StringBuilder builder);

        // Most implementations won't require this, so give it a default
        public virtual void ReturnedInto(DreamValue value) {}

        public bool ResultReferences(DreamObject dreamObject) {
            return Result.TryGetValueAsDreamObject<DreamObject>(out var resultObject) && ReferenceEquals(resultObject, dreamObject);
        }

        public virtual void Cancel() {}

        public virtual void Dispose() {
            Thread = null!;
            Result.DecRef();
            Result = DreamValue.Null;
            WaitFor = true;
            Id = -1;
        }

        public abstract ReadOnlySpan<DreamValue> GetArguments();

        public abstract void SetArgument(int id, DreamValue value);
    }

    public sealed class DreamThread(string name) {
        private static readonly ThreadLocal<Stack<DreamThread>> CurrentlyExecuting = new(() => new(), trackAllValues: true);
        private static readonly StringBuilder ErrorMessageBuilder = new();

        private static int _idCounter;
        public int Id { get; } = ++_idCounter;

        private const int MaxStackDepth = 400; // Same as BYOND but /world/loop_checks = 0 raises the limit

        private ProcState? _current;
        private readonly Stack<ProcState> _stack = new();

        /// <summary>The proc that runs now. In a synchronous native proc, this is its caller.</summary>
        public ProcState? Current => _current;

        /// <summary>How many procs on this thread ended in a runtime error. Callers only see those return null.</summary>
        public int RuntimeErrors { get; private set; }

        /// <summary>The DM proc this thread is in: the caller of a native one such as sleep(). With none, the native one.</summary>
        public DreamProc? InnermostDMProc {
            get {
                return InnermostDMState?.Proc ?? _current?.Proc;
            }
        }

        /// <summary>The state of the innermost DM proc, or null if this thread has none</summary>
        internal DMProcState? InnermostDMState {
            get {
                if (_current is DMProcState current)
                    return current;
                foreach (var state in _stack) {
                    if (state is DMProcState dmState)
                        return dmState;
                }

                return null;
            }
        }

        /// <summary>Procs on this thread, the running one included</summary>
        public int StackDepth => _stack.Count + (_current != null ? 1 : 0);

        /// <summary>The threads running on the calling OS thread, innermost on top (StallSampler keeps the game thread's)</summary>
        public static Stack<DreamThread> ExecutingHere => CurrentlyExecuting.Value!;

        [ThreadStatic] private static long _sliceStart;

        /// <summary>
        /// Milliseconds since DM code started to run on this OS thread without a break (the outermost resume).
        /// sleep(-1) and background procs yield only after a slice of this length, as BYOND does.
        /// </summary>
        public static double SliceElapsedMs =>
            (System.Diagnostics.Stopwatch.GetTimestamp() - _sliceStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

        /// <summary>
        /// From another OS thread while this one runs: its procs and their bytecode offsets (-1 for native),
        /// innermost first. Racy (StallSampler): it can see a stack in change and throw; the caller drops that sample.
        /// </summary>
        public void CopyFramesRacy(List<(DreamProc Proc, int Pc)> into) {
            if (_current is { Proc: { } current } currentState)
                into.Add((current, (currentState as DMProcState)?.ProgramCounter ?? -1));
            foreach (var state in _stack) {
                if (state.Proc is { } proc)
                    into.Add((proc, (state as DMProcState)?.ProgramCounter ?? -1));
            }
        }

        // The amount of stack frames containing `WaitFor = false`
        private int _syncCount;

        /// <summary>
        /// Stores the last object that was animated, so that animate() can be called without the object parameter. Does not need to be passed to spawn calls, only current execution context.
        /// Not reference counted: BYOND does not keep the object alive for this. A deleted object is ignored.
        /// </summary>
        public DreamObject? LastAnimatedObject;

        public string Name { get; } = name;

        internal DreamDebugManager.ThreadStepMode? StepMode { get; set; }

        [MustDisposeResource]
        public static DreamValue Run(DreamProc proc, DreamObject src, DreamObject? usr, params DreamValue[] arguments) {
            var context = new DreamThread(proc.ToString());

            if (proc is NativeProc nativeProc) {
                // ReSharper disable ExplicitCallerInfoArgument
                using(Profiler.BeginZone(filePath:"Native Proc", lineNumber:0, memberName:nativeProc.Name))
                    return nativeProc.Call(context, src, usr, new(arguments));
                // ReSharper restore ExplicitCallerInfoArgument
            }

            var state = proc.CreateState(context, src, usr, new DreamProcArguments(arguments));
            context.PushProcState(state);
            return context.Resume();
        }

        [MustDisposeResource]
        public static DreamValue Run(string name, Func<AsyncNativeProc.AsyncNativeProcState, Task<DreamValue>> anonymousFunc) {
            var context = new DreamThread(name);
            var state = AsyncNativeProc.CreateAnonymousState(context, anonymousFunc);

            context.PushProcState(state);
            return context.Resume();
        }

        [MustDisposeResource]
        public DreamValue Resume() {
            return ReentrantResume(null, out _);
        }

        /// <summary>
        /// Resume this thread re-entrantly.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This function is suitable for executing from inside a running opcode handler if
        /// <paramref name="untilState"/> is provided.
        /// </para>
        /// Ownership of the return value will be transferred to the caller, so be sure to call <see cref="DreamValue.DecRef"/>.
        /// </remarks>
        /// <param name="untilState">
        /// If not null, only continue running until this proc state gets returned into.
        /// Note that if used, the parent proc will not have its <see cref="ProcState.ReturnedInto"/> called.
        /// </param>
        /// <param name="resultStatus">
        /// The proc result status that caused this resume to return.
        /// </param>
        /// <returns>The return value of the last proc to return.</returns>
        [MustDisposeResource]
        public DreamValue ReentrantResume(ProcState? untilState, out ProcStatus resultStatus) {
            try {
                var executing = CurrentlyExecuting.Value!;
                if (executing.Count == 0)
                    _sliceStart = System.Diagnostics.Stopwatch.GetTimestamp();
                executing.Push(this);
                while (_current != null) {
                    ProcStatus status;
                    try {
                        #if TOOLS
                        // Checked first: building the zone's name and location allocates on every resume
                        if (Profiler.IsActivated() && _current.TracyZoneId is null && _current.Proc != null) {
                            var location =_current.TracyLocationId;
                            var procpath = (_current.Proc.OwningType.Path.Equals("/") ? "/proc/" : _current.Proc.OwningType.Path+"/") +_current.Proc.Name;
                            // ReSharper disable ExplicitCallerInfoArgument
                            _current.TracyZoneId = Profiler.BeginZone(filePath: location.SourceFile, lineNumber: location.Line, memberName: procpath);
                            // ReSharper restore ExplicitCallerInfoArgument
                        }
                        #endif
                        // _current.Resume may mutate our state!!!
                        status = _current.Resume();
                    } catch (DMError dmError) {
                        if (_current == null) {
                            // This happens if a ReentrantResume cancelled, it will have already torn down the stack.
                            // Just bail and do nothing else.
                            resultStatus = ProcStatus.Cancelled;
                            return default;
                        }

                        // The debugger stops before the cancel, while the stack can still be read
                        IoCManager.Resolve<IDreamDebugManager>().HandleException(this, dmError);
                        CancelAll();
                        HandleException(dmError, debuggerDone: true);
                        status = ProcStatus.Cancelled;
                    } catch (Exception exception) {
                        if (TryCatchException(exception)) continue;
                        HandleException(exception);
                        RuntimeErrors++;
                        status = ProcStatus.Returned;
                    }

                    switch (status) {
                        // The entire Thread is stopping
                        case ProcStatus.Cancelled:
                            #if TOOLS
                            if (_current.TracyZoneId is not null) {
                                _current.TracyZoneId.Value.Dispose();
                                _current.TracyZoneId = null;
                            }
                            #endif

                            var current = _current;
                            _current = null;

                            #if TOOLS
                            foreach (var s in _stack) {
                                if (s.TracyZoneId is null)
                                    continue;
                                s.TracyZoneId.Value.Dispose();
                                s.TracyZoneId = null;
                            }
                            #endif

                            _stack.Clear();
                            resultStatus = status;
                            return current.Result;

                        // Our top-most proc just returned a value
                        case ProcStatus.Returned:
                            var returned = _current.Result;
                            returned.IncRef();
                            PopProcState();

                            // If our stack is empty, the context has finished execution
                            // so we can return the result to our native caller
                            if (_current == null || _current == untilState) {
                                resultStatus = status;
                                return returned;
                            }

                            // ... otherwise we just push the return value onto the dm caller's stack
                            _current.ReturnedInto(returned);
                            returned.DecRef();
                            break;

                        // The context is done executing for now
                        case ProcStatus.Deferred:
                            #if TOOLS
                            if (_current.TracyZoneId is not null) {
                                _current.TracyZoneId.Value.Dispose();
                                _current.TracyZoneId = null;
                            }

                            foreach (var s in _stack) {
                                if (s.TracyZoneId is null)
                                    continue;
                                s.TracyZoneId.Value.Dispose();
                                s.TracyZoneId = null;
                            }
                            #endif
                            // We return the current return value here even though it may not be the final result
                            resultStatus = status;
                            return _current.Result;

                        // Our top-most proc just called a function
                        // This means _current has changed!
                        case ProcStatus.Called:
                            // Nothing to do. The loop will call into _current.Resume for us.
                            break;
                    }
                }
            } finally {
                if (CurrentlyExecuting.Value!.Pop() != this) {
                    throw new InvalidOperationException("DreamThread stack corrupted");
                }
            }

            throw new InvalidOperationException();
        }

        public void PushProcState(ProcState state) {
            if (_stack.Count >= MaxStackDepth) {
                throw new DMError("stack depth limit reached");
            }

            if (state.WaitFor == false) {
                _syncCount++;
            }

            if (_current != null) {
                _stack.Push(_current);
            }

            state.Caller = _current;
            _current = state;
        }

        public void PopProcState(bool dispose = true) {
            #if TOOLS
            if (_current?.TracyZoneId is not null) {
                _current.TracyZoneId.Value.Dispose();
                _current.TracyZoneId = null;
            }
            #endif

            if (_current?.WaitFor == false) {
                _syncCount--;
            }

            // Maybe a bit of a hack? If the state got deferred to another thread it shouldn't be disposed.
            if (dispose && _current?.Thread == this) {
                _current.Dispose();
            }

            if (!_stack.TryPop(out _current)) {
                _current = null;
            }
        }

        public int CountStackReferences(DreamObject dreamObject) {
            var count = CountStackReferences(_current, dreamObject);

            foreach (var state in _stack) {
                count += CountStackReferences(state, dreamObject);
            }

            return count;
        }

        public int CountActiveArgumentStackReferences(DreamObject dreamObject) {
            var count = CountActiveArgumentStackReferences(_current, dreamObject);

            foreach (var state in _stack) {
                count += CountActiveArgumentStackReferences(state, dreamObject);
            }

            return count;
        }

        public int CountInactiveStackReferences(DreamObject dreamObject) {
            var count = CountInactiveStackReferences(_current, dreamObject);

            foreach (var state in _stack) {
                count += CountInactiveStackReferences(state, dreamObject);
            }

            return count;
        }

        public string DescribeReferences(DreamObject dreamObject) {
            var builder = new StringBuilder();
            AppendReferenceDescription(builder, "current", _current, dreamObject);

            var index = 0;
            foreach (var state in _stack) {
                AppendReferenceDescription(builder, $"stack[{index++}]", state, dreamObject);
            }

            return builder.ToString();
        }

        private static int CountStackReferences(ProcState? state, DreamObject dreamObject) {
            if (state == null)
                return 0;

            var count = 0;
            if (state.ResultReferences(dreamObject))
                count++;

            if (state is DMProcState dmProcState)
                count += dmProcState.CountStackReferences(dreamObject);

            return count;
        }

        private static int CountActiveArgumentStackReferences(ProcState? state, DreamObject dreamObject) {
            if (state is not DMProcState dmProcState)
                return 0;

            return dmProcState.CountActiveArgumentStackReferences(dreamObject);
        }

        private static int CountInactiveStackReferences(ProcState? state, DreamObject dreamObject) {
            if (state is not DMProcState dmProcState)
                return 0;

            return dmProcState.CountFrameReferences(dreamObject).InactiveStack;
        }

        private static void AppendReferenceDescription(StringBuilder builder, string name, ProcState? state, DreamObject dreamObject) {
            if (state == null)
                return;

            var result = state.ResultReferences(dreamObject) ? 1 : 0;
            if (state is DMProcState dmProcState) {
                var refs = dmProcState.CountFrameReferences(dreamObject);
                builder.Append(' ');
                builder.Append(name);
                builder.Append("={proc=");
                builder.Append(state.Proc);
                builder.Append(",args=");
                builder.Append(refs.Arguments);
                builder.Append(",locals=");
                builder.Append(refs.Locals);
                builder.Append(",activeStack=");
                builder.Append(refs.ActiveStack);
                builder.Append(",inactiveStack=");
                builder.Append(refs.InactiveStack);
                builder.Append(",src=");
                builder.Append(refs.Instance);
                builder.Append(",usr=");
                builder.Append(refs.Usr);
                builder.Append(",result=");
                builder.Append(refs.Result);
                builder.Append('}');
            } else if (result != 0) {
                builder.Append(' ');
                builder.Append(name);
                builder.Append("={proc=");
                builder.Append(state.Proc);
                builder.Append(",result=1}");
            }
        }

        // Used by implementations of DreamProc::InternalContinue to defer execution to be resumed later.
        // This function may mutate `ProcState.Thread` on any of the states within this DreamThread's call stack
        public ProcStatus HandleDefer() {
            // When there are no `WaitFor = false` procs in our stack, just use the current thread
            if (_syncCount <= 0) {
                return ProcStatus.Deferred;
            }

            // Move over all stacks up to and including the first with `WaitFor = false` to a new DreamThread
            Stack<ProcState> newStackReversed = new();

            // `WaitFor = true` frames
            while (_current is not null && _current.WaitFor) {
                newStackReversed.Push(_current);
                PopProcState(dispose: false); // Dont dispose; this proc state is just being moved to another thread.
            }

            // `WaitFor = false` frame
            if(_current == null) throw new InvalidOperationException();
            newStackReversed.Push(_current);
            PopProcState(dispose: false);

            DreamThread newThread = new DreamThread("deferred");
            foreach (var frame in newStackReversed) {
                frame.Thread = newThread;
                newThread.PushProcState(frame);
            }

            // Our returning proc state is expected to be on the stack at this point, so put it back
            // For this small moment, the proc state will be on both threads.
            PushProcState(newStackReversed.Peek());

            return ProcStatus.Returned;
        }

        public void AppendStackTrace(StringBuilder builder) {
            builder.Append("   ");
            if(_current is null)
            {
                builder.Append("(init)...");
            }
            else {
                _current.AppendStackFrame(builder);
            }
            builder.AppendLine();

            foreach (var frame in _stack) {
                builder.Append("   ");
                frame.AppendStackFrame(builder);
                builder.AppendLine();
            }
        }

        public void CancelAll() {
            _current?.Cancel();

            foreach (var state in _stack) {
                state.Cancel();
            }
        }

        private void HandleException(Exception exception, bool debuggerDone = false) {
            if (!debuggerDone)
                IoCManager.Resolve<IDreamDebugManager>().HandleException(this, exception);
            _current?.Cancel();

            var dreamMan = IoCManager.Resolve<DreamManager>();

            ErrorMessageBuilder.Clear();
            ErrorMessageBuilder.AppendLine($"Exception occurred: {exception.Message}");

            ErrorMessageBuilder.AppendLine("=DM StackTrace=");
            AppendStackTrace(ErrorMessageBuilder);
            ErrorMessageBuilder.AppendLine();

            #if DEBUG
                    ErrorMessageBuilder.AppendLine("=C# StackTrace=");
                    ErrorMessageBuilder.AppendLine(exception.ToString());
                    ErrorMessageBuilder.AppendLine();
            #else
                    if (exception is not DMException) {
                        ErrorMessageBuilder.AppendLine("=C# StackTrace=");
                        ErrorMessageBuilder.AppendLine(exception.ToString());
                        ErrorMessageBuilder.AppendLine();
                    }
            #endif

            var msg = ErrorMessageBuilder.ToString();

            // Instantiate an /exception and invoke world.Error()
            string file = string.Empty;
            int line = 0;
            if(_current is DMProcState dmProc) { // TODO: Cope with the other ProcStates
                var source = dmProc.GetCurrentSource();
                file = source.Item1;
                line = source.Item2;
            }

            var worldTreeEntry = dreamMan.WorldInstance.Deleted ? null : dreamMan.WorldInstance.ObjectDefinition.TreeEntry;
            bool inWorldError = worldTreeEntry != null && _current?.Proc?.OwningType == worldTreeEntry && _current.Proc.Name == "Error";
            if (!inWorldError && _stack.Count > 0) {
                //if we're not directly in /world.Error, check the stack
                var top = _stack.ElementAt(_stack.Count - 1); //only the top of the stack can be /world/Error
                inWorldError = worldTreeEntry != null && top.Proc?.OwningType == worldTreeEntry && top.Proc?.Name == "Error";
            }

            dreamMan.HandleException(exception, msg, file, line, inWorldError: inWorldError);
        }

        public IEnumerable<ProcState> InspectStack() {
            if (_current is not null) {
                yield return _current;
            }

            foreach (var entry in _stack) {
                yield return entry;
            }
        }

        public static IEnumerable<DreamThread> InspectExecutingThreads() {
            return CurrentlyExecuting.Value!.Concat(CurrentlyExecuting.Values.SelectMany(x => x));
        }

        private bool TryCatchException(Exception exception) {
            if (!InspectStack().Any(x => x.IsCatching())) return false;

            while (_current != null && !_current.IsCatching()) {
                PopProcState();
            }

            _current?.CatchException(exception);
            return true;
        }
    }
}
