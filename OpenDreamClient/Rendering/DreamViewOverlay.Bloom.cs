using OpenDreamShared;
using Robust.Client.Graphics;

namespace OpenDreamClient.Rendering;

// Engine light effect "Bloom" (menu OpenDream > Light effects): a soft glow round each light source the eye sees,
// added on top of the lit picture. The light plane multiplies the game, so a glow on it could only lift lit pixels;
// the glow is drawn after the step that multiplies the light in (the light plane's own composite, or the relay of its
// render target with BLEND_MULTIPLY, as /tg/'s lighting plate into its game plate). Only sources on tiles the eye
// sees: no glow through walls. The rest of the picture is as with bloom off.
internal sealed partial class DreamViewOverlay {
    /// <summary>Frames with a glow drawn since start (test probe)</summary>
    public static int BloomPasses;

    /// <summary>Glows drawn in the last frame (test probe)</summary>
    public static int GlowsDrawn;

    private readonly record struct Glow(Vector2 Center, Color Color);

    private readonly List<Glow> _glows = new(), _lastGlows = new();
    private readonly List<ShaderInstance> _glowShaders = new();
    private readonly RendererMetaData _glowSprite = new();

    /// <summary>The plane whose composite onto the base multiplies the light in (0: none), when no relay does it</summary>
    private int _glowBasePlane;

    private bool BloomOn => _configManager.GetCVar(OpenDreamCVars.LightBloom) && EngineLightChosen;

    private (bool, float, float, float, float, float, float, float) _bloomKey;

    /// <summary>Once a frame: a change of the bloom, fill, light or sight feather settings draws the frame again (no held
    /// frame)</summary>
    private void UpdateBloomKey() {
        var key = (BloomOn, _configManager.GetCVar(OpenDreamCVars.LightBloomStrength), _configManager.GetCVar(OpenDreamCVars.LightBloomSize),
            ShadowFill, Feather, LampSize, FovSoftness, FovThin);
        if (key == _bloomKey)
            return;
        _bloomKey = key;
        RequestRedraw("light bloom");
    }

    /// <summary>After the lights are collected: a glow for each source on a tile the eye sees</summary>
    private void CollectGlows(Vector2i tileMin) {
        _glows.Clear();
        if (BloomOn && EngineLightOn && _tileInfo != null) {
            var strength = Math.Clamp(_configManager.GetCVar(OpenDreamCVars.LightBloomStrength), 0f, 2f);
            foreach (var (light, xform, uid) in LightCandidates(_currentLightEyeMap)) {
                if (light.Dynamic || light.Power <= 0 || light.Range <= 0 || !StaticLightPlace(light, xform, out var center, out var origin))
                    continue;
                AddGlow(center, origin, light.Color, light.Power * AnimFactor(light, uid), strength, tileMin);
            }

            foreach (var light in _dynamicLights) {
                if (!light.Negative)
                    AddGlow(light.Origin, light.Origin, light.Color, light.Alpha * 1.2f, strength, tileMin);
            }
        }

        var same = _glows.Count == _lastGlows.Count;
        for (var i = 0; same && i < _glows.Count; i++)
            same = _glows[i] == _lastGlows[i];
        if (!same) {
            _lastGlows.Clear();
            _lastGlows.AddRange(_glows);
            RequestRedraw("light bloom");
        }
    }

    private void AddGlow(Vector2 center, Vector2 origin, Color color, float power, float strength, Vector2i tileMin) {
        // The source's own tile (a wall light: the floor before the wall) must be seen
        var x = (int)MathF.Floor(origin.X + 0.5f) - tileMin.X;
        var y = (int)MathF.Floor(origin.Y + 0.5f) - tileMin.Y;
        if (x < 0 || y < 0 || x >= _tileInfo!.GetLength(0) || y >= _tileInfo.GetLength(1) || _tileInfo[x, y] is not { IsVisible: true })
            return;
        var k = MathF.Min(power, 2f) * strength;
        if (k <= 0.004f)
            return;
        _glows.Add(new Glow(center, new Color(color.R * k, color.G * k, color.B * k, 1)));
    }

    /// <summary>
    /// The glow goes after the step that multiplies the light plane into the picture: from the eye's light plane, along
    /// its master's render_target and the relays that read it, to the first relay with BLEND_MULTIPLY (the sprite then
    /// goes after it), or a master that is drawn onto the base with BLEND_MULTIPLY (drawn after that composite)
    /// </summary>
    private void AddGlowSprite(Dictionary<int, DreamPlane> planes) {
        _glowBasePlane = 0;
        GlowsDrawn = 0;
        if (_glows.Count == 0)
            return;

        var planeIndex = _lightLayers.TryGetValue(_currentLightEyeGrid, out var eyeLayer) ? eyeLayer.Plane
            : _configManager.GetCVar(OpenDreamCVars.EngineLightPlane);
        for (var hop = 0; hop < 8 && planeIndex != 0; hop++) {
            if (!planes.TryGetValue(planeIndex, out var plane) || plane.Master is not { } master)
                return;
            var name = master.RenderTarget;
            if (string.IsNullOrEmpty(name) || !name.StartsWith('*')) {
                if (master.BlendMode == OpenDreamShared.Dream.BlendMode.Multiply)
                    _glowBasePlane = planeIndex;
                return;
            }

            RendererMetaData? relay = null;
            DreamPlane? relayPlane = null;
            foreach (var other in planes.Values) {
                foreach (var sprite in other.Sprites) {
                    if (sprite.RenderSource == name) {
                        relay = sprite;
                        relayPlane = other;
                        break;
                    }
                }

                if (relay != null)
                    break;
            }

            if (relay == null || relayPlane == null)
                return;
            if (relay.BlendMode == OpenDreamShared.Dream.BlendMode.Multiply) {
                var glow = _glowSprite;
                glow.Reset();
                glow.EngineLight = true;
                glow.Plane = relayPlane.Index;
                glow.IsScreen = relay.IsScreen;
                glow.Layer = relay.Layer;
                relayPlane.Sprites.Insert(relayPlane.Sprites.IndexOf(relay) + 1, glow);
                return;
            }

            planeIndex = relayPlane.Index;
        }
    }

    /// <summary>Draws the glows; positionOffset as the plane's sprites (view tile t covers t - 0.5 .. t + 0.5)</summary>
    private void DrawGlows(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        var allocAt = InnerStart();
        var ticksAt = InnerTicks();
        var radius = Math.Clamp(_configManager.GetCVar(OpenDreamCVars.LightBloomSize), 0.1f, 4f);
        handle.SetTransform(ToTarget(CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        for (var i = 0; i < _glows.Count; i++) {
            // A shader instance a quad: draws with one instance are batched with its last uniforms
            while (_glowShaders.Count <= i)
                _glowShaders.Add(_protoManager.Index<ShaderPrototype>(OdShaderId.EngineGlow).InstanceUnique());
            var shader = _glowShaders[i];
            var glow = _glows[i];
            shader.SetParameter("glowColor", new Vector3(glow.Color.R, glow.Color.G, glow.Color.B));
            handle.UseShader(shader);
            var corner = (glow.Center - new Vector2(radius) + positionOffset) * IconSize;
            handle.DrawTextureRect(Texture.White, Box2.FromDimensions(corner, new Vector2(2 * radius * IconSize)));
        }

        handle.UseShader(null);
        GlowsDrawn = _glows.Count;
        BloomPasses++;
        InnerMark(SplitBloom, allocAt, ticksAt);
    }

    /// <summary>In DrawPlanes, after a plane's composite onto the base (view tile t covers t - 0.5 .. t + 0.5 there)</summary>
    private void DrawGlowsOnBase(DrawingHandleWorld handle, int planeIndex, Vector2i baseSize, Box2 worldAABB) {
        if (planeIndex != _glowBasePlane || _glowBasePlane == 0 || _glows.Count == 0)
            return;
        DrawGlows(handle, baseSize, -worldAABB.BottomLeft);
    }
}
