using OpenDreamShared;
using OpenDreamShared.Rendering;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;

namespace OpenDreamClient.Rendering;

internal sealed partial class ClientScreenOverlaySystem : SharedScreenOverlaySystem {
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IConfigurationManager _cfg = default!;

    /// <summary>
    /// client.screen as drawn, by net entity: an object can be in it before its entity comes, and its entity can leave
    /// PVS (and be deleted here) before its removal comes. Kept by EntityUid, those were lost or never removed.
    /// </summary>
    public readonly HashSet<NetEntity> ScreenObjects = new();

    /// <summary>client.screen as the server last sent it</summary>
    private readonly HashSet<NetEntity> _latest = new();

    /// <summary>When the latest screen began to wait for its new objects; null when it is drawn</summary>
    private TimeSpan? _waitSince;

    public override void Initialize() {
        SubscribeNetworkEvent<ScreenObjectsChangedEvent>(OnScreenObjectsChanged);
    }

    public override void Shutdown() {
        ScreenObjects.Clear();
        _latest.Clear();
        _waitSince = null;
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

        ScreenObjects.Clear();
        ScreenObjects.UnionWith(_latest);
        _waitSince = null;
    }
}
