using System.Threading.Tasks;
using OpenDreamClient.Interface;
using OpenDreamClient.Rendering;
using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Asynchronous;
using Robust.Shared.Timing;

namespace OpenDreamClient;

public sealed partial class ClientVerbSystem : VerbSystem {
    [Dependency] private IDreamInterfaceManager _interfaceManager = default!;
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private ITaskManager _taskManager = default!;
    [Dependency] private IOverlayManager _overlayManager = default!;
    [Dependency] private TransformSystem _transformSystem = default!;

    private EntityQuery<DMISpriteComponent> _spriteQuery;
    private EntityQuery<DreamMobSightComponent> _sightQuery;

    private readonly Dictionary<int, VerbInfo> _verbs = new();
    private List<int>? _clientVerbs;

    public override void Initialize() {
        _spriteQuery = _entityManager.GetEntityQuery<DMISpriteComponent>();
        _sightQuery = _entityManager.GetEntityQuery<DreamMobSightComponent>();

        SubscribeNetworkEvent<AllVerbsEvent>(OnAllVerbsEvent);
        SubscribeNetworkEvent<RegisterVerbEvent>(OnRegisterVerbEvent);
        SubscribeNetworkEvent<UpdateClientVerbsEvent>(OnUpdateClientVerbsEvent);
    }

    public override void Shutdown() {
        _verbs.Clear();
        _clientVerbs = null;
    }

    /// <summary>
    /// Prompt the user for the arguments to a verb, then ask the server to execute it
    /// </summary>
    /// <param name="src">The target of the verb</param>
    /// <param name="verbId">ID of the verb to execute</param>
    public async void ExecuteVerb(ClientObjectReference src, int verbId) {
        var verbInfo = _verbs[verbId];

        var arguments = await PromptVerbArguments(verbInfo);
        if (arguments == null)
            return; // Cancelled

        OpenDreamClient.Input.MouseInputSystem.FlushPendingInput();
        RaiseNetworkEvent(new ExecuteVerbEvent(src, verbId, arguments));
    }

    /// <summary>
    /// Ask the server to execute a verb with the given arguments
    /// </summary>
    /// <param name="src">The target of the verb</param>
    /// <param name="verbId">ID of the verb to execute</param>
    /// <param name="arguments">Arguments to the verb</param>
    /// <remarks>The server will not execute the verb if the arguments are invalid</remarks> // TODO: I think the server actually just errors, fix that
    public void ExecuteVerb(ClientObjectReference src, int verbId, object?[] arguments) {
        OpenDreamClient.Input.MouseInputSystem.FlushPendingInput();
        RaiseNetworkEvent(new ExecuteVerbEvent(src, verbId, arguments));
    }

    public void StartRepeatingVerb(ClientObjectReference src, int verbId) {
        OpenDreamClient.Input.MouseInputSystem.FlushPendingInput();
        RaiseNetworkEvent(new RegisterRepeatVerbEvent(src, verbId));
    }

    public void StopRepeatingVerb(ClientObjectReference src, int verbId) {
        OpenDreamClient.Input.MouseInputSystem.FlushPendingInput();
        RaiseNetworkEvent(new UnregisterRepeatVerbEvent(src, verbId));
    }

    public IEnumerable<VerbInfo> GetAllVerbs() {
        return _verbs.Values;
    }

    /// <summary>
    /// Find all the verbs the client is currently capable of executing
    /// </summary>
    /// <param name="ignoreHiddenAttr">Whether to ignore "set hidden = TRUE"</param>
    /// <returns>The ID, src, and information of every executable verb</returns>
    public IEnumerable<(int Id, ClientObjectReference Src, VerbInfo VerbInfo)> GetExecutableVerbs(bool ignoreHiddenAttr = false) {
        var mob = GetMob();
        sbyte? seeInvisibility = null;
        if (mob != null) {
            _sightQuery.TryGetComponent(mob.Value, out var mobSight);

            seeInvisibility = mobSight?.SeeInvisibility;
        }

        // First, the verbs attached to our client
        if (_clientVerbs != null) {
            foreach (var verbId in _clientVerbs) {
                if (!_verbs.TryGetValue(verbId, out var verb))
                    continue;
                if (verb.IsHidden(ignoreHiddenAttr, seeInvisibility ?? 0))
                    continue; // TODO: How do invisible client verbs work when you don't have a mob?

                yield return (verbId, ClientObjectReference.Client, verb);
            }
        }

        // Then, the verbs on objects around us
        var viewOverlay = _overlayManager.GetOverlay<DreamViewOverlay>();
        foreach (var entity in VerbSources(viewOverlay.EntitiesInView, mob)) {
            if (!_spriteQuery.TryGetComponent(entity, out var sprite))
                continue;
            if (sprite.Icon.Appearance is not { } appearance)
                continue;

            foreach (var verbId in appearance.Verbs) {
                if (!_verbs.TryGetValue(verbId, out var verb))
                    continue;
                // No sight data (no mob, or a mob that has none yet): as for the client's own verbs, 0.
                // A null here threw and no object verb was listed at all.
                if (verb.IsHidden(ignoreHiddenAttr, seeInvisibility ?? 0))
                    continue;

                var src = new ClientObjectReference(_entityManager.GetNetEntity(entity));

                // Check the verb's "set src" allows us to execute this
                switch (verb.Accessibility) {
                    case VerbAccessibility.Usr:
                        if (entity != mob)
                            continue;

                        break;
                    case VerbAccessibility.InUsr:
                        if (_transformSystem.GetParentUid(entity) != mob)
                            continue;

                        break;
                    // TODO: All the other kinds
                }

                yield return (verbId, src, verb);
            }
        }

        // TODO: Turfs, Areas
    }

    /// <summary>
    /// The client's mob. The view is attached to client.eye, which is not the mob when the mob is in a pod or the
    /// eye is on a camera; the server sends the mob apart. Before that comes, the eye.
    /// </summary>
    public EntityUid? GetMob() {
        if (_interfaceManager.Mob.IsValid() && _entityManager.TryGetEntity(_interfaceManager.Mob, out var mob))
            return mob;

        return _playerManager.LocalEntity;
    }

    /// <summary>The atoms in view, then the mob and what it holds if they are not in view: BYOND always offers those.</summary>
    private IEnumerable<EntityUid> VerbSources(HashSet<EntityUid> inView, EntityUid? mob) {
        foreach (var entity in inView)
            yield return entity;

        if (mob == null || inView.Contains(mob.Value) || !_entityManager.TryGetComponent<TransformComponent>(mob.Value, out var xform))
            yield break;

        yield return mob.Value;
        var children = xform.ChildEnumerator;
        while (children.MoveNext(out var child)) {
            if (!inView.Contains(child))
                yield return child;
        }
    }

    /// <summary>
    /// Find all the verbs the client is currently capable of executing on the given target
    /// </summary>
    /// <param name="target">The target of the verb</param>
    /// <returns>The ID, src, and information of every executable verb</returns>
    public IEnumerable<(int Id, ClientObjectReference Src, VerbInfo VerbInfo)> GetExecutableVerbs(ClientObjectReference target) {
        foreach (var verb in GetExecutableVerbs()) {
            DreamValueType? targetType = verb.VerbInfo.GetTargetType();
            if (targetType == null) {
                // Verbs without a target but an "in view()/range()" accessibility will still show
                if (verb.Src.Equals(target) &&
                    verb.VerbInfo.Accessibility
                        is VerbAccessibility.InRange or VerbAccessibility.InORange
                        or VerbAccessibility.InView or VerbAccessibility.InOView)
                    yield return verb;

                continue;
            }

            // "in oview()" or "in orange()": not on usr (TGMC's Pull was offered on yourself)
            if (verb.VerbInfo.Arguments[0].ExcludesUsr && target.Type == ClientObjectReference.RefType.Entity &&
                _entityManager.GetEntity(target.Entity) == GetMob())
                continue;

            if (targetType == DreamValueType.Anything) {
                yield return verb;
            } else {
                switch (target.Type) {
                    case ClientObjectReference.RefType.Entity:
                        var entity = _entityManager.GetEntity(target.Entity);
                        var isMob = _entityManager.HasComponent<DreamMobSightComponent>(entity);

                        if ((targetType & DreamValueType.Mob) != 0x0 && isMob)
                            yield return verb;
                        if ((targetType & DreamValueType.Obj) != 0x0 && !isMob)
                            yield return verb;

                        break;
                    case ClientObjectReference.RefType.Turf:
                        if ((targetType & DreamValueType.Turf) != 0x0)
                            yield return verb;

                        break;
                }
            }
        }
    }

    /// <summary>
    /// Look for a verb with the given command-name that the client can execute
    /// </summary>
    /// <param name="commandName">Command-name to look for</param>
    /// <returns>The ID, target, and verb information if a verb was found</returns>
    /// <param name="exact">Typed in the command bar: BYOND takes only the form with hyphens there</param>
    public (int Id, ClientObjectReference Src, VerbInfo VerbInfo)? FindVerbWithCommandName(string commandName, bool exact = false) {
        // "my_verb" is the command "my-verb". The underscore form still works in a macro or a skin command.
        if (!exact)
            commandName = commandName.Replace('_', '-');
        foreach (var verb in GetExecutableVerbs(true)) {
            if (verb.VerbInfo.GetCommandName().Replace('_', '-') == commandName)
                return verb;
        }

        return null;
    }

    /// <summary>
    /// A typed atom argument ("poke bob"): the atom in view with that name, any case; else the one whose name starts
    /// with it. Only obj and mob (a mob has sight). A space in a name is typed as a hyphen.
    /// </summary>
    /// <param name="exact">Typed in the command bar: BYOND takes only a whole name there</param>
    public ClientObjectReference? FindAtomArgument(string typed, DreamValueType types, bool exact = false) {
        ClientObjectReference? prefixMatch = null;
        var prefixCount = 0;
        foreach (var (reference, name) in AtomArguments(types)) {
            if (name.Equals(typed, StringComparison.OrdinalIgnoreCase))
                return reference;
            if (name.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) {
                prefixMatch = reference;
                prefixCount++;
            }
        }

        return prefixCount == 1 && !exact ? prefixMatch : null;
    }

    /// <summary>The atoms in view that can be a typed argument of these types, each with its name as typed</summary>
    public IEnumerable<(ClientObjectReference Atom, string Name)> AtomArguments(DreamValueType types) {
        var appearanceSystem = _entityManager.System<ClientAppearanceSystem>();
        var viewOverlay = _overlayManager.GetOverlay<DreamViewOverlay>();
        foreach (var entity in viewOverlay.EntitiesInView) {
            var isMob = _sightQuery.HasComponent(entity);
            if (!((types & DreamValueType.Mob) != 0 && isMob) && !((types & DreamValueType.Obj) != 0 && !isMob))
                continue;

            var reference = new ClientObjectReference(_entityManager.GetNetEntity(entity));
            var name = appearanceSystem.GetNameUnformatted(reference);
            if (!string.IsNullOrEmpty(name))
                yield return (reference, name.Replace(' ', '-'));
        }
    }

    /// <summary>
    /// Open prompt windows for the user to enter the arguments to a verb
    /// </summary>
    /// <param name="verbInfo">The verb to get arguments for</param>
    /// <returns>The values the user gives, or null when the user cancelled</returns>
    private async Task<object?[]?> PromptVerbArguments(VerbInfo verbInfo) {
        var argumentCount = verbInfo.Arguments.Length;
        var arguments = (argumentCount > 0) ? new object?[argumentCount] : Array.Empty<object?>();

        for (int i = 0; i < argumentCount; i++) {
            var arg = verbInfo.Arguments[i];
            var tcs = new TaskCompletionSource<(DreamValueType, object?)>();

            // BYOND's prompt for a verb argument has Cancel (and its X): it stops the verb.
            // An argument that takes null gets null, as before.
            _taskManager.RunOnMainThread(() => {
                _interfaceManager.Prompt(arg.Types | DreamValueType.Null, verbInfo.Name, arg.Name, string.Empty, (type, value) => {
                    tcs.SetResult((type, value));
                });
            });

            var (responseType, response) = await tcs.Task; // Wait for this prompt to finish before moving on to the next
            if (responseType == DreamValueType.Null && (arg.Types & DreamValueType.Null) == 0)
                return null;
            arguments[i] = response;
        }

        return arguments;
    }

    private void OnAllVerbsEvent(AllVerbsEvent e) {
        _verbs.EnsureCapacity(e.Verbs.Count);

        for (int i = 0; i < e.Verbs.Count; i++) {
            var verb = e.Verbs[i];

            _verbs[i] = verb; // A RegisterVerbEvent can come first
        }

        _interfaceManager.DefaultInfo?.RefreshVerbs(this);
    }

    private void OnRegisterVerbEvent(RegisterVerbEvent e) {
        _verbs[e.VerbId] = e.VerbInfo;
    }

    private void OnUpdateClientVerbsEvent(UpdateClientVerbsEvent e) {
        _clientVerbs = e.VerbIds;
        _interfaceManager.DefaultInfo?.RefreshVerbs(this);
    }

    public void RefreshVerbs() {
        _interfaceManager.DefaultInfo?.RefreshVerbs(this);
    }
}
