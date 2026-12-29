using System.Diagnostics;
using System.Linq;
using DMCompiler.DM;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Resources;
using OpenDreamShared.Dream;
using Robust.Server.Player;
using Robust.Shared.Enums;
using Robust.Shared.Player;

namespace OpenDreamRuntime;

public sealed partial class ServerVerbSystem : VerbSystem {
    [Dependency] private DreamManager _dreamManager = default!;
    [Dependency] private AtomManager _atomManager = default!;
    [Dependency] private DreamObjectTree _objectTree = default!;
    [Dependency] private IPlayerManager _playerManager = default!;

    private readonly List<VerbInfo> _verbs = new();
    private readonly Dictionary<int, DreamProc> _verbIdToProc = new();
    private readonly Dictionary<DreamConnection, List<(int, ClientObjectReference) /* verbId */>> _repeatingVerbs = new();

    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.verbs");

    public override void Initialize() {
        _playerManager.PlayerStatusChanged += OnPlayerStatusChanged;

        SubscribeNetworkEvent<ExecuteVerbEvent>(OnVerbExecuted);
        SubscribeNetworkEvent<RegisterRepeatVerbEvent>(OnRepeatVerbStart);
        SubscribeNetworkEvent<UnregisterRepeatVerbEvent>(OnRepeatVerbStop);
    }

    /// <summary>
    /// Add a verb to the total list of verbs and ensure every client has knowledge of it
    /// </summary>
    /// <param name="verb">The verb to register</param>
    public void RegisterVerb(DreamProc verb) {
        if (verb.VerbId != null) // Verb has already been registered
            return;

        var verbInfo = MakeVerbInfo(verb);
        verb.VerbId = _verbs.Count;
        _verbs.Add(verbInfo);
        _verbIdToProc.Add(verb.VerbId.Value, verb);

        RaiseNetworkEvent(new RegisterVerbEvent(verb.VerbId.Value, verbInfo));
    }

    /// <summary>A hot reload gave a verb new code: the new proc takes the verb's id, and the clients get its info again</summary>
    public void ReplaceVerb(DreamProc old, DreamProc verb) {
        if (old.VerbId is not { } verbId) {
            RegisterVerb(verb);
            return;
        }

        var verbInfo = MakeVerbInfo(verb);
        verb.VerbId = verbId;
        _verbs[verbId] = verbInfo;
        _verbIdToProc[verbId] = verb;
        RaiseNetworkEvent(new RegisterVerbEvent(verbId, verbInfo));
    }

    private VerbInfo MakeVerbInfo(DreamProc verb) {
        var verbArguments = Array.Empty<VerbArg>();
        if (verb.ArgumentTypes != null) {
            verbArguments = new VerbArg[verb.ArgumentTypes.Count];

            for (int i = 0; i < verb.ArgumentTypes.Count; i++) {
                verbArguments[i] = new VerbArg {
                    Name = verb.ArgumentNames![i],
                    Types = verb.ArgumentTypes[i],
                    ExcludesUsr = verb.ArgumentsExcludingUsr is { } excl && i < excl.Length && excl[i],
                    Range = verb.ArgumentRanges is { } ranges && i < ranges.Length ? ranges[i] ?? VerbInfo.NoRange : VerbInfo.NoRange,
                    NotMenuTarget = verb.ArgumentsNotMenuTarget is { } nmt && i < nmt.Length && nmt[i]
                };
            }
        }

        VerbAccessibility? verbAccessibility = verb.VerbSrc switch {
            VerbSrc.View => VerbAccessibility.View,
            VerbSrc.InView => VerbAccessibility.InView,
            VerbSrc.OView => VerbAccessibility.OView,
            VerbSrc.InOView => VerbAccessibility.InOView,
            VerbSrc.Range => VerbAccessibility.Range,
            VerbSrc.InRange => VerbAccessibility.InRange,
            VerbSrc.ORange => VerbAccessibility.ORange,
            VerbSrc.InORange => VerbAccessibility.InORange,
            VerbSrc.World => VerbAccessibility.InWorld,
            VerbSrc.InWorld => VerbAccessibility.InWorld,
            VerbSrc.Usr => VerbAccessibility.Usr,
            VerbSrc.InUsr => VerbAccessibility.InUsr,
            VerbSrc.UsrLoc => VerbAccessibility.UsrLoc,
            VerbSrc.UsrGroup => VerbAccessibility.UsrGroup,
            null => null,
            _ => throw new UnreachableException("All cases should be covered")
        };

        if (verbAccessibility == null) {
            var def = verb.OwningType.ObjectDefinition;

            // Assign a default based on the type this verb is defined on
            if (def.IsSubtypeOf(_objectTree.Obj)) {
                verbAccessibility = VerbAccessibility.InUsr;
            } else if (def.IsSubtypeOf(_objectTree.Turf) || def.IsSubtypeOf(_objectTree.Area)) {
                verbAccessibility = VerbAccessibility.View; // TODO: Range of 0
            } else {
                // The default for everything else (/mob especially)
                verbAccessibility = VerbAccessibility.Usr;
            }
        }

        var verbInfo = new VerbInfo {
            Name = verb.VerbName,

            // TODO: default_verb_category
            // Explicitly null category is hidden from verb panels, "" category becomes the default_verb_category
            // But if default_verb_category is null, we hide it from the verb panel
            Category = verb.VerbCategory ?? string.Empty,

            Invisibility = verb.Invisibility,
            HiddenAttribute = (verb.Attributes & ProcAttributes.Hidden) == ProcAttributes.Hidden,
            ShowInPopupAttribute = (verb.Attributes & ProcAttributes.HidePopupMenu) == 0,
            Accessibility = verbAccessibility.Value,
            SrcRange = verb.VerbSrcRange ?? VerbInfo.NoRange,
            Arguments = verbArguments
        };

        return verbInfo;
    }

    public DreamProc GetVerb(int verbId) => _verbIdToProc[verbId];

    /// <summary>
    /// Send a client an updated version of its /client's verbs
    /// </summary>
    /// <param name="client">The client to update</param>
    public void UpdateClientVerbs(DreamObjectClient client) {
        if (client.Connection.Session == null)
            return;

        var verbs = client.ClientVerbs.Verbs;
        var verbIds = new List<int>(verbs.Count);

        foreach (var verb in verbs) {
            if (verb.VerbId == null)
                RegisterVerb(verb);
            verbIds.Add(verb.VerbId!.Value);
        }

        RaiseNetworkEvent(new UpdateClientVerbsEvent(verbIds), client.Connection.Session);
    }

    private void OnPlayerStatusChanged(object? sender, SessionStatusEventArgs e) {
        if (e.NewStatus != SessionStatus.InGame)
            return;

        // Send the new player a list of every verb
        RaiseNetworkEvent(new AllVerbsEvent(new List<VerbInfo>(_verbs)), e.Session); // A copy: the event is sent later
    }

    public void RunRepeatingVerbs() {
        using (Profiler.BeginZone("Repeating Verbs", color: (uint)Color.OrangeRed.ToArgb())) {
            foreach (var repeatingVerb in _repeatingVerbs) {
                if (repeatingVerb.Value.Count == 0)
                    return;
                var client = repeatingVerb.Key;
                var (verbId, srcRef) = repeatingVerb.Value.Last();

                var src = _dreamManager.GetFromClientReference(client, srcRef);
                if (src == null || !_verbIdToProc.TryGetValue(verbId, out var verb) || !CanExecute(client, src, verb))
                    return;

                RunVerb(verb, $"repeating verb {verbId}", src, client);
            }
        }
    }

    public void RemoveConnectionFromRepeatingVerbs(DreamConnection connection) {
        _repeatingVerbs.Remove(connection);
    }

    private void OnRepeatVerbStart(RegisterRepeatVerbEvent msg, EntitySessionEventArgs args) {
        if (!_verbIdToProc.ContainsKey(msg.VerbId))
            return;
        var conn = _dreamManager.GetConnectionBySession(args.SenderSession);
        if (!_repeatingVerbs.TryGetValue(conn, out var list)) {
            list = new();
            _repeatingVerbs.Add(conn, list);
        }

        if (list.All(tuple => tuple.Item1 != msg.VerbId))
            list.Add((msg.VerbId, msg.Src));
    }

    private void OnRepeatVerbStop(UnregisterRepeatVerbEvent msg, EntitySessionEventArgs args) {
        var conn = _dreamManager.GetConnectionBySession(args.SenderSession);
        if (_repeatingVerbs.TryGetValue(conn, out var verb)) {
            verb.Remove((msg.VerbId, msg.Src));
            if (verb.Count == 0) {
                _repeatingVerbs.Remove(conn);
            }
        }
    }

    private void RunVerb(DreamProc verb, string name, DreamObject src, DreamConnection usr, params DreamValue[] arguments) {
        using var _ = Profiler.BeginZone("DM Execution", color: (uint)Color.LightPink.ToArgb());

        DreamThread.Run($"Execute {name} by {usr.Session!.Name}", async state => {
            (await state.Call(verb, src, usr.Mob, arguments)).Dispose();
            return DreamValue.Null;
        }).Dispose();
    }

    private void OnVerbExecuted(ExecuteVerbEvent msg, EntitySessionEventArgs args) => ExecuteVerb(msg, args, null);

    /// <summary>Receives the files picked for the verb's arguments, then runs the verb if the player still can</summary>
    private async void FetchVerbFiles(ExecuteVerbEvent msg, EntitySessionEventArgs args, DreamConnection connection, DreamProc verb) {
        var files = new DreamResource?[msg.Arguments.Length];
        for (var i = 0; i < files.Length; i++) {
            if (msg.Arguments[i] is not ClientFile file)
                continue;

            var argType = verb.ArgumentTypes![i];
            if (!DreamConnection.TakesFile(argType)) {
                _sawmill.Error($"User \"{args.SenderSession.Name}\" gave a file for argument #{i + 1} of verb \"{verb.Name}\"");
                return;
            }

            files[i] = await connection.ReceiveFile(file, argType);
            if (files[i] == null && (argType & DreamValueType.Null) == 0)
                return;
            msg.Arguments[i] = null;
        }

        if (connection.Session == args.SenderSession)
            ExecuteVerb(msg, args, files);
    }

    private void ExecuteVerb(ExecuteVerbEvent msg, EntitySessionEventArgs args, DreamResource?[]? files) {
        using (Profiler.BeginZone("Verb", color: (uint)Color.OrangeRed.ToArgb())) {
            var connection = _dreamManager.GetConnectionBySession(args.SenderSession);
            var src = _dreamManager.GetFromClientReference(connection, msg.Src);
            if (src == null || !_verbIdToProc.TryGetValue(msg.VerbId, out var verb) ||
                !CanExecute(connection, src, verb))
                return;

            var argCount = verb.ArgumentTypes?.Count ?? 0;
            if (msg.Arguments.Length != argCount) {
                _sawmill.Error(
                    $"User \"{args.SenderSession.Name}\" gave {msg.Arguments.Length} argument(s) to the \"{verb.Name}\" verb which only has {argCount} argument(s)");
                return;
            }

            if (files == null && msg.Arguments.Any(argument => argument is ClientFile)) {
                FetchVerbFiles(msg, args, connection, verb);
                return;
            }

            // Convert the values the client gave to DreamValues
            DreamValue[] arguments = new DreamValue[argCount];
            for (int i = 0; i < argCount; i++) {
                var argType = verb.ArgumentTypes![i];

                if (files?[i] is { } file) {
                    arguments[i] = new DreamValue(file);
                    continue;
                }

                if (!connection.TryConvertPromptResponse(argType, msg.Arguments[i], out arguments[i])) {
                    _sawmill.Error(
                        $"User \"{args.SenderSession.Name}\" gave an invalid value for argument #{i + 1} of verb \"{verb.Name}\"");
                    return;
                }
            }

            RunVerb(verb, $"verb {msg.VerbId}", src, connection, arguments);
        }
    }

    /// <summary>
    /// Verifies a user is allowed to execute a verb on a given target
    /// </summary>
    /// <param name="connection">The user</param>
    /// <param name="src">The target of the verb</param>
    /// <param name="verb">The verb trying to be executed</param>
    /// <returns>True if the user is allowed to execute the verb in this way</returns>
    private bool CanExecute(DreamConnection connection, DreamObject src, DreamProc verb) {
        if (verb.VerbId == null) // Not even a verb
            return false;

        if (src is DreamObjectClient client) {
            if (!client.ClientVerbs.Verbs.Contains(verb))
                return false; // Not inside client.verbs

            // Client verbs ignore "set src" checks
            // Deviates from BYOND, where anything but usr and world shows the verb in the statpanel but is not executable
            return true;
        } else if (src is DreamObjectAtom atom) {
            var appearance = _atomManager.MustGetAppearance(atom);
            if (appearance.Verbs.Contains(verb.VerbId.Value) is not true) // Inside atom.verbs?
                return false;
        }

        var verbInfo = _verbs[verb.VerbId.Value];

        // Check that "set src = ..." allows execution in this instance
        switch (verbInfo.Accessibility) {
            case VerbAccessibility.Usr:
                return src == connection.Mob;
            case VerbAccessibility.InUsr:
                if (src is not DreamObjectMovable srcMovable)
                    return false;

                return srcMovable.Loc == connection.Mob;
            case VerbAccessibility.UsrLoc:
                return src == connection.Mob?.Loc;
            case VerbAccessibility.View or VerbAccessibility.InView or VerbAccessibility.Range or VerbAccessibility.InRange:
                return IsInRange(connection.Mob, src, verbInfo.SrcRange);
            case VerbAccessibility.OView or VerbAccessibility.InOView or VerbAccessibility.ORange or VerbAccessibility.InORange:
                return src != connection.Mob && (src as DreamObjectMovable)?.Loc != connection.Mob &&
                       IsInRange(connection.Mob, src, verbInfo.SrcRange);
            default:
                // TODO: All the other kinds
                return true;
        }
    }

    private bool IsInRange(DreamObjectMob? mob, DreamObject src, int range) {
        if (range == VerbInfo.NoRange || mob == null || src is not DreamObjectAtom atom)
            return true;

        // In a locker the mob reaches only the locker and what's in there with it
        var movable = src as DreamObjectMovable;
        if (src == mob || movable?.Loc == mob)
            return true;
        if (mob.Loc is DreamObjectMovable holder)
            return src == holder || movable?.Loc == holder;

        var from = _atomManager.GetAtomPosition(mob);
        var to = _atomManager.GetAtomPosition(atom);
        if (from.Z != to.Z) // A ship and its surroundings can be on different levels
            return from.Z != 0 && to.Z != 0;
        if (Distance(from, to) <= range)
            return true;

        if (movable != null) {
            foreach (var covered in movable.CoveredTurfs) {
                if (Distance(from, (covered.X, covered.Y, covered.Z)) <= range)
                    return true;
            }
        }

        return false;
    }

    private static int Distance((int X, int Y, int Z) a, (int X, int Y, int Z) b) =>
        Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
}
