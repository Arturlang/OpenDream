using Robust.Shared.GameObjects;
using Robust.Shared.Serialization;
using System;
using Robust.Shared.GameStates;
using OpenDreamShared.Dream;
using Robust.Shared.Maths;

namespace OpenDreamShared.Rendering;

[NetworkedComponent]
public abstract partial class SharedDMISpriteComponent : Component {
    [Serializable, NetSerializable]
    public sealed class DMISpriteComponentState(uint? appearanceId, ScreenLocation? screenLocation, Vector2i boundOffset, Vector2i boundSize) : ComponentState {
        public readonly uint? AppearanceId = appearanceId;
        public readonly ScreenLocation? ScreenLocation = screenLocation;
        public readonly Vector2i BoundOffset = boundOffset;
        /// <summary>bound_width and bound_height in pixels</summary>
        public readonly Vector2i BoundSize = boundSize;
        /// <summary>The atom's looping animate() steps, for a client that may not have them (it saw the atom later)</summary>
        public SharedAppearanceSystem.AnimationEvent[]? Loops;
    }
}
