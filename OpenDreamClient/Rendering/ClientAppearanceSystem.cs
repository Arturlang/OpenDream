using System.Diagnostics.CodeAnalysis;
using OpenDreamClient.Interface;
using OpenDreamShared.Dream;
using SharedAppearanceSystem = OpenDreamShared.Rendering.SharedAppearanceSystem;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Prototypes;
using OpenDreamClient.Resources;
using OpenDreamClient.Resources.ResourceTypes;
using OpenDreamShared.Network.Messages;
using OpenDreamShared.Resources;
using Robust.Client.Player;
using Robust.Shared.Map;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;

namespace OpenDreamClient.Rendering;

internal sealed partial class ClientAppearanceSystem : SharedAppearanceSystem {
    public sealed class Flick {
        public readonly DMIResource Icon;
        public readonly string? IconState;

        private int _animationFrame;
        private long _nextFrame;

        private DMIParser.ParsedDMIFrame[] Frames => Icon.Description.GetStateOrDefault(IconState)?.GetFrames(AtomDirection.South) ?? [];

        public Flick(DMIResource icon, string? iconState, long startTick) {
            Icon = icon;
            IconState = iconState;

            var frames = Frames;
            if (frames.Length > 0)
                _nextFrame = startTick + Frames[0].Delay.Ticks;
        }

        /// <summary>
        ///     True once the flicked animation has played out. The atom must then go
        ///     back to its own icon entirely - icon, state and frame.
        /// </summary>
        public bool Finished { get; private set; }

        /// <summary>
        ///     The frame to draw. A pure read: advancing is <see cref="Advance"/>'s job,
        ///     because both the expiry check and the renderer ask for the frame every
        ///     tick, and advancing in the getter made flicks play at double speed.
        /// </summary>
        public int CurrentFrame => _animationFrame;

        public void Advance(IGameTiming gameTiming) {
            var frames = Frames;
            if (frames.Length == 0) {
                Finished = true;
                return;
            }

            while (!Finished && gameTiming.CurTime.Ticks >= _nextFrame) {
                _animationFrame++;
                if (_animationFrame >= frames.Length) {
                    _animationFrame = frames.Length - 1;
                    Finished = true;
                    return;
                }

                var delayTicks = frames[_animationFrame].Delay.Ticks;
                if (delayTicks <= 0) {
                    // A zero delay would spin this loop forever; treat it as the end.
                    Finished = true;
                    return;
                }

                _nextFrame += delayTicks;
            }
        }
    }

    private Dictionary<uint, ImmutableAppearance> _appearances = new();
    private readonly Dictionary<uint, List<Action<ImmutableAppearance>>> _appearanceLoadCallbacks = new();

    /// <summary>Appearances that states use but that have not come yet (test probe)</summary>
    public int WaitingAppearances => _appearanceLoadCallbacks.Count;

    /// <summary>Appearances the client has (performance display)</summary>
    public int AppearanceCount => _appearances.Count;

    /// <summary>Animation events held back (test probe): count, and the appearance the first one waits for</summary>
    public string WaitingAnimationsInfo {
        get {
            var sb = new System.Text.StringBuilder();
            foreach (var (ent, list) in _waitingAnimations)
                sb.Append($"{ent}:{list.Count}:t{list[0].TargetAppearanceId}{(_appearances.ContainsKey(list[0].TargetAppearanceId) ? "+" : "-")} ");
            return sb.ToString();
        }
    }

    private readonly Dictionary<uint, DreamIcon> _turfIcons = new();
    /// <summary>Animation events held back, by net entity: the atom can be one this client does not have yet</summary>
    private readonly Dictionary<NetEntity, List<AnimationEvent>> _waitingAnimations = new();
    /// <summary>Since when the first held event of each atom waits</summary>
    private readonly Dictionary<NetEntity, TimeSpan> _waitingSince = new();
    /// <summary>Atoms with held events that wait for the sprite, not for an appearance</summary>
    private readonly HashSet<NetEntity> _waitingForSprite = new();
    private static readonly TimeSpan MaxAnimationWait = TimeSpan.FromSeconds(2);

    /// <summary>Atoms with held animation events (test probe)</summary>
    public int WaitingAnimationCount => _waitingAnimations.Count;
    private readonly Dictionary<DreamFilter, ShaderInstance> _filterShaders = new();

    // The filters used this frame. Kept apart from the filters: a key that changes breaks the dictionary.
    private readonly HashSet<DreamFilter> _usedFilters = new();

    // The frame of each icon used by an alpha or layer filter: texture, y-up UV rect, size in pixels
    private readonly Dictionary<int, (Texture Texture, Box2 Rect, Vector2 Size)> _iconFrames = new();
    private readonly Dictionary<(int X, int Y, int Z), Flick> _turfFlicks = new();
    private readonly Dictionary<EntityUid, Flick> _movableFlicks = new();
    private bool _receivedAllAppearancesMsg;
    private float _refreshVerbRemainingTime = 0.5f;
    private readonly float _refreshVerbPeriod = 0.5f;

    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private IDreamResourceManager _dreamResourceManager = default!;
    [Dependency] private IDreamInterfaceManager _interfaceManager = default!;
    [Dependency] private TransformSystem _transformSystem = default!;
    [Dependency] private IGameTiming _gameTiming = default!;
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private DMISpriteSystem _spriteSystem = default!;
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private SharedMapSystem _mapManager = default!;
    [Dependency] private MapSystem _mapSystem = default!;
    [Dependency] private DreamLevelSystem _levelSystem = default!;
    [Dependency] private IPrototypeManager _protoManager = default!;
    [Dependency] private IRobustSerializer _serializer = default!;
    [Dependency] private ClientVerbSystem _verbSystem = default!;

    public override void Initialize() {
        UpdatesOutsidePrediction = true;

        SubscribeNetworkEvent<NewAppearancesEvent>(OnNewAppearances);
        SubscribeNetworkEvent<RemoveAppearancesEvent>(OnRemoveAppearances);
        SubscribeNetworkEvent<AnimationEvent>(OnAnimation);
        SubscribeNetworkEvent<AnimationEventsBatch>(OnAnimationBatch);
        SubscribeNetworkEvent<FlickEvent>(OnFlick);
        SubscribeNetworkEvent<FlickEventsBatch>(OnFlickBatch);
        SubscribeLocalEvent<DMISpriteComponent, WorldAABBEvent>(OnWorldAABB);
    }

    public override void Shutdown() {
        _receivedAllAppearancesMsg = false;
        _appearances.Clear();
        _pendingAppearances.Clear();
        _appearanceLoadCallbacks.Clear();
        _turfIcons.Clear();
        _animatedTurfs.Clear();
        _waitingTurfAnimations.Clear();
        _filterShaders.Clear();
        _premultFilterShaders.Clear();
        _iconFrames.Clear();
        _turfFlicks.Clear();
        _movableFlicks.Clear();
        _waitingAnimations.Clear();
        _waitingSince.Clear();
        _waitingForSprite.Clear();
    }

    public override void Update(float frameTime) {
        foreach (var (flickKey, flick) in _turfFlicks) {
            flick.Advance(_gameTiming);
            if (flick.Finished)
                _turfFlicks.Remove(flickKey);
        }

        foreach (var (flickKey, flick) in _movableFlicks) {
            flick.Advance(_gameTiming);
            if (flick.Finished)
                _movableFlicks.Remove(flickKey);
        }

        if (_waitingSince.Count > 0)
            PruneWaitingAnimations();

        _refreshVerbRemainingTime -= frameTime;
        if (_refreshVerbRemainingTime < 0) {
            _refreshVerbRemainingTime = _refreshVerbPeriod;
            _verbSystem.RefreshVerbs();
        }
    }

    public void SetAllAppearances(Dictionary<uint, ImmutableAppearance> appearances) {
        // An appearance that came before this table and is not in it is newer than the table: it stays
        var early = 0;
        foreach (var (id, appearance) in appearances) {
            _pendingAppearances[id] = appearance;
        }

        foreach (var id in _pendingAppearances.Keys) {
            if (!appearances.ContainsKey(id))
                early++;
        }

        _appearances = new(appearances.Count);
        _receivedAllAppearancesMsg = true;
        if (early > 0)
            AppearanceSawmill.Info($"{early} appearances came before the table of {appearances.Count} and are not in it: kept");

        ResolvePending();
    }

    private static readonly ISawmill AppearanceSawmill = Logger.GetSawmill("opendream.appearance");

    /// <summary>Appearances that are not in use yet: they came before the table of all appearances, or an overlay or
    /// underlay of them (or of one of those) is not here.</summary>
    private readonly Dictionary<uint, ImmutableAppearance> _pendingAppearances = new();

    private readonly List<uint> _pendingReady = new();
    private readonly HashSet<uint> _pendingBlocked = new();
    private int _pendingWarnings;
    private int _lastBlocked;

    /// <summary>
    /// Moves the pending appearances whose overlays and underlays are all here to the table, and runs their load
    /// callbacks. One with an overlay that is not here waits: it must not break the others of its batch.
    /// </summary>
    private void ResolvePending() {
        if (_pendingAppearances.Count == 0)
            return;

        // Blocked: an overlay is in neither table, or is blocked itself
        _pendingBlocked.Clear();
        bool changed;
        do {
            changed = false;
            foreach (var (id, appearance) in _pendingAppearances) {
                if (_pendingBlocked.Contains(id))
                    continue;
                if (!appearance.HasUnknownOverlay(_appearances, _pendingAppearances, out var missing) && !HasBlockedOverlay(appearance))
                    continue;

                _pendingBlocked.Add(id);
                changed = true;
                if (missing != 0 && _pendingWarnings++ < 20)
                    AppearanceSawmill.Warning($"Appearance {id} waits for its overlay {missing}, which the client does not have");
            }
        } while (changed && _pendingBlocked.Count > 0);

        if (_pendingBlocked.Count != _lastBlocked) {
            if (_pendingBlocked.Count < _lastBlocked && _pendingWarnings <= 40)
                AppearanceSawmill.Info($"{_lastBlocked - _pendingBlocked.Count} appearances that waited for an overlay are complete; {_pendingBlocked.Count} wait");
            _lastBlocked = _pendingBlocked.Count;
        }

        _pendingReady.Clear();
        foreach (var (id, appearance) in _pendingAppearances) {
            if (_pendingBlocked.Contains(id))
                continue;

            _appearances[id] = appearance;
            _pendingReady.Add(id);
        }

        foreach (var id in _pendingReady) {
            _pendingAppearances.Remove(id);
            _appearances[id].ResolveOverlays(this);
        }

        // Callbacks in another pass: all appearances are whole first (an animation that waits for its target
        // also needs its start, later in the batch)
        foreach (var id in _pendingReady) {
            // Once: a callback kept would hold its icon and run again
            if (_appearanceLoadCallbacks.Remove(id, out var callbacks)) {
                foreach (var callback in callbacks) callback(_appearances[id]);
            }
        }
    }

    private bool HasBlockedOverlay(ImmutableAppearance appearance) {
        if (_pendingBlocked.Count == 0)
            return false;

        foreach (var id in appearance.UnresolvedOverlayIds()) {
            if (_pendingBlocked.Contains(id))
                return true;
        }

        return false;
    }

    public void LoadAppearance(uint appearanceId, Action<ImmutableAppearance> loadCallback) {
        if (_appearances.TryGetValue(appearanceId, out var appearance) && _receivedAllAppearancesMsg) {
            loadCallback(appearance);
            return;
        }

        if (!_appearanceLoadCallbacks.ContainsKey(appearanceId)) {
            _appearanceLoadCallbacks.Add(appearanceId, new());
        }

        _appearanceLoadCallbacks[appearanceId].Add(loadCallback);
    }

    public DreamIcon GetTurfIcon(uint turfId) {
        uint appearanceId = turfId;

        if (!_turfIcons.TryGetValue(appearanceId, out var icon)) {
            icon = new DreamIcon(_spriteSystem.RenderTargetPool, _interfaceManager, _gameTiming, _clyde, this, appearanceId);
            _turfIcons.Add(appearanceId, icon);
        }

        return icon;
    }

    /// <summary>The opacity of the turf's drawn appearance, or null if it hasn't been drawn yet</summary>
    public bool? DrawnTurfOpacity(Tile tile) =>
        !tile.IsEmpty && _turfIcons.TryGetValue((uint)tile.TypeId, out var icon) ? icon.Appearance?.Opacity : null;

    /// <summary>For the test probe: the last NewAppearancesEvent, as "client tick/count"</summary>
    public string LastNewAppearances = string.Empty;

    private byte[]? _newAppearancesBuffer;

    private void OnNewAppearances(NewAppearancesEvent e) {
        using var data = new System.IO.MemoryStream(e.Data);
        var decompressed = MsgAllAppearances.DecompressAppearances(data, ref _newAppearancesBuffer);
        var count = decompressed.ReadInt32();
        LoopStats.DipAdd("appearances_new", count);

        for (int i = 0; i < count; i++) {
            var appearance = new ImmutableAppearance(decompressed, _serializer);
            _pendingAppearances[appearance.MustGetId()] = appearance;
        }

        LastNewAppearances = $"{_gameTiming.CurTick.Value}/{count}";

        // If we haven't received the MsgAllAppearances yet, leave this initialization for later
        if (!_receivedAllAppearancesMsg)
            return;

        ResolvePending();
    }

    private void OnRemoveAppearances(RemoveAppearancesEvent e) {
        foreach (var appearanceId in e.Appearances) {
            _appearances.Remove(appearanceId);
            _pendingAppearances.Remove(appearanceId);
            _appearanceLoadCallbacks.Remove(appearanceId);
        }
    }

    private void OnAnimationBatch(AnimationEventsBatch batch) {
        foreach (var e in batch.Events)
            OnAnimation(e);
    }

    /// <summary>
    /// Each animated turf has its own icon while it animates; the icons of turfs are shared by appearance. Before, a
    /// turf's animate() went to the icon of its end appearance, which no turf drew for chained steps (each made a new
    /// look): TGMC's Shake() on the floor around a raging Ravager did nothing (T76).
    /// </summary>
    private readonly Dictionary<(int X, int Y, int Z), DreamIcon> _animatedTurfs = new();
    private readonly Dictionary<(int X, int Y, int Z), List<AnimationEvent>> _waitingTurfAnimations = new();

    /// <summary>The icon of a turf with a running animation, if any</summary>
    /// <param name="again">Also return an animation that ended earlier this frame, its icon is still in use</param>
    public DreamIcon? GetAnimatedTurf(int x, int y, int z, bool again = false) {
        if (_animatedTurfs.Count == 0 || !_animatedTurfs.TryGetValue((x, y, z), out var icon))
            return null;
        if (icon.Animating || again)
            return icon;

        _animatedTurfs.Remove((x, y, z));
        icon.Dispose();
        return null;
    }

    private void OnTurfAnimation(AnimationEvent e) {
        var key = (e.TurfX, e.TurfY, e.TurfZ);
        if (_waitingTurfAnimations.TryGetValue(key, out var waiting)) {
            waiting.Add(e);
            return;
        }

        if (!TryRunTurfAnimation(key, e, out var missing)) {
            _waitingTurfAnimations[key] = new List<AnimationEvent> { e };
            LoadAppearance(missing, _ => RunWaitingTurfAnimations(key));
        }
    }

    private void RunWaitingTurfAnimations((int X, int Y, int Z) key) {
        if (!_waitingTurfAnimations.TryGetValue(key, out var waiting))
            return;

        while (waiting.Count > 0) {
            if (!TryRunTurfAnimation(key, waiting[0], out var missing)) {
                LoadAppearance(missing, _ => RunWaitingTurfAnimations(key));
                return;
            }

            waiting.RemoveAt(0);
        }

        _waitingTurfAnimations.Remove(key);
    }

    private bool TryRunTurfAnimation((int X, int Y, int Z) key, AnimationEvent e, out uint missing) {
        missing = e.TargetAppearanceId;
        _animatedTurfs.TryGetValue(key, out var icon);
        if (e.Stop) {
            icon?.StopAppearanceAnimation(e.Tag);
            return true;
        }

        if (!_receivedAllAppearancesMsg || !_appearances.TryGetValue(e.TargetAppearanceId, out var targetAppearance))
            return false;

        ImmutableAppearance? startAppearance = null;
        if (e.StartAppearanceId is { } startId && !_appearances.TryGetValue(startId, out startAppearance)) {
            missing = startId;
            return false;
        }

        if (icon == null) {
            icon = new DreamIcon(_spriteSystem.RenderTargetPool, _interfaceManager, _gameTiming, _clyde, this,
                e.StartAppearanceId ?? e.TargetAppearanceId);
            _animatedTurfs[key] = icon;
            TileMarks.Shared.Mark(new Vector2i(key.X, key.Y), key.Z);
        }

        icon.StartAppearanceAnimation(targetAppearance, e.Duration, e.Easing, e.Loop, e.Flags, e.Delay, e.ChainAnim, e.Tag,
            e.Command, null, startAppearance);
        return true;
    }

    private void OnAnimation(AnimationEvent e) {
        if (e.Entity == NetEntity.Invalid && e.TurfZ != 0) {
            OnTurfAnimation(e);
            return;
        }

        if(e.Entity == NetEntity.Invalid && e.TurfId is not null) { //it's a turf or area
            if(_turfIcons.TryGetValue(e.TurfId.Value-1, out var turfIcon)) {
                if (e.Stop) {
                    turfIcon.StopAppearanceAnimation(e.Tag);
                    return;
                }

                LoadAppearance(e.TargetAppearanceId, targetAppearance => {
                    turfIcon.StartAppearanceAnimation(targetAppearance, e.Duration, e.Easing, e.Loop, e.Flags, e.Delay, e.ChainAnim, e.Tag, e.Command, null);
                });
            }
        } else { //image or movable
            var net = e.Entity;
            if (net == NetEntity.Invalid)
                return;
            if (_waitingAnimations.TryGetValue(net, out var waiting)) {
                waiting.Add(e);
                return;
            }

            // An atom made and animated in one tick: the animation can come before the atom. It was dropped, and
            // the atom showed its end at once. It waits for the sprite now (SpriteArrived).
            EntityUid ent = _entityManager.GetEntity(net);
            if (!_entityManager.HasComponent<DMISpriteComponent>(ent)) {
                HoldAnimation(net, e);
                _waitingForSprite.Add(net);
                return;
            }

            if (!TryRunAnimation(ent, e, out var missing)) {
                HoldAnimation(net, e);
                LoadAppearance(missing, _ => RunWaitingAnimations(net));
            }
        }
    }

    /// <summary>For the test probe: how many times an animation began to wait for its atom</summary>
    public int HeldAnimationsTotal;

    private void HoldAnimation(NetEntity net, AnimationEvent e) {
        HeldAnimationsTotal++;
        _waitingAnimations[net] = new List<AnimationEvent> { e }; // not [e]: the sandbox forbids what that compiles to
        _waitingSince[net] = _gameTiming.RealTime;
    }

    private void StopWaiting(NetEntity net) {
        _waitingAnimations.Remove(net);
        _waitingSince.Remove(net);
        _waitingForSprite.Remove(net);
    }

    /// <summary>
    /// Drops held events that wait too long: for an atom that never came (made and deleted in one tick) or an
    /// appearance that never came. The rest of an atom's events then run.
    /// </summary>
    private void PruneWaitingAnimations() {
        var now = _gameTiming.RealTime;
        List<NetEntity>? late = null;
        foreach (var (net, since) in _waitingSince) {
            if (now - since > MaxAnimationWait)
                (late ??= new()).Add(net);
        }

        if (late == null)
            return;

        foreach (var net in late) {
            if (_waitingForSprite.Contains(net) || !_waitingAnimations.TryGetValue(net, out var waiting)) {
                StopWaiting(net);
                continue;
            }

            waiting.RemoveAt(0);
            _waitingSince[net] = now;
            RunWaitingAnimations(net);
        }
    }

    /// <summary>
    /// Runs an entity's animation event, if its target appearance is here. The events must run in the order they came:
    /// a step back to a known appearance ran before earlier steps that waited for new ones (a spin went back and forth).
    /// </summary>
    private bool TryRunAnimation(EntityUid ent, AnimationEvent e, out uint missing) {
        missing = e.TargetAppearanceId;
        if (!_entityManager.TryGetComponent<DMISpriteComponent>(ent, out var sprite))
            return true;

        // A kept step that ran already (from its event, then again in the sprite's state), or of an older sequence
        if (e.Serial != 0 && (e.Serial < sprite.AnimSerial || (e.Serial == sprite.AnimSerial && e.Index <= sprite.AnimIndex)))
            return true;

        if (e.Stop) {
            if (e.Serial != 0)
                (sprite.AnimSerial, sprite.AnimIndex) = (e.Serial, e.Index);
            sprite.Icon.StopAppearanceAnimation(e.Tag);
            return true;
        }

        if (!_receivedAllAppearancesMsg || !_appearances.TryGetValue(e.TargetAppearanceId, out var targetAppearance))
            return false;

        ImmutableAppearance? startAppearance = null;
        if (e.StartAppearanceId is { } startId)
            _appearances.TryGetValue(startId, out startAppearance);

        // Wait for the start look. A new atom animated in the tick it was made: its own look can still be on its way.
        // The server sends new looks in their own message, so under lag the event can come first (MISC-19): with no
        // start, the step started from the end look, animated nothing, and the atom jumped to its end (a tile)
        if (startAppearance == null && e.StartAppearanceId is { } waitId) {
            missing = waitId;
            return false;
        }

        if (e.Serial != 0) {
            sprite.AnimSerial = e.Serial;
            sprite.AnimIndex = e.Index;
        }

        sprite.Icon.StartAppearanceAnimation(targetAppearance, e.Duration, e.Easing, e.Loop, e.Flags, e.Delay, e.ChainAnim, e.Tag, e.Command,
            command => _interfaceManager.RunServerCommand(command, e.Entity, e.AtomRef), startAppearance);
        return true;
    }

    /// <summary>A sprite state's looping animate() steps: those not run yet run now, as if their events came</summary>
    public void ReplayLoops(SharedAppearanceSystem.AnimationEvent[] steps) {
        foreach (var e in steps)
            OnAnimation(e);
    }

    /// <summary>A sprite's state came: animations that came before its atom run now</summary>
    public void SpriteArrived(EntityUid ent) {
        if (_waitingForSprite.Count == 0)
            return;

        var net = _entityManager.GetNetEntity(ent);
        if (!_waitingForSprite.Remove(net))
            return;

        // Much later the animation is over; do not play it late
        if (_gameTiming.RealTime - _waitingSince[net] > MaxAnimationWait) {
            StopWaiting(net);
            return;
        }

        _waitingSince[net] = _gameTiming.RealTime;
        RunWaitingAnimations(net);
    }

    private void RunWaitingAnimations(NetEntity net) {
        if (!_waitingAnimations.TryGetValue(net, out var waiting))
            return;

        var ent = _entityManager.GetEntity(net);
        if (!_entityManager.HasComponent<DMISpriteComponent>(ent)) {
            _waitingForSprite.Add(net); // SpriteArrived runs them, or they are dropped
            return;
        }

        while (waiting.Count > 0) {
            if (!TryRunAnimation(ent, waiting[0], out var missing)) {
                LoadAppearance(missing, _ => RunWaitingAnimations(net));
                return;
            }

            waiting.RemoveAt(0);
        }

        StopWaiting(net);
    }

    private void OnFlickBatch(FlickEventsBatch batch) {
        foreach (var e in batch.Events)
            OnFlick(e);
    }

    private void OnFlick(FlickEvent e) {
        _dreamResourceManager.LoadResourceAsync<DMIResource>(e.IconId, icon => {
            var flick = new Flick(icon, e.IconState, _gameTiming.CurTime.Ticks);

            switch (e.ClientRef.Type) {
                case ClientObjectReference.RefType.Turf:
                    _turfFlicks[(e.ClientRef.TurfX, e.ClientRef.TurfY, e.ClientRef.TurfZ)] = flick;
                    TileMarks.Shared.Mark(new Vector2i(e.ClientRef.TurfX, e.ClientRef.TurfY), e.ClientRef.TurfZ);
                    break;
                case ClientObjectReference.RefType.Entity: {
                    if (!_entityManager.TryGetEntity(e.ClientRef.Entity, out var entity))
                        return;

                    _movableFlicks[entity.Value] = flick;
                    SpriteChanges.Entity(entity.Value, SpriteChanges.Source.Flick);
                    break;
                }
            }
        });
    }

    private void OnWorldAABB(EntityUid uid, DMISpriteComponent comp, ref WorldAABBEvent e) {
        Box2? aabb = null;

        comp.Icon.GetWorldAABB(_transformSystem.GetWorldPosition(uid), ref aabb);
        if (aabb != null)
            e.AABB = aabb.Value;
    }

    public void ResetFilterUsageFlags() {
        _usedFilters.Clear();
    }

    public void CleanUpUnusedFilters() {
        foreach (DreamFilter key in _filterShaders.Keys) {
            if (!_usedFilters.Contains(key))
                _filterShaders.Remove(key);
        }

        foreach (DreamFilter key in _premultFilterShaders.Keys) {
            if (!_usedFilters.Contains(key))
                _premultFilterShaders.Remove(key);
        }
    }

    /// <summary>False while a resource the filter needs is still loading. Its result must be drawn again later.</summary>
    public bool IsFilterReady(DreamFilter filter) {
        return filter switch {
            DreamFilterAlpha { Icon: not 0, RenderSource: null or "" } alpha => _iconFrames.ContainsKey(alpha.Icon),
            DreamFilterLayer { Icon: not 0, RenderSource: null or "" } layer => _iconFrames.ContainsKey(layer.Icon),
            DreamFilterDisplace { Icon: not 0, RenderSource: null or "" } displace => _iconFrames.ContainsKey(displace.Icon),
            _ => true
        };
    }

    /// <summary>
    /// The first state's first frame of an icon, for a filter. False while the icon loads; it is ready on a later frame.
    /// </summary>
    private bool TryGetIconFrame(int icon, out (Texture Texture, Box2 Rect, Vector2 Size) iconFrame) {
        if (_iconFrames.TryGetValue(icon, out iconFrame))
            return true;

        _dreamResourceManager.LoadResourceAsync<DMIResource>(icon, rsc => {
            var stateName = System.Linq.Enumerable.FirstOrDefault(rsc.Description.States.Keys);
            var frames = rsc.GetState(stateName)?.GetFrames(AtomDirection.South);
            if (frames is not { Length: > 0 })
                return;

            // The frame in y-up UV, as AtlasTexture does it
            var frame = frames[0];
            var (width, height) = frame.SourceTexture.Size;
            var region = frame.SubRegion;
            var rect = new Box2(region.Left / width, (height - region.Bottom) / height,
                region.Right / width, (height - region.Top) / height);
            _iconFrames[rsc.Id] = (frame.SourceTexture, rect, frame.Size);
        });

        return false;
    }

    private static Vector4 AsVector(Color color) => new(color.R, color.G, color.B, color.A);

    /// <param name="premultiplied">The image is premultiplied (a plane master's render target). An alpha mask must
    /// then scale its colour too: TGMC's lighting plate, masked by emissives, brightened lit machines 1.5x.</param>
    public ShaderInstance GetFilterShader(DreamFilter filter, Dictionary<string, IRenderTexture> renderSourceLookup, bool premultiplied) {
        var shader = GetFilterShader(filter, renderSourceLookup);
        if (!premultiplied || filter is not (DreamFilterAlpha or DreamFilterBloom or DreamFilterColor or DreamFilterDropShadow or DreamFilterOutline or DreamFilterRays or DreamFilterRipple))
            return shader;

        // The copy is kept with its base: a new copy each draw was a quarter of a walking /tg/ client's garbage
        // (PERF-47). The base's values are set once, but its mask (an alpha mask) is set at each use: the copy takes
        // it again here, so it holds what a new copy would. Each filter pass is its own render target pass
        // (BlitInto), so a value set on the copy for one draw does not reach another's.
        if (KeepPremultCopies && _premultFilterShaders.TryGetValue(filter, out var kept) &&
            ReferenceEquals(kept.Base, shader)) {
            SetFrameValues(filter, kept.Copy, renderSourceLookup);
            PremultCopiesKept++;
            return kept.Copy;
        }

        var copy = shader.Duplicate();
        copy.SetParameter(filter is DreamFilterColor ? "isPlaneMaster" : "premultiplied", true);
        PremultCopiesMade++;
        if (KeepPremultCopies)
            _premultFilterShaders[filter] = (shader, copy);
        return copy;
    }

    /// <summary>Test probe "premultcopies on|off|get": premultiplied filter shader copies kept / made (PERF-47)</summary>
    public static bool KeepPremultCopies = true;
    public static long PremultCopiesKept, PremultCopiesMade;
    private readonly Dictionary<DreamFilter, (ShaderInstance Base, ShaderInstance Copy)> _premultFilterShaders = new();

    public ShaderInstance GetFilterShader(DreamFilter filter, Dictionary<string, IRenderTexture> renderSourceLookup) {
        if (!_filterShaders.TryGetValue(filter, out var instance)) {
            instance = _protoManager.Index<ShaderPrototype>(filter.FilterType).InstanceUnique();

            switch (filter) {
                case DreamFilterAlpha alpha:
                    instance.SetParameter("x",alpha.X);
                    instance.SetParameter("y",alpha.Y);
                    instance.SetParameter("flags",alpha.Flags);
                    break;
                case DreamFilterAngularBlur angularBlur:
                    instance.SetParameter("x", angularBlur.X);
                    instance.SetParameter("y", angularBlur.Y);
                    instance.SetParameter("size", angularBlur.Size);
                    instance.SetParameter("offset", angularBlur.Offset);
                    break;
                case DreamFilterBloom bloom:
                    instance.SetParameter("threshold", AsVector(bloom.Threshold));
                    instance.SetParameter("strength", Math.Clamp(bloom.Alpha / 255f, 0f, 1f));
                    break;
                case DreamFilterBlur blur:
                    instance.SetParameter("size", blur.Size);
                    break;
                case DreamFilterColor color: {
                    //Since SWSL doesn't support 4x5 matrices, we need to get a bit silly.
                    instance.SetParameter("colorMatrix", color.Color.GetMatrix4());
                    instance.SetParameter("offsetVector", color.Color.GetOffsetVector());
                    // Spaces BYOND does not know are RGB
                    instance.SetParameter("isPlaneMaster", false);
                    instance.SetParameter("colorSpace", color.Space is >= 0 and <= 3 ? (int)color.Space : 0);
                    break;
                }
                case DreamFilterDisplace displace:
                    instance.SetParameter("size", displace.Size);
                    instance.SetParameter("x", displace.X);
                    instance.SetParameter("y", displace.Y);
                    break;
                case DreamFilterDropShadow dropShadow:
                    instance.SetParameter("size", dropShadow.Size);
                    instance.SetParameter("x", dropShadow.X);
                    instance.SetParameter("y", dropShadow.Y);
                    // A Color parameter is made linear by the engine. Filter colours are sRGB, as BYOND uses them.
                    instance.SetParameter("shadow_color", AsVector(dropShadow.Color));
                    // TODO: offset
                    break;
                case DreamFilterLayer layer: {
                    instance.SetParameter("x", layer.X);
                    instance.SetParameter("y", layer.Y);
                    instance.SetParameter("flags", (int)layer.Flags);
                    instance.SetParameter("blend", (int)layer.BlendMode);
                    instance.SetParameter("layer_color", AsVector(layer.Color));

                    // The shader maps the image back into the layer, so it needs the inverse transform.
                    // Transform holds BYOND's matrix(a, b, c, d, e, f) as M11 = a, M12 = d, M21 = b, M22 = e, M31 = c, M32 = f.
                    var t = layer.Transform;
                    float det = t.M11 * t.M22 - t.M21 * t.M12;
                    if (MathF.Abs(det) < 0.0001f) {
                        instance.SetParameter("inverse_linear", new Vector4(0, 0, 0, 0));
                        instance.SetParameter("inverse_offset", new Vector2(float.MaxValue, float.MaxValue));
                    } else {
                        float ia = t.M22 / det, ib = -t.M21 / det, id = -t.M12 / det, ie = t.M11 / det;
                        instance.SetParameter("inverse_linear", new Vector4(ia, ib, id, ie));
                        instance.SetParameter("inverse_offset", new Vector2(-(ia * t.M31 + ib * t.M32), -(id * t.M31 + ie * t.M32)));
                    }

                    break;
                }
                case DreamFilterMotionBlur motionBlur:
                    instance.SetParameter("x", motionBlur.X);
                    instance.SetParameter("y", motionBlur.Y);
                    break;
                case DreamFilterOutline outline:
                    instance.SetParameter("size", outline.Size);
                    instance.SetParameter("color", AsVector(outline.Color));
                    instance.SetParameter("flags", outline.Flags);
                    instance.SetParameter("texelStep", 1f); // A plane image at screen resolution: DreamIcon sets more
                    break;
                case DreamFilterRadialBlur radialBlur:
                    instance.SetParameter("x", radialBlur.X);
                    instance.SetParameter("y", radialBlur.Y);
                    instance.SetParameter("size", radialBlur.Size);
                    instance.SetParameter("offset", radialBlur.Offset);
                    break;
                case DreamFilterRays rays:
                    instance.SetParameter("x", rays.X);
                    instance.SetParameter("y", rays.Y);
                    instance.SetParameter("size", rays.Size);
                    instance.SetParameter("color", AsVector(rays.Color));
                    instance.SetParameter("offset", rays.Offset);
                    instance.SetParameter("density", rays.Density);
                    instance.SetParameter("threshold", rays.Threshold);
                    instance.SetParameter("factor", rays.Factor);
                    instance.SetParameter("flags", (int)rays.Flags);
                    break;
                case DreamFilterRipple ripple:
                    instance.SetParameter("x", ripple.X);
                    instance.SetParameter("y", ripple.Y);
                    instance.SetParameter("size", ripple.Size);
                    instance.SetParameter("repeat", ripple.Repeat);
                    instance.SetParameter("radius", ripple.Radius);
                    instance.SetParameter("falloff", ripple.Falloff);
                    instance.SetParameter("flags", (int)ripple.Flags);
                    instance.SetParameter("pad", (Vector2)ripple.CalculateRequiredRenderSpace(Vector2i.Zero, _ => Vector2i.Zero) / 2);
                    break;
                case DreamFilterWave wave:
                    instance.SetParameter("x", wave.X);
                    instance.SetParameter("y", wave.Y);
                    instance.SetParameter("size", wave.Size);
                    instance.SetParameter("offset", wave.Offset);
                    instance.SetParameter("flags", (int)wave.Flags);
                    // The shader needs the room this filter adds each side, as BYOND measures the wave across it
                    instance.SetParameter("pad", (Vector2)wave.CalculateRequiredRenderSpace(Vector2i.Zero, _ => Vector2i.Zero) / 2);
                    break;
                case DreamFilterGreyscale greyscale:
                    break;
            }
        }

        SetFrameValues(filter, instance, renderSourceLookup);

        // Set even when false: a uniform not set keeps the last draw's value (a plane master's true)
        if (filter.FilterType is "alpha" or "bloom" or "drop_shadow" or "outline" or "rays" or "ripple")
            instance.SetParameter("premultiplied", false);

        _usedFilters.Add(filter);
        _filterShaders[filter] = instance;
        return instance;
    }

    /// <summary>The values a filter's shader takes again at each use: its mask, layer or map image</summary>
    private void SetFrameValues(DreamFilter filter, ShaderInstance instance, Dictionary<string, IRenderTexture> renderSourceLookup) {
        // Texture parameters need reset because different render targets can be used each frame
        switch (filter) {
            case DreamFilterAlpha alpha:
                // The mask is one frame: all of a render target, or the first state's first frame of an icon
                void SetMask(Texture texture, Box2 rect, Vector2 size) {
                    instance.SetParameter("mask_texture", texture);
                    instance.SetParameter("mask_rect", new Vector4(rect.Left, rect.Bottom, rect.Right, rect.Top));
                    instance.SetParameter("mask_size", size);
                    instance.SetParameter("mask_flip", 0f);
                }

                if (!string.IsNullOrEmpty(alpha.RenderSource) && renderSourceLookup.TryGetValue(alpha.RenderSource, out var renderSourceTexture)) {
                    SetMask(renderSourceTexture.Texture, new Box2(0, 0, 1, 1), renderSourceTexture.Size);
                } else if (alpha.Icon != 0 && TryGetIconFrame(alpha.Icon, out var mask)) {
                    SetMask(mask.Texture, mask.Rect, mask.Size);
                } else {
                    SetMask(Texture.Transparent, new Box2(0, 0, 1, 1), Vector2.One);
                }

                break;
            case DreamFilterLayer layer:
                void SetLayer(Texture texture, Box2 rect, Vector2 size) {
                    instance.SetParameter("layer_texture", texture);
                    instance.SetParameter("layer_rect", new Vector4(rect.Left, rect.Bottom, rect.Right, rect.Top));
                    instance.SetParameter("layer_size", size);
                }

                if (!string.IsNullOrEmpty(layer.RenderSource) && renderSourceLookup.TryGetValue(layer.RenderSource, out var layerSource)) {
                    SetLayer(layerSource.Texture, new Box2(0, 0, 1, 1), layerSource.Size);
                } else if (layer.Icon != 0 && TryGetIconFrame(layer.Icon, out var layerFrame)) {
                    SetLayer(layerFrame.Texture, layerFrame.Rect, layerFrame.Size);
                } else {
                    SetLayer(Texture.Transparent, new Box2(0, 0, 1, 1), Vector2.One);
                }

                break;
            case DreamFilterDisplace displace:
                // The map is one frame, as the alpha mask. The whole icon texture was read before: an atlas, so the
                // map was other icons' pixels (tg height filters twisted the mob, BUBBER-3).
                void SetMap(Texture texture, Box2 rect, Vector2 size, bool premultiplied) {
                    instance.SetParameter("displacement_map", texture);
                    instance.SetParameter("map_rect", new Vector4(rect.Left, rect.Bottom, rect.Right, rect.Top));
                    instance.SetParameter("map_size", size);
                    instance.SetParameter("map_premultiplied", premultiplied);
                }

                if (!string.IsNullOrEmpty(displace.RenderSource) && renderSourceLookup.TryGetValue(displace.RenderSource, out renderSourceTexture)) {
                    SetMap(renderSourceTexture.Texture, new Box2(0, 0, 1, 1), renderSourceTexture.Size, true);
                } else if (displace.Icon != 0 && TryGetIconFrame(displace.Icon, out var map)) {
                    SetMap(map.Texture, map.Rect, map.Size, false);
                } else {
                    SetMap(Texture.Transparent, new Box2(0, 0, 1, 1), Vector2.One, true);
                }

                break;
        }
    }

    public override ImmutableAppearance MustGetAppearanceById(uint appearanceId) {
        return _appearances[appearanceId];
    }

    public override void RemoveAppearance(ImmutableAppearance appearance) {
        throw new NotImplementedException();
    }

    public bool TryGetAppearance(ClientObjectReference reference, [NotNullWhen(true)] out ImmutableAppearance? appearance) {
        switch (reference.Type) {
            case ClientObjectReference.RefType.Entity:
                var entity = _entityManager.GetEntity(reference.Entity);
                if (!_entityManager.TryGetComponent(entity, out DMISpriteComponent? sprite)) {
                    appearance = null;
                    return false;
                }

                appearance = sprite.Icon.Appearance;
                return appearance != null;
            case ClientObjectReference.RefType.Turf:
                if (!_levelSystem.TryGetTurfGrid(reference.TurfX, reference.TurfY, reference.TurfZ, out _, out var grid))
                    break;
                if (!_mapSystem.TryGetTile(grid, new(reference.TurfX, reference.TurfY), out var tile))
                    break;

                var icon = GetTurfIcon((uint)tile.TypeId);
                appearance = icon.Appearance;
                return appearance != null;
        }

        appearance = null;
        return false;
    }

    public string GetNameUnformatted(ClientObjectReference reference) {
        switch (reference.Type) {
            case ClientObjectReference.RefType.Client:
                return _playerManager.LocalSession?.Name ?? "<unknown>";
            case ClientObjectReference.RefType.Entity:
            case ClientObjectReference.RefType.Turf:
                if (!TryGetAppearance(reference, out var appearance))
                    break;

                return StringFormatDecoder.RemoveFormatting(appearance.Name ?? string.Empty);
        }

        return "<unknown>";
    }

    public Flick? GetTurfFlick(int x, int y, int z) {
        return _turfFlicks.GetValueOrDefault((x, y, z));
    }

    public Flick? GetMovableFlick(EntityUid entity) {
        return _movableFlicks.GetValueOrDefault(entity);
    }
}
