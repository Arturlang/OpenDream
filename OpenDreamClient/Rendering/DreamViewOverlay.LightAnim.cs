using OpenDreamShared;
using OpenDreamShared.Rendering;

namespace OpenDreamClient.Rendering;

// Engine light effect "Animated lights" (menu OpenDream > Light effects): a light with an animation (od_light_anim)
// has its power times LightAnim.Factor each frame, here on the client: no server work and no state after the first.
// The server's light level (od_lumcount) stays the base value.
internal sealed partial class DreamViewOverlay {
    /// <summary>Lights with an animation looked at in the last frame (test probe)</summary>
    public static int AnimatedLights;

    private double _animTime;
    private int _animSeen;

    private bool AnimOn => _configManager.GetCVar(OpenDreamCVars.LightAnim);

    private void StartLightAnim() {
        _animTime = _gameTiming.RealTime.TotalSeconds;
        _animSeen = 0;
    }

    /// <summary>A frame with an animated light in it is drawn (no held frame)</summary>
    private void EndLightAnim() {
        AnimatedLights = _animSeen;
        if (_animSeen > 0 && AnimOn)
            RequestRedraw("animated lights");
    }

    /// <summary>The factor on the light's power now; 1 with no animation or Animated lights off</summary>
    private float AnimFactor(DreamLightComponent light, EntityUid uid) {
        if (light.AnimKind == LightAnim.None)
            return 1f;
        _animSeen++;
        if (!AnimOn)
            return 1f;
        var f = LightAnim.Factor(light.AnimKind, light.AnimSpeed, light.AnimDepth, light.AnimPhase, _animTime, uid.Id);
        // In 1/64 steps (tg's corner rounding): the tg look's field is not made again for a change it cannot show
        return MathF.Round(f * 64) / 64;
    }
}
