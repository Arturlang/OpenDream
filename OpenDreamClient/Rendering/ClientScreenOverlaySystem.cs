using OpenDreamShared.Rendering;

namespace OpenDreamClient.Rendering;

internal sealed partial class ClientScreenOverlaySystem : SharedScreenOverlaySystem {
    /// <summary>
    /// client.screen, by net entity: an object can be in it before its entity comes, and its entity can leave PVS
    /// (and be deleted here) before its removal comes. Kept by EntityUid, those were lost or never removed.
    /// </summary>
    public readonly HashSet<NetEntity> ScreenObjects = new();

    public override void Initialize() {
        SubscribeNetworkEvent<ScreenObjectsChangedEvent>(OnScreenObjectsChanged);
    }

    public override void Shutdown() {
        ScreenObjects.Clear();
    }

    private void OnScreenObjectsChanged(ScreenObjectsChangedEvent e) {
        foreach (var removed in e.Removed)
            ScreenObjects.Remove(removed);
        foreach (var added in e.Added)
            ScreenObjects.Add(added);
    }
}
