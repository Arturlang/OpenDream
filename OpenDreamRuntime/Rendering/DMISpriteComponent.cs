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
}
