using OpenDreamRuntime.Objects.Types;
using OpenDreamShared.Rendering;
using OpenDreamRuntime.Objects;
using Robust.Server.GameStates;
using Robust.Shared.Enums;
using Robust.Shared.Player;

namespace OpenDreamRuntime.Rendering;

public sealed partial class ServerClientImagesSystem : SharedClientImagesSystem {
    [Dependency] private PvsOverrideSystem _pvsOverrideSystem = default!;

    // Image changes go once each tick, in one message for each client. One reliable message for each change
    // stopped a client with a long round trip: TGMC's landing outline (28 images moved each tick) made 1100
    // messages a second, and only 64 can wait for their ack.
    private sealed class Pending {
        public bool HasRemove, HasAdd;
        public NetEntity RemoveEntity, AddEntity;
        public Vector3 RemoveTurf, AddTurf;
    }

    private readonly Dictionary<ICommonSession, Dictionary<NetEntity, Pending>> _pending = new();

    public void AddImageObject(DreamConnection connection, DreamObjectImage imageObject) {
        if (connection.Session == null || imageObject.GetAttachedLoc() is not { } loc)
            return;

        // Images only get an entity once a client actually needs to track them
        EntityUid imageObjectEntity = imageObject.GetOrCreateEntity();
        if (imageObjectEntity == EntityUid.Invalid)
            return;

        _pvsOverrideSystem.AddSessionOverride(imageObjectEntity, connection.Session);
        var pending = GetPending(connection.Session, GetNetEntity(imageObjectEntity));
        pending.HasAdd = true;
        (pending.AddEntity, pending.AddTurf) = GetHolder(loc);
    }

    public void RemoveImageObject(DreamConnection connection, DreamObjectImage imageObject) {
        if (connection.Session == null || imageObject.GetAttachedLoc() is not { } loc)
            return;

        EntityUid imageObjectEntity = imageObject.Entity;
        if (imageObjectEntity == EntityUid.Invalid)
            return;

        _pvsOverrideSystem.RemoveSessionOverride(imageObjectEntity, connection.Session);
        var pending = GetPending(connection.Session, GetNetEntity(imageObjectEntity));
        if (pending.HasAdd) { // The client did not get that add yet
            pending.HasAdd = false;
            return;
        }

        if (pending.HasRemove)
            return;

        (pending.RemoveEntity, pending.RemoveTurf) = GetHolder(loc);
        pending.HasRemove = true;
    }

    /// <summary>Send this tick's image changes, after the DM code of the tick ran</summary>
    public void Flush() {
        List<ICommonSession>? gone = null;
        foreach (var (session, images) in _pending) {
            if (session.Status == SessionStatus.Disconnected) {
                (gone ??= new()).Add(session);
                continue;
            }

            if (images.Count == 0)
                continue;

            var ops = new List<ClientImageOp>(images.Count * 2);
            foreach (var (image, p) in images) {
                // Moved away and back in one tick: no change
                if (p.HasRemove && p.HasAdd && p.RemoveEntity == p.AddEntity && p.RemoveTurf == p.AddTurf)
                    continue;
                if (p.HasRemove)
                    ops.Add(new ClientImageOp(false, p.RemoveEntity, p.RemoveTurf, image));
                if (p.HasAdd)
                    ops.Add(new ClientImageOp(true, p.AddEntity, p.AddTurf, image));
            }

            images.Clear();
            if (ops.Count > 0)
                RaiseNetworkEvent(new ClientImagesEvent(ops.ToArray()), session.Channel);
        }

        if (gone != null) {
            foreach (var session in gone)
                _pending.Remove(session);
        }
    }

    private Pending GetPending(ICommonSession session, NetEntity image) {
        if (!_pending.TryGetValue(session, out var images)) {
            images = new Dictionary<NetEntity, Pending>();
            _pending[session] = images;
        }

        if (!images.TryGetValue(image, out var pending)) {
            pending = new Pending();
            images[image] = pending;
        }

        return pending;
    }

    private (NetEntity, Vector3) GetHolder(DreamObject loc) {
        EntityUid locEntity = EntityUid.Invalid;
        Vector3 turfCoords = Vector3.Zero;

        if (loc is DreamObjectMovable movable)
            locEntity = movable.Entity;
        else if (loc is DreamObjectTurf turf)
            turfCoords = new Vector3(turf.X, turf.Y, turf.Z);

        return (GetNetEntity(locEntity), turfCoords);
    }
}
