using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
namespace OpenDreamRuntime.Rendering;

[RegisterComponent]
public sealed partial class DMISpriteComponent : SharedDMISpriteComponent {
    [ViewVariables]
    [Access(typeof(DMISpriteSystem))]
    public ScreenLocation? ScreenLocation;

    [Access(typeof(DMISpriteSystem))]
    [ViewVariables] public ImmutableAppearance? Appearance;

    [Access(typeof(DMISpriteSystem))]
    [ViewVariables] public Vector2i BoundOffset;

    /// <summary>bound_width and bound_height in pixels</summary>
    [Access(typeof(DMISpriteSystem))]
    [ViewVariables] public Vector2i BoundSize;

    /// <summary>The steps of the last animate() sequence (a new array at each change: PVS threads read it)</summary>
    public OpenDreamShared.Rendering.SharedAppearanceSystem.AnimationEvent[]? AnimSteps;
    /// <summary>The looks the steps use, held so they stay registered</summary>
    public ImmutableAppearance[]? AnimLooks;
    /// <summary>The tick of the last change of the steps</summary>
    public Robust.Shared.Timing.GameTick AnimTick;
}
