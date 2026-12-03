using Robust.Shared.Analyzers;
using Robust.Shared.GameObjects;
using Robust.Shared.Serialization;
using System;

namespace OpenDreamShared.Rendering {
    [Virtual]
    public class SharedScreenOverlaySystem : EntitySystem {
        /// <summary>
        /// The changes to client.screen in one tick, in one message. One message per object filled the reliable
        /// channel when a new body swapped its HUD (hundreds a tick): the HUD and the appearances sent after it came
        /// over several frames.
        /// </summary>
        [Serializable, NetSerializable]
        public sealed class ScreenObjectsChangedEvent : EntityEventArgs {
            public NetEntity[] Removed;
            public NetEntity[] Added;

            public ScreenObjectsChangedEvent(NetEntity[] removed, NetEntity[] added) {
                Removed = removed;
                Added = added;
            }
        }
    }
}
