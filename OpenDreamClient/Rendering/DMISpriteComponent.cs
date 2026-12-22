using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
namespace OpenDreamClient.Rendering;

[RegisterComponent]
internal sealed partial class DMISpriteComponent : SharedDMISpriteComponent {
    [ViewVariables] public DreamIcon Icon { get; set; }
    [ViewVariables] public ScreenLocation? ScreenLocation { get; set; }
    [ViewVariables] public Vector2i BoundOffset { get; set; }
    /// <summary>bound_width and bound_height in pixels</summary>
    [ViewVariables] public Vector2i BoundSize { get; set; }
    /// <summary>The map view's look at this entity in the last frame and what it was made from (PERF-47)</summary>
    internal DreamViewOverlay.KeptLook? KeptLook;
    /// <summary>The last animate() step run: its sequence serial and index (a step that comes again is not run)</summary>
    internal int AnimSerial, AnimIndex;
}
