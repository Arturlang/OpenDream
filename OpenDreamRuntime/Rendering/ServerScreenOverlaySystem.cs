using OpenDreamRuntime.Objects.Types;
using OpenDreamShared.Rendering;
using Robust.Server.GameStates;
using Robust.Shared.Enums;
using Robust.Shared.Player;

namespace OpenDreamRuntime.Rendering;

public sealed partial class ServerScreenOverlaySystem : SharedScreenOverlaySystem {
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private PvsOverrideSystem _pvsOverride = default!;

    // client.screen changes not sent yet, per session. A removal and an add of the same object in one tick
    // (TGMC's "client.screen = list()" and refill) cancel out.
    private readonly Dictionary<ICommonSession, (List<NetEntity> Removed, List<NetEntity> Added)> _pending = new();

    public override void Update(float frameTime) {
        SendPending();
    }

    public void AddScreenObject(DreamConnection connection, DreamObjectMovable screenObject) {
        if (connection.Session is null)
            return;

        _pvsOverride.AddForceSend(screenObject.Entity, connection.Session);

        var ent = _entityManager.GetNetEntity(screenObject.Entity);
        var pending = Pending(connection.Session);
        if (!pending.Removed.Remove(ent))
            pending.Added.Add(ent);
    }

    public void RemoveScreenObject(DreamConnection connection, DreamObjectMovable screenObject) {
        if (connection.Session is null)
            return;

        _pvsOverride.RemoveForceSend(screenObject.Entity, connection.Session);

        var ent = _entityManager.GetNetEntity(screenObject.Entity);
        var pending = Pending(connection.Session);
        if (!pending.Added.Remove(ent))
            pending.Removed.Add(ent);
    }

    /// <summary>Sends this tick's changes: after the appearances they use, before PVS sends the states</summary>
    public void SendPending() {
        List<ICommonSession>? gone = null;
        foreach (var (session, (removed, added)) in _pending) {
            if (session.Status == SessionStatus.Disconnected) {
                (gone ??= new()).Add(session);
                continue;
            }

            if (removed.Count == 0 && added.Count == 0)
                continue;

            RaiseNetworkEvent(new ScreenObjectsChangedEvent(removed.ToArray(), added.ToArray()), session.Channel);
            removed.Clear();
            added.Clear();
        }

        if (gone != null) {
            foreach (var session in gone)
                _pending.Remove(session);
        }
    }

    private (List<NetEntity> Removed, List<NetEntity> Added) Pending(ICommonSession session) {
        if (!_pending.TryGetValue(session, out var pending))
            _pending[session] = pending = (new(), new());
        return pending;
    }
}
