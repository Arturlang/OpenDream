using Robust.Shared.Analyzers;
using Robust.Shared.GameObjects;
using Robust.Shared.Serialization;
using System;
using System.Numerics;

namespace OpenDreamShared.Rendering;

[Virtual]
public class SharedClientImagesSystem : EntitySystem {
    /// <summary>One image put on (Add) or taken off a holder</summary>
    [Serializable, NetSerializable]
    public struct ClientImageOp(bool add, NetEntity attachedEntity, Vector3 turfCoords, NetEntity imageEntity) {
        public bool Add = add;
        public Vector3 TurfCoords = turfCoords;
        public NetEntity AttachedEntity = attachedEntity; //if this is NetEntity.Invalid (ie, a turf) use the TurfCoords instead
        public NetEntity ImageEntity = imageEntity;
    }

    /// <summary>A tick's client.images changes for one client, in order</summary>
    [Serializable, NetSerializable]
    public sealed class ClientImagesEvent(ClientImageOp[] ops) : EntityEventArgs {
        public ClientImageOp[] Ops = ops;
    }
}
