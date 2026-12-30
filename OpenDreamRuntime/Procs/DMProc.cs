using System.Buffers;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.CompilerServices;
using System.Text;
using DMCompiler.Bytecode;
using DMCompiler.DM;
using DMCompiler.Json;
using JetBrains.Annotations;
using OpenDreamRuntime.Map;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs.DebugAdapter;
using OpenDreamRuntime.Resources;
using OpenDreamShared.Dream;
using Robust.Shared.Log;
using Robust.Shared.Utility;

namespace OpenDreamRuntime.Procs;

public sealed class DMProc : DreamProc {
    /// <summary>__od_proc_profile(): when on, each resume adds its time to its proc (self time, natives included)</summary>
    public static bool ProfileOn;
    public static long ProfileNested;
    public static readonly List<DMProc> ProfiledProcs = new();
    private static long _profileStart, _profileEnd;

    /// <summary>How long the profile ran, or runs</summary>
    public static TimeSpan ProfileElapsed =>
        _profileStart == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(_profileStart, ProfileOn ? Stopwatch.GetTimestamp() : _profileEnd);

    /// <summary>Clears the times and starts</summary>
    public static void StartProfile() {
        foreach (var proc in ProfiledProcs) {
            proc.ProfileTicks = 0;
            proc.ProfileResumes = 0;
        }

        ProfiledProcs.Clear();
        _profileStart = Stopwatch.GetTimestamp();
        ProfileOn = true;
    }

    /// <summary>The times stay until the next start</summary>
    public static void StopProfile() {
        if (!ProfileOn)
            return;

        ProfileOn = false;
        _profileEnd = Stopwatch.GetTimestamp();
    }

    public long ProfileTicks;
    public long ProfileResumes;

    public readonly byte[] Bytecode;

    /// <summary>How many keys the lists this proc fills with L[key] = value reach, to make the next ones that size</summary>
    public readonly DreamList.AssocSizeHint ListSizeHint = new();

    public readonly bool IsNullProc;
    /// <summary>Whether this is DMStandard's Del(), which does the actual deleting</summary>
    public bool IsDefaultDel;
    public IReadOnlyList<LocalVariableJson> LocalNames { get; }
    public readonly List<SourceInfoJson> SourceInfo;
    public readonly int LocalCount;

    public readonly AtomManager AtomManager;
    public readonly DreamManager DreamManager;
    public readonly DreamRefManager RefManager;
    public readonly ProcScheduler ProcScheduler;
    public readonly IDreamMapManager DreamMapManager;
    public readonly IDreamDebugManager DreamDebugManager;
    public readonly DreamResourceManager DreamResourceManager;
    public readonly DreamObjectTree ObjectTree;
    public readonly ServerVerbSystem? VerbSystem;

    private readonly int _maxStackSize;
    public int MaxStackSize => _maxStackSize;

    public DMProc(int id, TreeEntry owningType, ProcDefinitionJson json, string? name, DreamManager dreamManager, DreamRefManager refManager, AtomManager atomManager, IDreamMapManager dreamMapManager, IDreamDebugManager dreamDebugManager, DreamResourceManager dreamResourceManager, DreamObjectTree objectTree, ProcScheduler procScheduler, ServerVerbSystem? verbSystem)
        : base(id, owningType, name ?? json.Name, null, json.Attributes, GetArgumentNames(json), GetArgumentTypes(json), json.VerbSrc, json.VerbName, json.VerbCategory, json.VerbDesc, json.Invisibility, json.IsVerb) {
        Bytecode = json.Bytecode ?? [];
        ArgumentsExcludingUsr = json.Arguments?.Select(a => a.ExcludesUsr).ToArray();
        ArgumentsIn = json.Arguments?.Select(a => a.In).ToArray();
        ArgumentRanges = json.Arguments?.Select(a => a.Range).ToArray();
        VerbSrcRange = json.VerbSrcRange;
        ArgumentsNotMenuTarget = json.Arguments?.Select(a => a.NotMenuTarget).ToArray();
        LocalNames = json.Locals ?? [];
        SourceInfo = json.SourceInfo;
        LocalCount = json.MaxVariableId;
        _maxStackSize = json.MaxStackSize;
        IsNullProc = CheckIfNullProc();

        AtomManager = atomManager;
        DreamManager = dreamManager;
        RefManager = refManager;
        ProcScheduler = procScheduler;
        DreamMapManager = dreamMapManager;
        DreamDebugManager = dreamDebugManager;
        DreamResourceManager = dreamResourceManager;
        ObjectTree = objectTree;
        VerbSystem = verbSystem;
    }

    public (string Source, int Line) GetSourceAtOffset(int offset) {
        if(SourceInfo.Count == 0)
            return ("<No Source Attached>",0);

        SourceInfoJson current = SourceInfo[0];
        string source = GetSourceFileName(current.File);

        foreach (var next in SourceInfo) {
            if (next.Offset > offset)
                break;

            current = next;
            if (current.File != null)
                source = GetSourceFileName(current.File);
        }

        return (source, current.Line);
    }

    private string GetSourceFileName(int? fileId) {
        if (fileId is null || fileId < 0 || fileId >= ObjectTree.Strings.Count)
            return "<No Source Attached>";

        return ObjectTree.Strings[fileId.Value];
    }

    /// <summary>
    /// Checks if the given bytecode offset is the first on a line of the source code
    /// </summary>
    public bool IsOnLineChange(int offset) {
        foreach (var sourceInfo in SourceInfo) {
            if (sourceInfo.Offset == offset)
                return true;
        }

        return false;
    }

    public bool TryGetOffsetAtSource(string source, int line, out int offset) {
        string? currentSource = null;

        int i = 0;
        do {
            var current = SourceInfo[i++];

            if (current.File != null)
                currentSource = ObjectTree.Strings[current.File.Value];

            if (currentSource == source && current.Line == line) {
                offset = current.Offset;
                return true;
            }
        } while (i < SourceInfo.Count);

        offset = 0;
        return false;
    }

    public override ProcState CreateState(DreamThread thread, DreamObject? src, DreamObject? usr, [HandlesResourceDisposal] DreamProcArguments arguments) {
        if (IsNullProc) {
            if (IsDefaultDel)
                src?.DefaultDel();

            if (!NullProcState.Pool.TryPop(out var nullState)) {
                nullState = new NullProcState();
            }

            nullState.Initialize(this);
            arguments.Dispose();
            return nullState;
        }

        if (!DMProcState.Pool.TryPop(out var state)) {
            state = new DMProcState();
        }

        state.Initialize(this, thread, _maxStackSize, src, usr, arguments);
        return state;
    }

    private bool CheckIfNullProc() {
        // We check for two possible patterns, entirely empty procs or pushing and returning self.
        if (Bytecode.Length == 0 || Bytecode is [(byte)DreamProcOpcode.PushReferenceValue, 0x01, (byte)DreamProcOpcode.Return])
            return true;

        return false;
    }

    private static List<string> GetArgumentNames(ProcDefinitionJson json) {
        if (json.Arguments == null) {
            return new();
        } else {
            var argumentNames = new List<string>(json.Arguments.Count);
            argumentNames.AddRange(json.Arguments.Select(a => a.Name).ToArray());
            return argumentNames;
        }
    }

    private static List<DreamValueType>? GetArgumentTypes(ProcDefinitionJson json) {
        if (json.Arguments == null) {
            return null;
        } else {
            var argumentTypes = new List<DreamValueType>(json.Arguments.Count);
            argumentTypes.AddRange(json.Arguments.Select(a => (DreamValueType)a.Type));
            return argumentTypes;
        }
    }
}

public sealed class NullProcState : ProcState {
    public static readonly Stack<NullProcState> Pool = new();

    public override DreamProc? Proc => _proc;

    #if TOOLS
    public override (string SourceFile, int Line) TracyLocationId => ("<NO-OP>",0);
    #endif

    private DreamProc? _proc;

    public override ProcStatus Resume() {
        return ProcStatus.Returned; // do nothing heehoo
    }

    // A stack trace with this frame must not throw: the error being reported would be lost and the tick stopped
    public override void AppendStackFrame(StringBuilder builder) {
        if (_proc == null) {
            builder.Append("<empty proc>");
            return;
        }

        if (_proc.OwningType.Path != "/") {
            builder.Append(_proc.OwningType);
            builder.Append('/');
        }

        builder.Append(_proc.Name);
    }

    public void Initialize(DMProc proc) {
        _proc = proc;
    }

    public override void Dispose() {
        base.Dispose();
        _proc = null;
        Pool.Push(this);
    }

    public override ReadOnlySpan<DreamValue> GetArguments() {
        throw new InvalidOperationException();
    }

    public override void SetArgument(int id, DreamValue value) {
        throw new InvalidOperationException();
    }
}

public sealed class DMProcState : ProcState {
    private delegate ProcStatus OpcodeHandler(DMProcState state);

    public static readonly Stack<DMProcState> Pool = new();

    private const int NoTryCatchVar = -1;

    #region Opcode Handlers

    //Human-readable friendly version, which will be converted to a more efficient lookup at runtime.
    private static readonly Dictionary<DreamProcOpcode, OpcodeHandler> OpcodeHandlers = new() {
        {DreamProcOpcode.BitShiftLeft, DMOpcodeHandlers.BitShiftLeft},
        {DreamProcOpcode.PushType, DMOpcodeHandlers.PushType},
        {DreamProcOpcode.PushString, DMOpcodeHandlers.PushString},
        {DreamProcOpcode.FormatString, DMOpcodeHandlers.FormatString},
        {DreamProcOpcode.SwitchCaseRange, DMOpcodeHandlers.SwitchCaseRange},
        {DreamProcOpcode.PushReferenceValue, DMOpcodeHandlers.PushReferenceValue},
        {DreamProcOpcode.Add, DMOpcodeHandlers.Add},
        {DreamProcOpcode.Assign, DMOpcodeHandlers.Assign},
        {DreamProcOpcode.Call, DMOpcodeHandlers.Call},
        {DreamProcOpcode.MultiplyReference, DMOpcodeHandlers.MultiplyReference},
        {DreamProcOpcode.JumpIfFalse, DMOpcodeHandlers.JumpIfFalse},
        {DreamProcOpcode.CreateStrictAssociativeList, DMOpcodeHandlers.CreateStrictAssociativeList},
        {DreamProcOpcode.Jump, DMOpcodeHandlers.Jump},
        {DreamProcOpcode.CompareEquals, DMOpcodeHandlers.CompareEquals},
        {DreamProcOpcode.Return, DMOpcodeHandlers.Return},
        {DreamProcOpcode.PushNull, DMOpcodeHandlers.PushNull},
        {DreamProcOpcode.Subtract, DMOpcodeHandlers.Subtract},
        {DreamProcOpcode.CompareLessThan, DMOpcodeHandlers.CompareLessThan},
        {DreamProcOpcode.CompareGreaterThan, DMOpcodeHandlers.CompareGreaterThan},
        {DreamProcOpcode.BooleanAnd, DMOpcodeHandlers.BooleanAnd},
        {DreamProcOpcode.BooleanNot, DMOpcodeHandlers.BooleanNot},
        {DreamProcOpcode.DivideReference, DMOpcodeHandlers.DivideReference},
        {DreamProcOpcode.Negate, DMOpcodeHandlers.Negate},
        {DreamProcOpcode.Modulus, DMOpcodeHandlers.Modulus},
        {DreamProcOpcode.Append, DMOpcodeHandlers.Append},
        {DreamProcOpcode.AppendNoPush, DMOpcodeHandlers.AppendNoPush},
        {DreamProcOpcode.CreateRangeEnumerator, DMOpcodeHandlers.CreateRangeEnumerator},
        {DreamProcOpcode.Input, DMOpcodeHandlers.Input},
        {DreamProcOpcode.CompareLessThanOrEqual, DMOpcodeHandlers.CompareLessThanOrEqual},
        {DreamProcOpcode.CreateAssociativeList, DMOpcodeHandlers.CreateAssociativeList},
        {DreamProcOpcode.Remove, DMOpcodeHandlers.Remove},
        {DreamProcOpcode.DeleteObject, DMOpcodeHandlers.DeleteObject},
        {DreamProcOpcode.PushResource, DMOpcodeHandlers.PushResource},
        {DreamProcOpcode.CreateList, DMOpcodeHandlers.CreateList},
        {DreamProcOpcode.CallStatement, DMOpcodeHandlers.CallStatement},
        {DreamProcOpcode.BitAnd, DMOpcodeHandlers.BitAnd},
        {DreamProcOpcode.CompareNotEquals, DMOpcodeHandlers.CompareNotEquals},
        {DreamProcOpcode.PushProc, DMOpcodeHandlers.PushProc},
        {DreamProcOpcode.Divide, DMOpcodeHandlers.Divide},
        {DreamProcOpcode.Multiply, DMOpcodeHandlers.Multiply},
        {DreamProcOpcode.BitXorReference, DMOpcodeHandlers.BitXorReference},
        {DreamProcOpcode.BitXor, DMOpcodeHandlers.BitXor},
        {DreamProcOpcode.BitOr, DMOpcodeHandlers.BitOr},
        {DreamProcOpcode.BitNot, DMOpcodeHandlers.BitNot},
        {DreamProcOpcode.Combine, DMOpcodeHandlers.Combine},
        {DreamProcOpcode.CreateObject, DMOpcodeHandlers.CreateObject},
        {DreamProcOpcode.BooleanOr, DMOpcodeHandlers.BooleanOr},
        {DreamProcOpcode.CreateMultidimensionalList, DMOpcodeHandlers.CreateMultidimensionalList},
        {DreamProcOpcode.CompareGreaterThanOrEqual, DMOpcodeHandlers.CompareGreaterThanOrEqual},
        {DreamProcOpcode.SwitchCase, DMOpcodeHandlers.SwitchCase},
        {DreamProcOpcode.Mask, DMOpcodeHandlers.Mask},
        {DreamProcOpcode.Error, DMOpcodeHandlers.Error},
        {DreamProcOpcode.IsInList, DMOpcodeHandlers.IsInList},
        {DreamProcOpcode.PushFloat, DMOpcodeHandlers.PushFloat},
        {DreamProcOpcode.PushFloatAssign, DMOpcodeHandlers.PushFloatAssign},
        {DreamProcOpcode.NPushFloatAssign, DMOpcodeHandlers.NPushFloatAssign},
        {DreamProcOpcode.ModulusReference, DMOpcodeHandlers.ModulusReference},
        {DreamProcOpcode.CreateListEnumerator, DMOpcodeHandlers.CreateListEnumerator},
        {DreamProcOpcode.Enumerate, DMOpcodeHandlers.Enumerate},
        {DreamProcOpcode.EnumerateAssoc, DMOpcodeHandlers.EnumerateAssoc},
        {DreamProcOpcode.DestroyEnumerator, DMOpcodeHandlers.DestroyEnumerator},
        {DreamProcOpcode.Browse, DMOpcodeHandlers.Browse},
        {DreamProcOpcode.BrowseResource, DMOpcodeHandlers.BrowseResource},
        {DreamProcOpcode.OutputControl, DMOpcodeHandlers.OutputControl},
        {DreamProcOpcode.BitShiftRight, DMOpcodeHandlers.BitShiftRight},
        {DreamProcOpcode.CreateFilteredListEnumerator, DMOpcodeHandlers.CreateFilteredListEnumerator},
        {DreamProcOpcode.Power, DMOpcodeHandlers.Power},
        {DreamProcOpcode.Prompt, DMOpcodeHandlers.Prompt},
        {DreamProcOpcode.Link, DMOpcodeHandlers.Link},
        {DreamProcOpcode.Ftp, DMOpcodeHandlers.Ftp},
        {DreamProcOpcode.Initial, DMOpcodeHandlers.Initial},
        {DreamProcOpcode.AsType, DMOpcodeHandlers.AsType},
        {DreamProcOpcode.IsType, DMOpcodeHandlers.IsType},
        {DreamProcOpcode.LocateCoord, DMOpcodeHandlers.LocateCoord},
        {DreamProcOpcode.Locate, DMOpcodeHandlers.Locate},
        {DreamProcOpcode.IsNull, DMOpcodeHandlers.IsNull},
        {DreamProcOpcode.Spawn, DMOpcodeHandlers.Spawn},
        {DreamProcOpcode.OutputReference, DMOpcodeHandlers.OutputReference},
        {DreamProcOpcode.Output, DMOpcodeHandlers.Output},
        {DreamProcOpcode.Pop, DMOpcodeHandlers.Pop},
        {DreamProcOpcode.Prob, DMOpcodeHandlers.Prob},
        {DreamProcOpcode.IsSaved, DMOpcodeHandlers.IsSaved},
        {DreamProcOpcode.PickUnweighted, DMOpcodeHandlers.PickUnweighted},
        {DreamProcOpcode.PickWeighted, DMOpcodeHandlers.PickWeighted},
        {DreamProcOpcode.Increment, DMOpcodeHandlers.Increment},
        {DreamProcOpcode.Decrement, DMOpcodeHandlers.Decrement},
        {DreamProcOpcode.PreIncrement, DMOpcodeHandlers.PreIncrement},
        {DreamProcOpcode.PreDecrement, DMOpcodeHandlers.PreDecrement},
        {DreamProcOpcode.CompareEquivalent, DMOpcodeHandlers.CompareEquivalent},
        {DreamProcOpcode.CompareNotEquivalent, DMOpcodeHandlers.CompareNotEquivalent},
        {DreamProcOpcode.Throw, DMOpcodeHandlers.Throw},
        {DreamProcOpcode.IsInRange, DMOpcodeHandlers.IsInRange},
        {DreamProcOpcode.MassConcatenation, DMOpcodeHandlers.MassConcatenation},
        {DreamProcOpcode.CreateTypeEnumerator, DMOpcodeHandlers.CreateTypeEnumerator},
        {DreamProcOpcode.PushGlobalVars, DMOpcodeHandlers.PushGlobalVars},
        {DreamProcOpcode.ModulusModulus, DMOpcodeHandlers.ModulusModulus},
        {DreamProcOpcode.ModulusModulusReference, DMOpcodeHandlers.ModulusModulusReference},
        {DreamProcOpcode.AssignInto, DMOpcodeHandlers.AssignInto},
        {DreamProcOpcode.JumpIfNull, DMOpcodeHandlers.JumpIfNull},
        {DreamProcOpcode.JumpIfNullNoPop, DMOpcodeHandlers.JumpIfNullNoPop},
        {DreamProcOpcode.JumpIfTrueReference, DMOpcodeHandlers.JumpIfTrueReference},
        {DreamProcOpcode.JumpIfFalseReference, DMOpcodeHandlers.JumpIfFalseReference},
        {DreamProcOpcode.DereferenceField, DMOpcodeHandlers.DereferenceField},
        {DreamProcOpcode.DereferenceIndex, DMOpcodeHandlers.DereferenceIndex},
        {DreamProcOpcode.IndexRefWithString, DMOpcodeHandlers.IndexRefWithString},
        {DreamProcOpcode.DereferenceCall, DMOpcodeHandlers.DereferenceCall},
        {DreamProcOpcode.PopReference, DMOpcodeHandlers.PopReference},
        {DreamProcOpcode.BitShiftLeftReference,DMOpcodeHandlers.BitShiftLeftReference},
        {DreamProcOpcode.BitShiftRightReference, DMOpcodeHandlers.BitShiftRightReference},
        {DreamProcOpcode.Try, DMOpcodeHandlers.Try},
        {DreamProcOpcode.TryNoValue, DMOpcodeHandlers.TryNoValue},
        {DreamProcOpcode.EndTry, DMOpcodeHandlers.EndTry},
        {DreamProcOpcode.Gradient, DMOpcodeHandlers.Gradient},
        {DreamProcOpcode.Sin, DMOpcodeHandlers.Sin},
        {DreamProcOpcode.Cos, DMOpcodeHandlers.Cos},
        {DreamProcOpcode.Tan, DMOpcodeHandlers.Tan},
        {DreamProcOpcode.ArcSin, DMOpcodeHandlers.ArcSin},
        {DreamProcOpcode.ArcCos, DMOpcodeHandlers.ArcCos},
        {DreamProcOpcode.ArcTan, DMOpcodeHandlers.ArcTan},
        {DreamProcOpcode.ArcTan2, DMOpcodeHandlers.ArcTan2},
        {DreamProcOpcode.Sqrt, DMOpcodeHandlers.Sqrt},
        {DreamProcOpcode.Log, DMOpcodeHandlers.Log},
        {DreamProcOpcode.LogE, DMOpcodeHandlers.LogE},
        {DreamProcOpcode.Abs, DMOpcodeHandlers.Abs},
        {DreamProcOpcode.EnumerateNoAssign, DMOpcodeHandlers.EnumerateNoAssign},
        {DreamProcOpcode.GetStep, DMOpcodeHandlers.GetStep},
        {DreamProcOpcode.Length, DMOpcodeHandlers.Length},
        {DreamProcOpcode.GetDir, DMOpcodeHandlers.GetDir},
        {DreamProcOpcode.DebuggerBreakpoint, DMOpcodeHandlers.DebuggerBreakpoint},
        {DreamProcOpcode.Rgb, DMOpcodeHandlers.Rgb},
        {DreamProcOpcode.Animate, DMOpcodeHandlers.Animate},
        // Peephole optimizer opcode handlers
        {DreamProcOpcode.NullRef, DMOpcodeHandlers.NullRef},
        {DreamProcOpcode.AssignNoPush, DMOpcodeHandlers.AssignNoPush},
        {DreamProcOpcode.PushRefAndDereferenceField, DMOpcodeHandlers.PushReferenceAndDereferenceField},
        {DreamProcOpcode.PushNRefs, DMOpcodeHandlers.PushNRefs},
        {DreamProcOpcode.RaiseValue, DMOpcodeHandlers.RaiseValue},
        {DreamProcOpcode.CreateAssociativeListMasked, DMOpcodeHandlers.CreateAssociativeListMasked},
        {DreamProcOpcode.LoadResource, DMOpcodeHandlers.LoadResource},
        {DreamProcOpcode.PushNFloats, DMOpcodeHandlers.PushNFloats},
        {DreamProcOpcode.PushNStrings, DMOpcodeHandlers.PushNStrings},
        {DreamProcOpcode.PushNResources, DMOpcodeHandlers.PushNResources},
        {DreamProcOpcode.PushStringFloat, DMOpcodeHandlers.PushStringFloat},
        {DreamProcOpcode.SwitchOnFloat, DMOpcodeHandlers.SwitchOnFloat},
        {DreamProcOpcode.SwitchOnString, DMOpcodeHandlers.SwitchOnString},
        {DreamProcOpcode.Compare, DMOpcodeHandlers.Compare},
        {DreamProcOpcode.JumpIfReferenceFalse, DMOpcodeHandlers.JumpIfReferenceFalse},
        {DreamProcOpcode.PushNOfStringFloats, DMOpcodeHandlers.PushNOfStringFloat},
        {DreamProcOpcode.CreateListNFloats, DMOpcodeHandlers.CreateListNFloats},
        {DreamProcOpcode.CreateListNStrings, DMOpcodeHandlers.CreateListNStrings},
        {DreamProcOpcode.CreateListNRefs, DMOpcodeHandlers.CreateListNRefs},
        {DreamProcOpcode.CreateListNResources, DMOpcodeHandlers.CreateListNResources},
        {DreamProcOpcode.IsTypeDirect, DMOpcodeHandlers.IsTypeDirect},
        {DreamProcOpcode.ReturnReferenceValue, DMOpcodeHandlers.ReturnReferenceValue},
        {DreamProcOpcode.ReturnFloat, DMOpcodeHandlers.ReturnFloat},
        {DreamProcOpcode.PushModifiedType, DMOpcodeHandlers.PushModifiedType}
    };

    public static readonly unsafe delegate*<DMProcState, ProcStatus>[] OpcodeHandlersTable;

    #endregion

    public DreamManager DreamManager => _proc.DreamManager;
    public ProcScheduler ProcScheduler => _proc.ProcScheduler;
    public IDreamDebugManager DebugManager => _proc.DreamDebugManager;

    public readonly IDreamValueEnumerator?[] Enumerators = new IDreamValueEnumerator?[16];

    public int ProgramCounter => _pc;
    public override DMProc Proc => _proc;

    public DreamObjectCallee CalleeObject { get {
            if(Thread is null)
                throw new InvalidOperationException("Attempted to get the callee of a disposed proc");
            _callee ??= DreamObjectCallee.FromDMProcState(this);

            return _callee;
        } }

#if TOOLS
    public override (string SourceFile, int Line) TracyLocationId => _proc.GetSourceAtOffset(_pc+1);
#endif

    private DMProc _proc = default!;
    private DreamObjectCallee? _callee;
    private bool _firstResume = true;
    private int _pc;
    private readonly Stack<int> _catchPosition = new();
    private readonly Stack<int> _catchVarIndex = new();
    private readonly Stack<int> _catchStackIndex = new();
    private readonly Stack<(int Start, int Count)> _activeArgumentStackRanges = new();
    private ProcArgsList? _argsList;

    /// <summary>
    /// Storage for the arguments of a call with named arguments or arglist(). The callee copies them before this
    /// state makes another call (DreamProcArguments is a ref struct), so one buffer for each state is enough.
    /// </summary>
    private DreamValue[] _namedArgumentBuffer = [];

    private Span<DreamValue> RentNamedArguments(int length) {
        if (_namedArgumentBuffer.Length < length)
            _namedArgumentBuffer = new DreamValue[Math.Max(length, 8)];

        var span = _namedArgumentBuffer.AsSpan(0, length);
        span.Fill(DreamValue.Null);
        return span;
    }
    private static readonly int SlowProcLogMs = int.TryParse(Environment.GetEnvironmentVariable("OPENDREAM_SLOW_PROC_MS"), out var slowProcMs) ? slowProcMs : 0;
    private static long _nextSlowProcLogTick;

    /// Contains both arguments (at index 0) and local vars (at index ArgumentCount)
    private readonly DreamValue[] _localVariables = new DreamValue[256];

    /// Static initializer for maintainer friendly OpcodeHandlers to performance friendly _opcodeHandlers
    static unsafe DMProcState() {
        int maxOpcode = (int)OpcodeHandlers.Keys.Max();

        OpcodeHandlersTable = new delegate*<DMProcState, ProcStatus>[256];
        foreach (var (dpo, handler) in OpcodeHandlers) {
            OpcodeHandlersTable[(int) dpo] = (delegate*<DMProcState, ProcStatus>) handler.Method.MethodHandle.GetFunctionPointer();
        }

        var invalid = DMOpcodeHandlers.Invalid;
        var invalidPtr = (delegate*<DMProcState, ProcStatus>)invalid.Method.MethodHandle.GetFunctionPointer();

        OpcodeHandlersTable[0] = invalidPtr;
        for (int i = maxOpcode + 1; i < 256; i++) {
            OpcodeHandlersTable[i] = invalidPtr;
        }
    }

    public DMProcState() { }

    /// <summary>A copy of a running state for a spawn() thread</summary>
    private void InitializeSpawn(DMProcState other, DreamThread thread) {
        base.Initialize(thread, other.WaitFor);
        _proc = other._proc;
        Instance = other.Instance;
        Instance?.IncRef();
        Usr = other.Usr;
        Usr?.IncRef();
        ArgumentCount = other.ArgumentCount;
        _pc = other._pc;
        _firstResume = false;
        Result = other.Result;
        Result.IncRef();

        RentStack(other._stackUsed);
        _stackIndex = other._stackIndex;
        Array.Copy(other._stack, _stack, _stackIndex);
        Array.Copy(other._stackOwned, _stackOwned, _stackIndex);
        for (int i = 0; i < _stackIndex; i++) {
            if (_stackOwned[i])
                _stack[i].IncRef();
        }

        Array.Copy(other._localVariables, _localVariables, ArgumentCount + _proc.LocalCount);
        for (int i = 0; i < ArgumentCount + _proc.LocalCount; i++)
            _localVariables[i].IncRef();
    }

    public void Initialize(DMProc proc, DreamThread thread, int maxStackSize, DreamObject? instance, DreamObject? usr, [HandlesResourceDisposal] DreamProcArguments arguments) {
        base.Initialize(thread, (proc.Attributes & ProcAttributes.DisableWaitfor) != ProcAttributes.DisableWaitfor);
        _proc = proc;
        Instance = instance;
        Instance?.IncRef();
        Usr = usr;
        Usr?.IncRef();
        ArgumentCount = Math.Max(arguments.Count, _proc.ArgumentNames?.Count ?? 0);
        RentStack(maxStackSize);
        _firstResume = true;

        for (int i = 0; i < ArgumentCount; i++) {
            SetArgument(i, arguments.GetArgument(i));
        }

        arguments.Dispose();
    }

    public override unsafe ProcStatus Resume() {
        long startTimestamp = 0, outerNested = 0;
        TimeSpan gcStart = default;
        if (SlowProcLogMs > 0) {
            startTimestamp = Stopwatch.GetTimestamp();
            gcStart = GC.GetTotalPauseDuration();
        } else if (DMProc.ProfileOn) {
            startTimestamp = Stopwatch.GetTimestamp();
        }

        if (DMProc.ProfileOn) {
            // Resumes nested in this one (spawn(-1), call() from a native) are not its self time
            outerNested = DMProc.ProfileNested;
            DMProc.ProfileNested = 0;
        }

        try {
        if (Instance?.Deleted == true) {
            Instance = null;
            return ProcStatus.Returned;
        }

        if (_firstResume) {
            _firstResume = false;
            if (DebugAdapter.DreamDebugManager.FirstResumeHooks)
                DebugManager.HandleFirstResume(this);
        }

        var procBytecode = _proc.Bytecode;

        if (procBytecode.Length == 0)
            return ProcStatus.Returned;

        fixed (delegate*<DMProcState, ProcStatus>* handlers = &OpcodeHandlersTable[0]) {
            fixed (byte* bytecode = &procBytecode[0]) {
                var l = procBytecode.Length; // The length never changes so we stick it in a register.

                while (_pc < l) {
                    // One static read an instruction: true only while a debugger steps, pauses or has a request queued
                    if (DebugAdapter.DreamDebugManager.InstructionHooks)
                        DebugManager.HandleInstruction(this);

                    int opcode = bytecode[_pc];
                    _pc += 1;

                    var handler = handlers[opcode];
                    var status = handler(this);

                    if (status != ProcStatus.Continue) {
                        return status;
                    }
                }
            }
        }

        return ProcStatus.Returned;
        } finally {
            if (DMProc.ProfileOn && startTimestamp != 0) {
                var elapsed = Stopwatch.GetTimestamp() - startTimestamp;
                if (_proc.ProfileTicks == 0)
                    DMProc.ProfiledProcs.Add(_proc);
                _proc.ProfileTicks += Math.Max(1, elapsed - DMProc.ProfileNested);
                _proc.ProfileResumes++;
                DMProc.ProfileNested = outerNested + elapsed;
            }

            if (SlowProcLogMs > 0) {
                double elapsedMs = (Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency;
                long currentTick = Environment.TickCount64;

                if (elapsedMs >= SlowProcLogMs && currentTick >= _nextSlowProcLogTick) {
                    _nextSlowProcLogTick = currentTick + 2000;

                    var builder = new StringBuilder();
                    builder.Append("Slow DM proc resume took ");
                    builder.Append(elapsedMs.ToString("F2"));
                    builder.Append(" ms, GC pause in it ");
                    builder.Append((GC.GetTotalPauseDuration() - gcStart).TotalMilliseconds.ToString("F1"));
                    builder.AppendLine(" ms");
                    Thread.AppendStackTrace(builder);
                    Logger.GetSawmill("opendream.slow_proc").Warning(builder.ToString());
                }
            }
        }
    }

    public override void ReturnedInto(DreamValue value) {
        Push(value);
    }

    public override void AppendStackFrame(StringBuilder builder) {
        if (Proc.OwningType != Proc.ObjectTree.Root) {
            builder.Append(Proc.OwningType);
            builder.Append('/');
        }

        builder.Append(Proc.Name);

        // Subtract 1 because _pc may have been advanced to the next line
        var location = Proc.GetSourceAtOffset(_pc - 1);
        builder.Append(' ');
        builder.Append(location.Source);
        builder.Append(':');
        builder.Append(location.Line);
    }

    public (string, int) GetCurrentSource() {
        return Proc.GetSourceAtOffset(_pc - 1);
    }

    public void Jump(int position) {
        _pc = position;
    }

    public void SetReturn(DreamValue value) {
        value.IncRef();
        Result.DecRef();
        Result = value;
    }

    public ProcStatus Call(DreamProc proc, DreamObject? src, [HandlesResourceDisposal] DreamProcArguments arguments) {
        if (proc is NativeProc p) { // Skip a whole song and dance.
            // ReSharper disable ExplicitCallerInfoArgument
            using (Profiler.BeginZone(filePath: "Native Proc", lineNumber: 0, memberName: p.Name)) {
                using var result = p.Call(Thread, src, Usr, arguments);

                Push(result);
            }

            // ReSharper restore ExplicitCallerInfoArgument
            return ProcStatus.Continue;
        }

        var state = proc.CreateState(Thread, src, Usr, arguments);
        Thread.PushProcState(state);
        if (proc is AsyncNativeProc) {
            // Hack to ensure sleeping native procs will return our value in a no-waitfor context
            state.Result.DecRef();
            Result.IncRef();
            state.Result = Result;
        }

        return ProcStatus.Called;
    }

    public DreamThread Spawn() {
        var thread = new DreamThread(Proc.ToString());

        // From the pool, as a call: a new state has a 256-slot local array (6 KB), and TGMC spawns all the time
        if (!Pool.TryPop(out var state))
            state = new DMProcState();
        state.InitializeSpawn(this, thread);
        thread.PushProcState(state);

        return thread;
    }

    public void StartTryBlock(int catchPosition, int catchVarIndex = NoTryCatchVar) {
        if (catchVarIndex != NoTryCatchVar)
            catchVarIndex += ArgumentCount; // We're given a local var index so we need to account for our arguments

        _catchPosition.Push(catchPosition);
        _catchVarIndex.Push(catchVarIndex);
        _catchStackIndex.Push(_stackIndex);
    }

    public void EndTryBlock() {
        _catchPosition.Pop();
        _catchVarIndex.Pop();
        _catchStackIndex.Pop();
    }

    public override bool IsCatching() => _catchPosition.Count > 0;

    private static readonly bool LogCaughtExceptions = Environment.GetEnvironmentVariable("OD_LOG_CAUGHT") != null;

    public override void CatchException(Exception exception) {
        if (!IsCatching())
            base.CatchException(exception);

        // The line of the error, not of the catch
        var errorSource = GetCurrentSource();
        Jump(_catchPosition.Pop());
        var varIdx = _catchVarIndex.Pop();

        // Drop anything the failed expression left on the stack
        for (int kept = _catchStackIndex.Pop(); _stackIndex > kept;)
            Pop().Dispose();

        if (varIdx != NoTryCatchVar) {
            DreamValue value;

            if (exception is DMThrowException throwException) {
                // DMThrowException incremements its Value's ref count
                // Let's consider this an ownership transfer, so no IncRef/DecRef is needed
                value = throwException.Value;
            } else {
                // Set OD_LOG_CAUGHT to see the stack of each internal error that a DM try/catch catches
                if (LogCaughtExceptions)
                    Logger.GetSawmill("opendream.caught").Error(exception.ToString());

                // A runtime error is caught as an /exception, as in BYOND
                var (file, line) = errorSource;
                var exceptionObject = Proc.ObjectTree.CreateObject<DreamObjectException>(Proc.ObjectTree.Exception);
                exceptionObject.Name = new DreamValue(exception.Message);
                exceptionObject.File = new DreamValue(file);
                exceptionObject.Line = new DreamValue(line);
                value = new DreamValue(exceptionObject);
            }

            _localVariables[varIdx].DecRef();
            _localVariables[varIdx] = value;
        }
    }

    public override void Dispose() {
        base.Dispose();

        for (int i = 0; i < ArgumentCount + _proc.LocalCount; i++)
            _localVariables[i].Dispose();
        for (int i = --_stackIndex; i >= 0; i--)
            _stack[i].Dispose();
        var enumerators = Enumerators;
        for (int i = 0; i < enumerators.Length; i++) {
            if (enumerators[i] is { } enumerator) {
                enumerator.Dispose();
                enumerators[i] = null;
            }
        }

        Instance?.DecRef();
        Instance = null;
        Usr?.DecRef();
        Usr = null;
        _argsList?.DecRef();
        _argsList = null;
        Array.Clear(_namedArgumentBuffer); // no stale references in the pool
        Array.Clear(_localVariables, 0, ArgumentCount + _proc.LocalCount);
        ArgumentCount = 0;
        _pc = 0;
        _proc = null!;

        _callee?.DecRef();
        _callee = null;

        // The buffers stay with the pooled state. Clear the flags so that the next Push does not DecRef old values.
        // Only the part this call could use: a state that once ran a proc with a very large stack keeps that buffer,
        // and clearing all of it on each call was a third of the main thread under load.
        Array.Clear(_stackOwned, 0, _stackUsed);
        _stackIndex = 0;
        _stack = null!;
        _stackOwned = null!;

        _catchPosition.Clear();
        _catchVarIndex.Clear();
        _catchStackIndex.Clear();
        _activeArgumentStackRanges.Clear();

        Pool.Push(this);
    }

    public override ReadOnlySpan<DreamValue> GetArguments() {
        return _localVariables.AsSpan(0, ArgumentCount);
    }

    public override void SetArgument(int id, DreamValue value) {
        if (id < 0 || id >= ArgumentCount)
            throw new IndexOutOfRangeException($"Given argument id ({id}) was out of range");

        value.IncRef();
        _localVariables[id].Dispose();
        _localVariables[id] = value;
    }

    public void SetLocal(int id, DreamValue value) {
        id += ArgumentCount; // Arguments take up the first local var slots

        value.IncRef();
        _localVariables[id].Dispose();
        _localVariables[id] = value;
    }

    #region Stack

    private DreamValue[] _stack = default!;
    private bool[] _stackOwned = default!;
    private int _stackIndex;
    // Kept while the state is in the pool, so a call does not rent or allocate a stack
    private DreamValue[]? _stackBuffer;
    // The length of the buffer that this use of the state asked for (the buffer can be longer)
    private int _stackUsed;
    private bool[]? _stackOwnedBuffer;
    public ReadOnlyMemory<DreamValue> DebugStack() => _stack.AsMemory(0, _stackIndex);

    private void RentStack(int size) {
        // Same lengths as the ArrayPool buckets this replaces
        size = Math.Max(16, (int)BitOperations.RoundUpToPowerOf2((uint)size));
        if (_stackBuffer == null || _stackBuffer.Length < size) {
            _stackBuffer = new DreamValue[size];
            _stackOwnedBuffer = new bool[size];
        }

        _stack = _stackBuffer;
        _stackOwned = _stackOwnedBuffer!;
        _stackUsed = size;
    }

    /// <summary>Visits every value held by arguments, local vars, the stack and for loops</summary>
    internal void ReadHeldValues(Action<DreamValue> read) {
        for (var i = 0; i < ArgumentCount + _proc.LocalCount; i++)
            read(_localVariables[i]);

        for (var i = 0; i < _stackIndex; i++) {
            if (_stackOwned[i])
                read(_stack[i]);
        }

        foreach (var enumerator in Enumerators)
            (enumerator as DreamValueArrayEnumeratorBase)?.ReadHeldValues(read);
    }

    public int CountStackReferences(DreamObject dreamObject) {
        var count = 0;
        for (var i = 0; i < _stackIndex; i++) {
            if (_stackOwned[i] && _stack[i].TryGetValueAsDreamObject(out var stackObject) && ReferenceEquals(stackObject, dreamObject))
                count++;
        }

        foreach (var enumerator in Enumerators) {
            if (enumerator is not null)
                count += enumerator.CountReferences(dreamObject);
        }

        return count;
    }

    public (int Arguments, int Locals, int ActiveStack, int InactiveStack, int Instance, int Usr, int Result) CountFrameReferences(DreamObject dreamObject) {
        var arguments = 0;
        for (var i = 0; i < ArgumentCount; i++) {
            if (_localVariables[i].TryGetValueAsDreamObject(out var argumentObject) && ReferenceEquals(argumentObject, dreamObject))
                arguments++;
        }

        var locals = 0;
        var localEnd = ArgumentCount + _proc.LocalCount;
        for (var i = ArgumentCount; i < localEnd; i++) {
            if (_localVariables[i].TryGetValueAsDreamObject(out var localObject) && ReferenceEquals(localObject, dreamObject))
                locals++;
        }

        var activeStack = 0;
        for (var i = 0; i < _stackIndex; i++) {
            if (_stackOwned[i] && _stack[i].TryGetValueAsDreamObject(out var stackObject) && ReferenceEquals(stackObject, dreamObject))
                activeStack++;
        }

        foreach (var enumerator in Enumerators) {
            if (enumerator is not null)
                activeStack += enumerator.CountReferences(dreamObject);
        }

        var inactiveStack = 0;
        if (_stack != null) {
            for (var i = _stackIndex; i < _stack.Length; i++) {
                if (!IsActiveArgumentStackIndex(i) && _stackOwned[i] && _stack[i].TryGetValueAsDreamObject(out var stackObject) && ReferenceEquals(stackObject, dreamObject))
                    inactiveStack++;
            }
        }

        var instance = Instance != null && ReferenceEquals(Instance, dreamObject) ? 1 : 0;
        var usr = Usr != null && ReferenceEquals(Usr, dreamObject) ? 1 : 0;
        var result = ResultReferences(dreamObject) ? 1 : 0;

        return (arguments, locals, activeStack, inactiveStack, instance, usr, result);
    }

    public int CountActiveArgumentStackReferences(DreamObject dreamObject) {
        var count = 0;
        foreach (var (start, rangeCount) in _activeArgumentStackRanges) {
            for (var i = start; i < start + rangeCount; i++) {
                if (_stackOwned[i] && _stack[i].TryGetValueAsDreamObject(out var stackObject) && ReferenceEquals(stackObject, dreamObject))
                    count++;
            }
        }

        return count;
    }

    private void PushActiveArgumentStackRange(int start, int count) {
        _activeArgumentStackRanges.Push((start, count));
    }

    private bool IsActiveArgumentStackIndex(int index) {
        foreach (var (start, count) in _activeArgumentStackRanges) {
            if (index >= start && index < start + count)
                return true;
        }

        return false;
    }

    private void PopActiveArgumentStackRange(int start, int count) {
        var range = _activeArgumentStackRanges.Pop();
        Debug.Assert(range.Start == start && range.Count == count);
    }

    public void Push(DreamValue value) {
        if (_stackOwned[_stackIndex])
            _stack[_stackIndex].DecRef();

        _stack[_stackIndex] = value;
        value.IncRef();
        _stackOwned[_stackIndex] = true;

        // ++ sucks for the compiler
        _stackIndex += 1;
    }

    [MustDisposeResource]
    public DreamValue Pop() {
        // -- sucks for the compiler
        _stackIndex -= 1;
        DreamValue value = _stack[_stackIndex];
        _stack[_stackIndex] = DreamValue.Null;
        _stackOwned[_stackIndex] = false;
        return value;
    }

    public float UnsafePopAsFloat() {
        _stackIndex -= 1;
        var value = _stack[_stackIndex];
        _stack[_stackIndex] = DreamValue.Null;
        _stackOwned[_stackIndex] = false;
        value.DecRef();
        return value.UnsafeGetValueAsFloat();
    }

    /// <summary>Gets the top two values if both are floats. The stack does not change.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryPeekFloats(out float first, out float second) {
        ref var firstValue = ref _stack[_stackIndex - 2];
        ref var secondValue = ref _stack[_stackIndex - 1];

        return firstValue.TryGetValueAsFloat(out first) & secondValue.TryGetValueAsFloat(out second);
    }

    /// <summary>
    /// Replaces the top two values with a float. Use only after <see cref="TryPeekFloats"/> is true:
    /// floats hold no refs, so this does no ref count work.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ReplaceFloats(float result) {
        _stackIndex -= 1;
        _stackOwned[_stackIndex] = false;
        _stack[_stackIndex - 1] = new DreamValue(result);
    }

    /// <summary>Pushes the value of a reference. Same result as GetReferenceValue() then Push().</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PushReferenceValue(DreamReference reference) {
        // Locals and arguments go straight to the stack, with one IncRef and no copy through GetReferenceValue()
        switch (reference.Type) {
            case DMReference.Type.Argument:
                Push(_localVariables[reference.Value]);
                return;
            case DMReference.Type.Local:
                Push(_localVariables[ArgumentCount + reference.Value]);
                return;
            default:
                PushReferenceValueSlow(reference);
                return;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void PushReferenceValueSlow(DreamReference reference) {
        using var value = GetReferenceValue(reference);
        Push(value);
    }

    /// <summary>
    /// Pops the top value into a local or argument. The ref of the stack goes to the variable, so no IncRef and DecRef.
    /// False for other references, and the stack does not change.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryPopIntoLocal(DreamReference reference) {
        int id;
        switch (reference.Type) {
            case DMReference.Type.Local:
                id = ArgumentCount + reference.Value;
                break;
            case DMReference.Type.Argument:
                id = reference.Value;
                if ((uint)id >= (uint)ArgumentCount)
                    return false; // SetArgument() gives the error
                break;
            default:
                return false;
        }

        _stackIndex -= 1;
        var value = _stack[_stackIndex];
        _stack[_stackIndex] = DreamValue.Null;
        _stackOwned[_stackIndex] = false;

        // Same order as SetLocal(): release the old value, then store
        _localVariables[id].DecRef();
        _localVariables[id] = value;
        return true;
    }

    /// <summary>Moves the value under the top <paramref name="depth"/> values to the top. No ref count change.</summary>
    public void RaiseValue(int depth) {
        var from = _stackIndex - 1 - depth;
        var value = _stack[from];
        var owned = _stackOwned[from];
        for (var i = from; i < _stackIndex - 1; i++) {
            _stack[i] = _stack[i + 1];
            _stackOwned[i] = _stackOwned[i + 1];
        }

        _stack[_stackIndex - 1] = value;
        _stackOwned[_stackIndex - 1] = owned;
    }

    public void PopDrop() {
        DebugTools.Assert(_stackIndex > 0, "Attempted to PopDrop with a stack index of (or below?) 0");
        _stackIndex -= 1;
        if (_stackOwned[_stackIndex])
            _stack[_stackIndex].DecRef();
        _stack[_stackIndex] = DreamValue.Null;
        _stackOwned[_stackIndex] = false;
    }

    /// <summary>
    /// Pops multiple values off the stack
    /// </summary>
    /// <param name="count">Amount of values to pop</param>
    /// <returns>A ReadOnlySpan of the popped values, in FIFO order</returns>
    public ReadOnlySpan<DreamValue> PopCount(int count) {
        _stackIndex -= count;

        return _stack.AsSpan(_stackIndex, count);
    }

    public void ReleasePoppedStackValues(int count) {
        for (var i = _stackIndex; i < _stackIndex + count; i++) {
            _stackOwned[i] = false;
            _stack[i] = DreamValue.Null;
        }
    }

    public DreamValue Peek() {
        return _stack[_stackIndex - 1];
    }

    /// <summary>
    /// Pops arguments off the stack and returns them in DreamProcArguments
    /// </summary>
    /// <param name="proc">The target proc we're calling. If null, named args or arglist() cannot be used.</param>
    /// <param name="argumentInfo">Information about the source & amount of the arguments</param>
    /// <returns>The arguments in a DreamProcArguments struct</returns>
    [MustDisposeResource]
    public DreamProcArguments PopProcArguments(DreamProc? proc, DMStackArgumentInfo argumentInfo) {
        using var stackArgs = new DMStackArguments(this, argumentInfo);

        return stackArgs.ToProcArguments(proc);
    }

    #endregion

    #region Operands

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadByte() {
        var r = _proc.Bytecode[_pc];
        _pc += 1;
        return r;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadInt() {
        int value = BitConverter.ToInt32(_proc.Bytecode, _pc);
        _pc += 4;

        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float ReadFloat() {
        float value = BitConverter.ToSingle(_proc.Bytecode, _pc);
        _pc += 4;

        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public string ReadString() {
        int stringId = ReadInt();

        return ResolveString(stringId);
    }

    public string ResolveString(int stringId) {
        return Proc.ObjectTree.Strings[stringId];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DreamReference ReadReference() {
        DMReference.Type refType = (DMReference.Type)ReadByte();

        switch (refType) {
            case DMReference.Type.Src:
            case DMReference.Type.Self:
            case DMReference.Type.Usr:
            case DMReference.Type.Args:
            case DMReference.Type.World:
            case DMReference.Type.SuperProc:
            case DMReference.Type.ListIndex:
            case DMReference.Type.Callee:
            case DMReference.Type.Caller:
                return new DreamReference(refType, 0);
            case DMReference.Type.Argument:
            case DMReference.Type.Local:
                return new DreamReference(refType, ReadByte());
            case DMReference.Type.Global:
            case DMReference.Type.GlobalProc:
            case DMReference.Type.Field:
            case DMReference.Type.SrcField:
            case DMReference.Type.SrcProc:
                return new DreamReference(refType, ReadInt());
            default: {
                ThrowInvalidReferenceType(refType);
                return default;
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidReferenceType(DMReference.Type type) {
        throw new DMException($"Invalid reference type {type}");
    }

    /// <summary>
    /// For x = list() with x a var of src: the var is marked as an empty list, which is made when something reads it.
    /// False if that's not what comes next.
    /// </summary>
    public bool TryAssignEmptyList() {
        const int length = 2 + sizeof(int);
        var next = Proc.Bytecode.AsSpan(_pc);
        if (Instance == null || next.Length < length || next[0] != (byte)DreamProcOpcode.AssignNoPush ||
            next[1] != (byte)DMReference.Type.SrcField)
            return false;

        var nameId = System.Runtime.InteropServices.MemoryMarshal.Read<int>(next.Slice(2));
        if (!Instance.TrySetEmptyList(nameId, ResolveString(nameId)))
            return false;

        _pc += length;
        return true;
    }

    public DMStackArgumentInfo ReadProcArguments() {
        return new((DMCallArgumentsType) ReadByte(), ReadInt());
    }

    #endregion

    #region References

    /// <summary>
    /// Takes a DMReference with a <see cref="DMReference.Type.ListIndex"/> type and returns the value being indexed
    /// as well as what it's being indexed with.
    /// </summary>
    /// <param name="reference">A ListIndex DMReference</param>
    /// <param name="index">What index is being accessed</param>
    /// <param name="indexing">What is being indexed</param>
    /// <param name="peek">Peek the stack instead of popping</param>
    public void GetIndexReferenceValues(DreamReference reference, out DreamValue index, out DreamValue indexing, bool peek = false) {
        if (reference.Type != DMReference.Type.ListIndex)
            ThrowReferenceNotListIndex();

        index = _stack[_stackIndex - 1];
        indexing = _stack[_stackIndex - 2];
        if (!peek) {
            _stackIndex -= 2;
            _stackOwned[_stackIndex] = false;
            _stackOwned[_stackIndex + 1] = false;
            _stack[_stackIndex] = DreamValue.Null;
            _stack[_stackIndex + 1] = DreamValue.Null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowReferenceNotListIndex() {
        throw new ArgumentException("Reference was not a ListIndex type");
    }

    public void AssignReference(DreamReference reference, DreamValue value, bool peek = false) {
        switch (reference.Type) {
            case DMReference.Type.NoRef: break;
            case DMReference.Type.Self: SetReturn(value); break;
            case DMReference.Type.Argument: SetArgument(reference.Value, value); break;
            case DMReference.Type.Local: SetLocal(reference.Value, value); break;
            case DMReference.Type.SrcField:
                if (Instance == null)
                    throw new Exception("Cannot assign a src field without an instance");

                Instance.SetVariable(reference.Value, ResolveString(reference.Value), value);
                break;
            case DMReference.Type.Global: DreamManager.SetGlobal(reference.Value, value); break;
            case DMReference.Type.Src:
                Instance?.DecRef();

                //TODO: src can be assigned to non-DreamObject values
                if (!value.TryGetValueAsDreamObject(out Instance)) {
                    ThrowCannotAssignSrcTo(value);
                }

                Instance?.IncRef();
                break;
            case DMReference.Type.Usr:
                Usr?.DecRef();

                //TODO: usr can be assigned to non-DreamObject values
                if (!value.TryGetValueAsDreamObject(out Usr)) {
                    ThrowCannotAssignUsrTo(value);
                }

                Usr?.IncRef();
                break;
            case DMReference.Type.Field: {
                var owner = peek ? Peek() : Pop();
                DreamOps.SetField(owner, reference.Value, ResolveString(reference.Value), value);
                if (!peek)
                    owner.Dispose();
                break;
            }
            case DMReference.Type.ListIndex: {
                GetIndexReferenceValues(reference, out var index, out var indexing, peek);

                try {
                    DreamOps.SetIndex(indexing, index, value, this);
                } finally {
                    if (!peek) {
                        index.Dispose();
                        indexing.Dispose();
                    }
                }

                break;
            }
            default:
                ThrowCannotAssignReferenceType(reference);
                break;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCannotAssignReferenceType(DreamReference reference) {
        throw new DMException($"Cannot assign to reference type {reference.Type}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCannotAssignSrcTo(DreamValue value) {
        throw new DMException($"Cannot assign src to {value}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCannotAssignUsrTo(DreamValue value) {
        throw new DMException($"Cannot assign usr to {value}");
    }

    [MustDisposeResource]
    public DreamValue GetReferenceValue(DreamReference reference, bool peek = false) {
        switch (reference.Type) {
            case DMReference.Type.NoRef: return DreamValue.Null;
            case DMReference.Type.Src:
                Instance?.IncRef();
                return new(Instance);
            case DMReference.Type.Usr:
                Usr?.IncRef();
                return new(Usr);
            case DMReference.Type.Self:
                Result.IncRef();
                return Result;
            case DMReference.Type.Global:
                return DreamManager.GetGlobal(reference.Value);
            case DMReference.Type.Argument:
                var argument = _localVariables[reference.Value];

                argument.IncRef();
                return _localVariables[reference.Value];
            case DMReference.Type.Local:
                var local = _localVariables[ArgumentCount + reference.Value];

                local.IncRef();
                return local;
            case DMReference.Type.Args:
                _argsList ??= new ProcArgsList(Proc.ObjectTree.List.ObjectDefinition, this);
                _argsList.IncRef();
                return new(_argsList);
            case DMReference.Type.World:
                DreamManager.WorldInstance.IncRef();
                return new(DreamManager.WorldInstance);
            case DMReference.Type.Callee: {
                // BYOND seems to reuse the same object. At least, callee == callee
                CalleeObject.IncRef();
                return new(CalleeObject);
            }
            case DMReference.Type.Caller: {
                // Note that the ref says that caller still returns a "/callee" object, just with the caller's info
                var caller = Caller;
                while(caller is not (DMProcState or null))
                    caller = caller.Caller;

                var value = caller is DMProcState dmCaller ? new(dmCaller.CalleeObject) : DreamValue.Null;
                value.IncRef();
                return value;
            }
            case DMReference.Type.Field: {
                var owner = peek ? Peek() : Pop();
                var fieldValue = DreamOps.GetField(owner, reference.Value, ResolveString(reference.Value), Proc.AtomManager);

                if (!peek)
                    owner.Dispose();
                return fieldValue;
            }
            case DMReference.Type.SrcField: {
                var fieldName = ResolveString(reference.Value);
                if (Instance == null)
                    ThrowCannotGetFieldSrcGlobalProc(fieldName);
                if (!Instance!.TryGetVariable(reference.Value, fieldName, out var fieldValue))
                    ThrowTypeHasNoField(fieldName);

                return fieldValue;
            }
            case DMReference.Type.ListIndex: {
                GetIndexReferenceValues(reference, out var index, out var indexing, peek);

                var value = DreamOps.GetIndex(indexing, index, this);
                if (!peek) {
                    index.Dispose();
                    indexing.Dispose();
                }

                return value;
            }
            default:
                ThrowCannotGetValueOfReferenceType(reference);
                return DreamValue.Null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCannotGetValueOfReferenceType(DreamReference reference) {
        throw new DMException($"Cannot get value of reference type {reference.Type}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCannotGetFieldSrcGlobalProc(string fieldName) {
        throw new DMException($"Cannot get field src.{fieldName} in global proc");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowTypeHasNoField(string fieldName) {
        throw new DMException($"Type {Instance!.ObjectDefinition.Type} has no field called \"{fieldName}\"");
    }

    public void PopReference(DreamReference reference) {
        switch (reference.Type) {
            case DMReference.Type.Src:
            case DMReference.Type.Usr:
            case DMReference.Type.Self:
            case DMReference.Type.Global:
            case DMReference.Type.GlobalProc:
            case DMReference.Type.Argument:
            case DMReference.Type.Local:
            case DMReference.Type.Args:
            case DMReference.Type.SrcField:
            case DMReference.Type.Callee:
            case DMReference.Type.Caller:
                return;
            case DMReference.Type.ListIndex:
                PopDrop();

                // Fallthrough to the below case ends up with more performant generated code
                goto case DMReference.Type.Field;
            case DMReference.Type.Field:
                PopDrop();
                return;
            default:
                ThrowPopInvalidType(reference.Type);
                return;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowPopInvalidType(DMReference.Type type) {
        throw new DMException($"Cannot pop stack values of reference type {type}");
    }

    #endregion References

    public IEnumerable<(string, DreamValue)> DebugArguments() {
        int i = 0;
        if (_proc.ArgumentNames != null) {
            while (i < _proc.ArgumentNames.Count) {
                yield return (_proc.ArgumentNames[i], _localVariables[i]);
                ++i;
            }
        }

        // If the caller supplied excess positional arguments, they have no
        // name, but the debugger should report them anyways.
        while (i < ArgumentCount) {
            yield return (i.ToString(), _localVariables[i]);
            ++i;
        }
    }

    public IEnumerable<(string, DreamValue)> DebugLocals() {
        string[] names = new string[_localVariables.Length - ArgumentCount];
        int count = 0;
        foreach (var info in _proc.LocalNames) {
            if (info.Offset > _pc) {
                break;
            }

            if (info.Remove is { } remove) {
                count -= remove;
            }

            if (info.Add is { } add) {
                names[count++] = add;
            }
        }

        int i = 0, j = ArgumentCount;
        while (i < count && j < _localVariables.Length) {
            yield return (names[i], _localVariables[j]);
            ++i;
            ++j;
        }
        // _localVariables.Length is pool-allocated so its length may go up
        // to some round power of two or similar without anything actually
        // being there, so just stop after the named locals.
    }

    public readonly struct DMStackArgumentInfo(DMCallArgumentsType type, int stackSize) {
        public readonly DMCallArgumentsType Type = type;
        public readonly int StackSize = stackSize;
    }

    [MustDisposeResource]
    public readonly ref struct DMStackArguments : IDisposable {
        public int Count => GetCount();

        private readonly DMProcState _state;
        private readonly DMStackArgumentInfo _info;
        private readonly ReadOnlySpan<DreamValue> _values;
        private readonly int _stackStart;

        public DMStackArguments(DMProcState state, DMStackArgumentInfo info) {
            _state = state;
            _info = info;
            _stackStart = state._stackIndex - info.StackSize;
            _values = state.PopCount(info.StackSize);
            state.PushActiveArgumentStackRange(_stackStart, _values.Length);

            switch (info.Type) {
                case DMCallArgumentsType.FromStackKeyed:
                    Debug.Assert(_values.Length % 2 == 0);
                    break;
                case DMCallArgumentsType.FromArgumentList:
                    Debug.Assert(_values.Length == 1);
                    break;
            }
        }

        public void Dispose() {
            _state.PopActiveArgumentStackRange(_stackStart, _values.Length);

            for (var i = 0; i < _values.Length; i++) {
                var stackIndex = _stackStart + i;
                if (!_state._stackOwned[stackIndex])
                    continue;

                _values[i].DecRef();
                _state._stackOwned[stackIndex] = false;
            }
        }

        public (DreamValue Key, DreamValue Value)[] ToArray() {
            var values = new (DreamValue, DreamValue)[Count];

            switch (_info.Type) {
                case DMCallArgumentsType.FromArgumentList:
                    if (!_values[0].TryGetValueAsDreamList(out var argList))
                        break;

                    int i = 0;
                    foreach (var pair in argList.EnumerateAssocValues()) {
                        values[i++] = (pair.Key, pair.Value);
                    }

                    break;
                case DMCallArgumentsType.FromStackKeyed:
                    for (i = 0; i < _values.Length / 2; i++) {
                        values[i] = (_values[i * 2], _values[i * 2 + 1]);
                    }

                    break;
                case DMCallArgumentsType.FromStack:
                    for (i = 0; i < _values.Length; i++)
                        values[i] = (DreamValue.Null, _values[i]);

                    break;
                case DMCallArgumentsType.FromProcArguments:
                    var arguments = _state.GetArguments();
                    for (i = 0; i < arguments.Length; i++)
                        values[i] = (DreamValue.Null, arguments[i]);

                    break;
            }

            return values;
        }

        [MustDisposeResource]
        public DreamProcArguments ToProcArguments(DreamProc? proc) {
            switch (_info.Type) {
                case DMCallArgumentsType.None:
                    return new DreamProcArguments();
                case DMCallArgumentsType.FromStack:
                    return new DreamProcArguments(_values);
                case DMCallArgumentsType.FromProcArguments:
                    return new DreamProcArguments(_state.GetArguments());
                case DMCallArgumentsType.FromStackKeyed: {
                    if (proc == null)
                        throw new DMException("Cannot use named arguments here");

                    // new /mutable_appearance(...) always uses /image/New()'s arguments, despite any overrides
                    if (proc.OwningType == _state.Proc.ObjectTree.MutableAppearance && proc.Name == "New")
                        proc = _state.DreamManager.ImageConstructor;

                    if (proc == null)
                        throw new Exception("Cannot use named arguments here");

                    DreamProc targetProc = proc ?? throw new Exception("Cannot use named arguments here");
                    var argumentCount = Count;
                    var arguments = _state.RentNamedArguments(Math.Max(argumentCount, targetProc.ArgumentNames?.Count ?? 0));
                    var skippingArg = false;
                    var isImageConstructor = targetProc == _state.Proc.DreamManager.ImageConstructor ||
                                             targetProc == _state.Proc.DreamManager.ImageFactoryProc;

                    for (int i = 0; i < argumentCount; i++) {
                        var key = _values[i * 2];
                        var value = _values[i * 2 + 1];

                        if (key.IsNull) {
                            // image() or new /image() will skip the loc arg if the second arg is a string
                            // Really don't like this but it's BYOND behavior
                            // Note that the way we're doing it leads to different argument placement when there are no named args
                            // Hopefully nothing depends on that though
                            // TODO: We aim to do sanity improvements in the future, yea? Big one here
                            if (isImageConstructor && i == 1 && value.Type == DreamValue.DreamValueType.String)
                                skippingArg = true;

                            arguments[skippingArg ? i + 1 : i] = value;
                        } else {
                            string argumentName = key.MustGetValueAsString();
                            int argumentIndex = targetProc.ArgumentNames?.IndexOf(argumentName) ?? -1;
                            if (argumentIndex == -1)
                                throw new DMException($"bad arg name '{argumentName}'"); // BYOND's message

                            arguments[argumentIndex] = value;
                        }
                    }

                    return new DreamProcArguments((ReadOnlySpan<DreamValue>)arguments);
                }
                case DMCallArgumentsType.FromArgumentList: {
                    if (proc == null)
                        throw new DMException("Cannot use an arglist here");
                    if (!_values[0].TryGetValueAsDreamList(out var argList))
                        return new DreamProcArguments(); // Using a non-list gives you no arguments

                    // new /mutable_appearance(...) always uses /image/New()'s arguments, despite any overrides
                    if (proc.OwningType == _state.Proc.ObjectTree.MutableAppearance && proc.Name == "New")
                        proc = _state.Proc.DreamManager.ImageConstructor;

                    DreamProc targetProc = proc ?? throw new Exception("Cannot use an arglist here");
                    var listValueCount = argList.GetLength();
                    var arguments = _state.RentNamedArguments(Math.Max(listValueCount, targetProc.ArgumentNames?.Count ?? 0));
                    var skippingArg = false;
                    var isImageConstructor = targetProc == _state.Proc.DreamManager.ImageConstructor ||
                                             targetProc == _state.Proc.DreamManager.ImageFactoryProc;

                    var i = 0;
                    foreach (var value in argList.EnumerateValues()) {

                        if (argList.ContainsKey(value)) { //Named argument
                            if (!value.TryGetValueAsString(out var argumentName))
                                throw new DMException("List contains a non-string key, and cannot be used as an arglist");

                            int argumentIndex = targetProc.ArgumentNames?.IndexOf(argumentName) ?? -1;
                            if (argumentIndex == -1)
                                throw new DMException($"bad arg name '{argumentName}'"); // BYOND's message

                            arguments[argumentIndex] = argList.GetValue(value);
                        } else { //Ordered argument
                            // image() or new /image() will skip the loc arg if the second arg is a string
                            // Really don't like this but it's BYOND behavior
                            // Note that the way we're doing it leads to different argument placement when there are no named args
                            // Hopefully nothing depends on that though
                            if (isImageConstructor && i == 1 && value.Type == DreamValue.DreamValueType.String)
                                skippingArg = true;

                            // TODO: Verify ordered args precede all named args
                            arguments[skippingArg ? i + 1 : i] = value;
                            value.IncRef();
                        }

                        i++;
                    }

                    var procArgs = new DreamProcArguments((ReadOnlySpan<DreamValue>)arguments);
                    foreach (var arg in arguments)
                        arg.Dispose();

                    return procArgs;
                }
                default:
                    throw new DMException($"Invalid arguments type {_info.Type}");
            }
        }

        private int GetCount() {
            switch (_info.Type) {
                case DMCallArgumentsType.FromStackKeyed:
                    return _values.Length / 2;
                case DMCallArgumentsType.FromArgumentList:
                    Debug.Assert(_values.Length == 1);

                    if (!_values[0].TryGetValueAsDreamList(out var argList))
                        return 0;

                    return argList.GetLength();
                case DMCallArgumentsType.FromStack:
                    return _values.Length;
                case DMCallArgumentsType.FromProcArguments:
                    return _state.GetArguments().Length;
                default:
                    return 0;
            }
        }
    }
}
