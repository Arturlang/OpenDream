using OpenDreamShared;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Client option "Smooth rotations" (MISC-50, cvar opendream.smooth_rotate, menu entry opendream_smoothrotate).
/// Off: the map is drawn as BYOND draws it.
/// </summary>
internal sealed partial class DreamViewOverlay {
    /// <summary>The option is on</summary>
    public bool SmoothRotate { get; private set; }

    /// <summary>At the start of each frame: a change draws the map again (held frames, kept group textures)</summary>
    private void ReadSmoothRotate() {
        var on = _configManager.GetCVar(OpenDreamCVars.SmoothRotate);
        if (on == SmoothRotate)
            return;

        SmoothRotate = on;
        RequestRedraw();
    }
}
