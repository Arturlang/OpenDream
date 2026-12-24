using OpenDreamShared;
using OpenDreamShared.Rendering;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;

namespace OpenDreamClient.Rendering;

internal sealed partial class ClientScreenOverlaySystem : SharedScreenOverlaySystem {
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    /// <summary>
    /// A deleted screen object stays drawn at most this long for the screen change that removes it. The server sends
    /// that change in the tick of the deletion, but the client applies a tick's state (the deletion) before the
    /// tick's events, and a lost packet makes the event later.
    /// </summary>
    private static readonly TimeSpan KeepForRemoval = TimeSpan.FromSeconds(0.1);

    /// <summary>
    /// client.screen as drawn, by net entity: an object can be in it before its entity comes, and its entity can leave
    /// PVS (and be deleted here) before its removal comes. Kept by EntityUid, those were lost or never removed.
    /// </summary>
    public readonly HashSet<NetEntity> ScreenObjects = new();

    /// <summary>Incremented when ScreenObjects or Kept change</summary>
    public int Version { get; private set; }

    /// <summary>client.screen as the server last sent it</summary>
    private readonly HashSet<NetEntity> _latest = new();

    /// <summary>When the latest screen began to wait for its new objects; null when it is drawn</summary>
    private TimeSpan? _waitSince;

    /// <summary>
    /// Sprites of drawn screen objects whose entity was deleted (the old HUD of a deleted mob, TGMC's spatial agent).
    /// They stay drawn while the new screen waits, then their icons are disposed.
    /// </summary>
    public readonly Dictionary<NetEntity, DMISpriteComponent> Kept = new();

    /// <summary>When the first of <see cref="Kept"/> was deleted</summary>
    private TimeSpan? _keptSince;

    /// <summary>
    /// Keeps the sprite of a deleted entity that is in the drawn screen: the screen change that removes it can come
    /// some ticks after it. False: the caller disposes it.
    /// </summary>
    public bool KeepRemoved(EntityUid uid, DMISpriteComponent sprite) {
        if (sprite.ScreenLocation == null || !TryGetNetEntity(uid, out var net) || !ScreenObjects.Contains(net.Value))
            return false;

        Version++;
        Kept[net.Value] = sprite;
        _keptSince ??= _timing.RealTime;
        return true;
    }

    public override void Initialize() {
        SubscribeNetworkEvent<ScreenObjectsChangedEvent>(OnScreenObjectsChanged);
    }

    public override void Shutdown() {
        ScreenObjects.Clear();
        _latest.Clear();
        _waitSince = null;
        DisposeKept();
    }

    private void OnScreenObjectsChanged(ScreenObjectsChangedEvent e) {
        foreach (var removed in e.Removed)
            _latest.Remove(removed);
        foreach (var added in e.Added)
            _latest.Add(added);
        _waitSince ??= _timing.RealTime;
        SwitchWhenReady();
    }

    public override void FrameUpdate(float frameTime) {
        if (_waitSince != null)
            SwitchWhenReady();
        else if (_keptSince != null && _timing.RealTime - _keptSince > KeepForRemoval)
            DisposeKept(); // Deleted, and no screen change came
    }

    /// <summary>
    /// The old screen stays drawn until each new object has its entity and a look (a new look waits for its icon
    /// files), then the new screen goes on in one frame. Else a body swap with icon files on the way showed no HUD
    /// for some frames. After opendream.icon_wait seconds the new screen goes on as it is.
    /// </summary>
    private void SwitchWhenReady() {
        var ready = true;
        foreach (var net in _latest) {
            if (ScreenObjects.Contains(net))
                continue;
            if (!TryGetEntity(net, out var uid) || !TryComp(uid, out DMISpriteComponent? sprite) ||
                sprite.Icon.Appearance == null) {
                ready = false;
                break;
            }
        }

        if (!ready && _timing.RealTime - _waitSince < TimeSpan.FromSeconds(_cfg.GetCVar(OpenDreamCVars.IconWait)))
            return;

        Version++;
        ScreenObjects.Clear();
        ScreenObjects.UnionWith(_latest);
        _waitSince = null;
        DisposeKept();
    }

    private void DisposeKept() {
        Version++;
        foreach (var sprite in Kept.Values)
            sprite.Icon.Dispose();
        Kept.Clear();
        _keptSince = null;
    }
}
