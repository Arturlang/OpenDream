using OpenDreamShared.Dream;
using Robust.Server.Player;
using Robust.Shared.Enums;
using System.Diagnostics.CodeAnalysis;
using OpenDreamShared.Network.Messages;
using Robust.Shared.Player;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using OpenDreamRuntime.Objects.Types;
using Robust.Shared.Map;
using Robust.Shared.Serialization;
using SharedAppearanceSystem = OpenDreamShared.Rendering.SharedAppearanceSystem;

namespace OpenDreamRuntime.Rendering;

public sealed partial class ServerAppearanceSystem : SharedAppearanceSystem {
    [Dependency] private Robust.Shared.Timing.IGameTiming _gameTiming = default!;

    public ImmutableAppearance DefaultAppearance = default!;

    /// <summary>
    /// Each appearance gets a unique ID when marked as registered. Here we store these as a key -> weakref in a weaktable, which does not count
    /// as a hard ref but allows quick lookup. Each object which holds an appearance MUST hold that ImmutableAppearance until it is no longer
    /// needed or it will be GC'd. Overlays & underlays are stored as hard refs on the ImmutableAppearance so you only need to hold the main appearance.
    /// </summary>
    private readonly HashSet<ProxyWeakRef> _appearanceLookup = new();

    /// <summary>The key for lookups in <see cref="_appearanceLookup"/>; used under <see cref="_lock"/></summary>
    private readonly ProxyWeakRef _lookupProbe = new();

    /// <summary>
    /// This system is used by the PVS thread, we need to be thread-safe
    /// </summary>
    private readonly Lock _lock = new();

    private readonly Queue<uint> _appearanceRemovalQueue = new();
    private readonly List<ImmutableAppearance> _appearanceSendQueue = new();
    private readonly Dictionary<uint, ProxyWeakRef> _idToAppearance = new();
    private uint _counter;

    /// <summary>Registered appearances now (health line). Racy read: a count for logs only.</summary>
    public int RegisteredCount => _idToAppearance.Count;

    [Dependency] private DreamManager _dreamManager = default!;
    [Dependency] private AtomManager _atomManager = default!;
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private IRobustSerializer _serializer = default!;
    [Dependency] private Resources.DreamResourceManager _resourceManager = default!;
    [Dependency] private Map.IDreamMapManager _dreamMapManager = default!;
    private readonly HashSet<int> _icons = new();

    public override void Initialize() {
        UpdatesOutsidePrediction = true;

        DefaultAppearance = new ImmutableAppearance(MutableAppearance.Default, this);
        DefaultAppearance.MarkRegistered(_counter++); //first appearance registered gets id 0, this is the blank default appearance
        ProxyWeakRef proxyWeakRef = new(DefaultAppearance);
        _appearanceLookup.Add(proxyWeakRef);
        _idToAppearance.Add(DefaultAppearance.MustGetId(), proxyWeakRef);
        //leaving this in as a sanity check for mutable and immutable appearance hashcodes covering all the same vars
        //if this debug assert fails, you've probably changed appearance var and not updated its counterpart
        Debug.Assert(DefaultAppearance.GetHashCode() == MutableAppearance.Default.GetHashCode());

        _playerManager.PlayerStatusChanged += OnPlayerStatusChanged;
    }

    public override void Shutdown() {
        lock (_lock) {
            _appearanceLookup.Clear();
            _idToAppearance.Clear();
        }
    }

    public override void Update(float frameTime) {
        SendQueued();
        base.Update(frameTime);
    }

    /// <summary>Sends the new and removed appearances. DreamManager calls it after the DM tick too, so they go out in
    /// the tick of the states that use them, not one tick later (TGMC swaps plane masters and relays in one tick).</summary>
    public void SendQueued() {
        lock (_lock) {
            if (_appearanceSendQueue.Count > 0) {
                SendIcons(_appearanceSendQueue);
                using var compressed = MsgAllAppearances.CompressAppearances(_appearanceSendQueue, _appearanceSendQueue.Count, _serializer);

                RaiseNetworkEvent(new NewAppearancesEvent(compressed.ToArray()));
                _appearanceSendQueue.Clear();
            }

            // After the looks they use, before the removal of looks
            SendAnimations();

            if (_appearanceRemovalQueue.Count > 0) {
                var removalEvent = new RemoveAppearancesEvent(_appearanceRemovalQueue.ToArray());
                RaiseNetworkEvent(removalEvent);
                foreach (var table in _pendingTables)
                    table.Removed.AddRange(removalEvent.Appearances);

                while (_appearanceRemovalQueue.TryDequeue(out var appearanceId)) {
                    var proxyWeakRef = _idToAppearance[appearanceId];

                    proxyWeakRef.TryGetTarget(out var appearance);
                    if (_appearanceLookup.TryGetValue(proxyWeakRef, out var weakRef)) {
                        //it is possible that a new appearance was created with the same hash before the GC got around to cleaning up the old one
                        if (weakRef.TryGetTarget(out var target) && !ReferenceEquals(target, appearance))
                            continue;

                        _appearanceLookup.Remove(proxyWeakRef);
                        _idToAppearance.Remove(appearanceId);
                    }
                }
            }

            if (_pendingTables.Count > 0)
                SendPendingTables();
        }
    }

    /// <summary>The icon files of these appearances go to the clients first (see DreamResourceManager.SendIcons)</summary>
    private void SendIcons(IEnumerable<ImmutableAppearance> appearances, ICommonSession? only = null, List<Resources.DreamResource>? later = null) {
        _icons.Clear();
        foreach (var appearance in appearances) {
            if (appearance.Icon is { } icon)
                _icons.Add(icon);
        }

        if (_icons.Count == 0)
            return;

        var channels = new List<Robust.Shared.Network.INetChannel>();
        if (only != null) {
            channels.Add(only.Channel);
        } else {
            foreach (var session in _playerManager.Sessions) {
                if (session.Status == SessionStatus.InGame)
                    channels.Add(session.Channel);
            }
        }

        _resourceManager.SendIcons(channels, _icons, later);
    }

    private sealed record TableData(List<(Resources.DreamResource, byte[], byte[]?)> Icons, byte[] Table);

    /// <summary>A new player's table of all appearances and the icons not ready for it, made on another thread;
    /// sent by <see cref="SendQueued"/></summary>
    private sealed class PendingTable(ICommonSession session, int count, Task<TableData> data, long started) {
        public readonly ICommonSession Session = session;
        public readonly int Count = count;
        public readonly Task<TableData> Data = data;
        public readonly long Started = started;

        /// <summary>Removed while the table was made: the client gets them again after it</summary>
        public readonly List<uint> Removed = new();
    }

    private readonly List<PendingTable> _pendingTables = new();

    private void OnPlayerStatusChanged(object? sender, SessionStatusEventArgs e) {
        if (e.NewStatus != SessionStatus.InGame)
            return;

        lock (_lock) {
            var t0 = Stopwatch.GetTimestamp();
            var appearances = new List<ImmutableAppearance>(_appearanceLookup.Count);
            foreach (var proxyWeakRef in _appearanceLookup) {
                if (proxyWeakRef.TryGetTarget(out var immutable))
                    appearances.Add(immutable);
            }

            var tList = Stopwatch.GetTimestamp();
            _resourceManager.SendIconsStats = default;
            var later = new List<Resources.DreamResource>();
            SendIcons(appearances, e.Session, later);
            var t1 = Stopwatch.GetTimestamp();
            var icons = _resourceManager.SendIconsStats;

            // On another thread: the icon files to read, make or hash (the first join of a /tg/ round: 90-2,000 ms),
            // and the table, serialized and compressed (75k appearances: 130-550 ms and ~50 MB; PERF-12).
            // Registered appearances do not change.
            var serializer = _serializer;
            var data = Task.Run(() => new TableData(Resources.DreamResourceManager.PrepareIcons(later),
                MsgAllAppearances.CompressToArray(appearances, serializer)));
            _pendingTables.Add(new PendingTable(e.Session, appearances.Count, data, t1));
            Logger.GetSawmill("appearance").Info($"Table of {appearances.Count} appearances for new player {e.Session.Name}: list {Stopwatch.GetElapsedTime(t0, tList).TotalMilliseconds:0} ms, icons {Stopwatch.GetElapsedTime(tList, t1).TotalMilliseconds:0} ms on the game thread " +
                                                 $"(hashes from the start {icons.LiveHashes}, hashed {icons.Hashed}, small {icons.Small}, to read or make {later.Count})");
        }
    }

    /// <summary>Sends the tables that are made. Under <see cref="_lock"/>, after the new appearances of the tick.</summary>
    private void SendPendingTables() {
        for (var i = _pendingTables.Count - 1; i >= 0; i--) {
            var table = _pendingTables[i];
            if (table.Session.Status == SessionStatus.Disconnected) {
                _pendingTables.RemoveAt(i);
                continue;
            }

            if (!table.Data.IsCompleted)
                continue;

            _pendingTables.RemoveAt(i);
            var t0 = Stopwatch.GetTimestamp();
            var msg = new MsgAllAppearances();
            if (table.Data.IsCompletedSuccessfully) {
                // Done (checked above): this does not wait
                var tableData = table.Data.GetAwaiter().GetResult();
                _resourceManager.SendPreparedIcons(table.Session.Channel, tableData.Icons);
                msg.Compressed = tableData.Table;
            } else {
                Logger.GetSawmill("appearance").Error($"Table of appearances for {table.Session.Name} failed: {table.Data.Exception}");
                foreach (var proxyWeakRef in _appearanceLookup) {
                    if (proxyWeakRef.TryGetTarget(out var immutable))
                        msg.AllAppearances[immutable.MustGetId()] = immutable;
                }
                SendIcons(msg.AllAppearances.Values, table.Session);
            }

            table.Session.Channel.SendMessage(msg);
            if (table.Removed.Count > 0)
                RaiseNetworkEvent(new RemoveAppearancesEvent(table.Removed.ToArray()), table.Session.Channel);

            Logger.GetSawmill("appearance").Info($"Sent {table.Count} appearances to new player {table.Session.Name}: {msg.Compressed?.Length / 1024 ?? -1} KB, " +
                                                 $"{Stopwatch.GetElapsedTime(table.Started).TotalMilliseconds:0} ms after the join, send {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0.0} ms; {table.Removed.Count} removed since");
            if (MsgAllAppearances.TableStats)
                Logger.GetSawmill("appearance").Info($"Table compression: {MsgAllAppearances.LastTableStats}");
        }
    }

    private void RegisterAppearance(ImmutableAppearance immutableAppearance) {
        var id = _counter++;
        immutableAppearance.MarkRegistered(id, new AppearanceLifetime(this, id));

        ProxyWeakRef proxyWeakRef = new(immutableAppearance);
        _appearanceLookup.Add(proxyWeakRef);
        _idToAppearance.Add(immutableAppearance.MustGetId(), proxyWeakRef);
        _appearanceSendQueue.Add(immutableAppearance);
    }

    /// <summary>Counts for __od_gc_stats(): mutable appearances found as known, and ones made into a new object</summary>
    public static long KnownAppearanceHits, NewAppearanceObjects;

    public ImmutableAppearance AddAppearance(MutableAppearance appearance, bool registerAppearance = true) {
        // Most changes give an appearance that is known: find it first, and make no new one
        if (TryGetKnownAppearance(appearance, out var known))
            return known;

        ImmutableAppearance immutableAppearance = new(appearance, this);

        return AddAppearance(immutableAppearance, registerAppearance);
    }

    /// <summary>The registered appearance equal to this one, if there is one. Counts a miss as a new object.</summary>
    public bool TryGetKnownAppearance(MutableAppearance appearance, [NotNullWhen(true)] out ImmutableAppearance? known) {
        lock (_lock) {
            _lookupProbe.SetProbe(appearance);
            var found = _appearanceLookup.TryGetValue(_lookupProbe, out var weakReference);
            _lookupProbe.ClearProbe();
            if (found && weakReference!.TryGetTarget(out known)) {
                KnownAppearanceHits++;
                return true;
            }
        }

        NewAppearanceObjects++;
        known = null;
        return false;
    }

    public ImmutableAppearance AddAppearance(ImmutableAppearance appearance, bool registerAppearance = true) {
        lock (_lock) {
            return AddAppearanceLocked(appearance, registerAppearance);
        }
    }

    private ImmutableAppearance AddAppearanceLocked(ImmutableAppearance appearance, bool registerAppearance) {
        for (var i = 0; i < appearance.Overlays.Length; i++) {
            appearance.Overlays[i] = AddAppearanceLocked(appearance.Overlays[i], registerAppearance);
        }

        for (var i = 0; i < appearance.Underlays.Length; i++) {
            appearance.Underlays[i] = AddAppearanceLocked(appearance.Underlays[i], registerAppearance);
        }

        _lookupProbe.SetProbe(appearance);
        var found = _appearanceLookup.TryGetValue(_lookupProbe, out var weakReference);
        _lookupProbe.ClearProbe();
        if(found && weakReference!.TryGetTarget(out var originalImmutable)) {
            return originalImmutable;
        } else if (registerAppearance) {
            RegisterAppearance(appearance);
            return appearance;
        } else {
            return appearance;
        }
    }

    //this should only be called by the ImmutableAppearance's finalizer
    [Access(typeof(ImmutableAppearance))]
    /// <summary>Held only by its registered appearance: collected with it, and then the id is queued for removal</summary>
    private sealed class AppearanceLifetime(ServerAppearanceSystem system, uint id) {
        ~AppearanceLifetime() {
            lock (system._lock) {
                system._appearanceRemovalQueue.Enqueue(id);
            }
        }
    }

    public override void RemoveAppearance(ImmutableAppearance appearance) {
        lock (_lock) {
            _appearanceRemovalQueue.Enqueue(appearance.MustGetId());
        }
    }

    public override ImmutableAppearance MustGetAppearanceById(uint appearanceId) {
        lock (_lock) {
            if(!_idToAppearance[appearanceId].TryGetTarget(out var result))
                throw new Exception($"Attempted to access deleted appearance ID ${appearanceId} in MustGetAppearanceByID()");
            return result;
        }
    }

    public bool TryGetAppearanceById(uint appearanceId, [NotNullWhen(true)] out ImmutableAppearance? appearance) {
        lock (_lock) {
            appearance = null;
            return _idToAppearance.TryGetValue(appearanceId, out var appearanceRef) && appearanceRef.TryGetTarget(out appearance);
        }
    }

    public void Animate(EntityUid entity, MutableAppearance targetAppearance, TimeSpan duration, AnimationEasing easing, int loop, AnimationFlags flags, int delay, bool chainAnim, uint? turfId, string? tag, string? command, string? atomRef, uint? startAppearanceId = null, (int X, int Y, int Z)? turfPos = null) {
        var target = AddAppearance(targetAppearance);
        var appearanceId = target.MustGetId();
        var netEntity = GetNetEntity(entity);
        var animateEvent = new AnimationEvent(netEntity, appearanceId, duration, easing, loop, flags, delay, chainAnim, turfId, tag, command, atomRef, stop: false, startAppearanceId);
        if (turfPos is { } pos)
            (animateEvent.TurfX, animateEvent.TurfY, animateEvent.TurfZ) = pos;

        KeepStep(entity, animateEvent, target);
        RaiseAnimationEvent(entity, animateEvent);
    }

    public void StopAnimation(EntityUid entity, uint? turfId, string? tag, (int X, int Y, int Z)? turfPos = null) {
        var netEntity = GetNetEntity(entity);
        var stopEvent = new AnimationEvent(netEntity, 0, TimeSpan.Zero, default, 0, default, 0, false, turfId, tag, null, null, stop: true);
        if (turfPos is { } pos)
            (stopEvent.TurfX, stopEvent.TurfY, stopEvent.TurfZ) = pos;

        // A serial of its own: a client that ran a later sequence from the sprite's state first skips this stop
        DMISpriteComponent? sprite = null;
        if (entity.IsValid() && turfPos == null && TryComp(entity, out sprite))
            stopEvent.Serial = ++_animSerial;
        if (sprite?.AnimSteps != null) {
            sprite.AnimSteps = null;
            sprite.AnimLooks = null;
            sprite.AnimTick = _gameTiming.CurTick;
            Dirty(entity, sprite);
        }

        RaiseAnimationEvent(entity, stopEvent);
    }

    private int _animSerial;
    private const int MaxKeptSteps = 128;

    /// <summary>
    /// Keeps the steps of a movable's animate() sequence since the last animate() that ends the running ones. A client
    /// gets them with the sprite's state when it may not have had the events (the atom came into its sight, or it
    /// joined, after the animate()): /tg/ eyelids of humans made elsewhere never blinked, status display text
    /// made before the player joined never scrolled.
    /// </summary>
    private void KeepStep(EntityUid entity, AnimationEvent e, ImmutableAppearance target) {
        if (!entity.IsValid() || e.TurfZ != 0 || !TryComp<DMISpriteComponent>(entity, out var sprite))
            return;

        var startsSequence = !e.ChainAnim && e.Tag == null && (e.Flags & AnimationFlags.AnimationParallel) == 0;
        var steps = startsSequence ? null : sprite.AnimSteps;
        var looks = startsSequence ? null : sprite.AnimLooks;
        var count = steps?.Length ?? 0;
        if (count >= MaxKeptSteps) {
            sprite.AnimSteps = null;
            sprite.AnimLooks = null;
            return;
        }

        e.Serial = steps != null ? steps[0].Serial : ++_animSerial;
        e.Index = count;
        var newSteps = new AnimationEvent[count + 1];
        steps?.CopyTo(newSteps, 0);
        newSteps[count] = e;

        ImmutableAppearance? start = null;
        if (e.StartAppearanceId is { } startId)
            TryGetAppearanceById(startId, out start);
        var lookCount = looks?.Length ?? 0;
        var newLooks = new ImmutableAppearance[lookCount + (start != null ? 2 : 1)];
        looks?.CopyTo(newLooks, 0);
        newLooks[lookCount] = target;
        if (start != null)
            newLooks[lookCount + 1] = start;

        sprite.AnimSteps = newSteps;
        sprite.AnimLooks = newLooks;
        sprite.AnimTick = _gameTiming.CurTick;
        Dirty(entity, sprite);
    }

    /// <summary>
    /// Only send animation events to clients that can actually see the entity.
    /// Entity-less animations (turfs, images) still have to go to everyone.
    /// </summary>
    private void RaiseAnimationEvent(EntityUid entity, AnimationEvent animationEvent) {
        // An entity in nullspace (screen object, image, vis_contents member: TGMC's parallax layers) is in no PVS
        // range, and Filter.Pvs sent its animations to no one
        var filter = entity.IsValid() && Transform(entity).MapID != MapId.Nullspace
            ? Filter.Pvs(entity)
            : Filter.Broadcast(); // TODO: Filter for non-entities
        foreach (var session in filter.Recipients) {
            if (!_pendingAnimations.TryGetValue(session, out var list))
                _pendingAnimations[session] = list = new();
            list.Add(animationEvent);
        }
    }

    /// <summary>
    /// The animate() calls of this tick for each client, in one message, after the looks they use. One message for
    /// each call: Lidgren lets 64 reliable messages wait for their ack, so the rest waited a round trip, and the
    /// looks and screen changes after them too (TGMC's new body: 95 in its tick; T30, MISC-14).
    /// </summary>
    public void SendAnimations() {
        SendPending(_pendingAnimations, events => new AnimationEventsBatch(events.ToArray()));
        // Also one message for each client: an explosion storm made one flick() for each explosion (MISC-21)
        SendPending(_pendingFlicks, events => new FlickEventsBatch(events.ToArray()));
    }

    private void SendPending<T>(Dictionary<ICommonSession, List<T>> pending, Func<List<T>, EntityEventArgs> batch) {
        List<ICommonSession>? gone = null;
        foreach (var (session, events) in pending) {
            if (session.Status == SessionStatus.Disconnected) {
                (gone ??= new()).Add(session);
                continue;
            }

            if (events.Count == 0)
                continue;

            RaiseNetworkEvent(batch(events), session.Channel);
            events.Clear();
        }

        if (gone != null) {
            foreach (var session in gone)
                pending.Remove(session);
        }
    }

    private readonly Dictionary<ICommonSession, List<AnimationEvent>> _pendingAnimations = new();
    private readonly Dictionary<ICommonSession, List<FlickEvent>> _pendingFlicks = new();

    public void Flick(DreamObjectAtom atom, int iconId, string? iconState) {
        var position = _atomManager.GetAtomPosition(atom);
        var mapCoords = _dreamMapManager.LevelToMap(position.Z, new Vector2(position.X, position.Y));
        var clientRef = _dreamManager.GetClientReference(atom);
        var flickEvent = new FlickEvent(clientRef, iconId, iconState);

        foreach (var session in Filter.Pvs(mapCoords).Recipients) {
            if (!_pendingFlicks.TryGetValue(session, out var list))
                _pendingFlicks[session] = list = new();
            list.Add(flickEvent);
        }
    }
}

//this class lets us hold a weakref and also do quick lookups in hash tables
internal sealed class ProxyWeakRef: IEquatable<ProxyWeakRef> {
    private uint? _registeredId;
    private int _hashCode;

    public bool TryGetTarget([NotNullWhen(true)] out ImmutableAppearance? target) {
        if (_weakRef != null)
            return _weakRef.TryGetTarget(out target);

        target = _probe;
        return target != null;
    }

    private readonly WeakReference<ImmutableAppearance>? _weakRef;

    /// <summary>Lookup key only (no weak reference): holds the appearance strongly between SetProbe and ClearProbe</summary>
    private ImmutableAppearance? _probe;

    public ProxyWeakRef(ImmutableAppearance appearance) {
        appearance.TryGetId(out _registeredId);
        _weakRef = new(appearance);
        _hashCode = appearance.GetHashCode();
    }

    /// <summary>A reusable lookup key. A new key for each lookup made a WeakReference (a GC handle) each time.</summary>
    public ProxyWeakRef() { }

    public void SetProbe(ImmutableAppearance appearance) {
        appearance.TryGetId(out _registeredId);
        _probe = appearance;
        _hashCode = appearance.GetHashCode();
    }

    /// <summary>A lookup key of a mutable appearance: its hash is the same as that of the equal immutable one</summary>
    public void SetProbe(MutableAppearance appearance) {
        _registeredId = null;
        _mutableProbe = appearance;
        _hashCode = appearance.GetHashCode();
    }

    private MutableAppearance? _mutableProbe;

    public void ClearProbe() {
        _probe = null;
        _mutableProbe = null;
        _registeredId = null;
    }

    public override int GetHashCode() {
        return _hashCode;
    }

    public override bool Equals(object? obj) => obj is ProxyWeakRef proxy && Equals(proxy);

    public bool Equals(ProxyWeakRef? proxy) {
        if(proxy is null)
            return false;
        if(_registeredId is not null && _registeredId == proxy._registeredId)
            return true;
        if (_mutableProbe != null)
            return proxy.TryGetTarget(out var target) && target.EqualsMutable(_mutableProbe);
        if (proxy._mutableProbe != null)
            return TryGetTarget(out var target) && target.EqualsMutable(proxy._mutableProbe);
        if(TryGetTarget(out ImmutableAppearance? thisRef) && proxy.TryGetTarget(out ImmutableAppearance? thatRef))
            return thisRef.Equals(thatRef);
        return false;
    }
}
