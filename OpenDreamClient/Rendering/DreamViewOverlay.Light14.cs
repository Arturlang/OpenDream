using OpenDreamShared;
using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using Robust.Client.Graphics;
using Robust.Shared.Map;

namespace OpenDreamClient.Rendering;

// PERF-11 C, the SS14 look (menu OpenDream > SS14 light look; opendream.light_look 1): the static light of the eye's
// map per pixel. The layers draw black where the engine's light goes (their masks stay: od_light_tile, ship tiles); then
// each source is a quad added (or taken away) on the same plane: tg's falloff at the pixel, soft shadows of every
// grid's walls in their own frames (engine_light14_body.swsl). Levels seen below keep the tg look.
internal sealed partial class DreamViewOverlay {
    private readonly record struct Light14(Vector2 Center, Vector2 Origin, float Range, float Height, float Cone, float DirAngle, Color Color, bool Negative, bool WallFade);

    private readonly List<Light14> _lights14 = new(), _lastLights14 = new();
    private readonly RendererMetaData _light14Sprite = new();
    private readonly List<ShaderInstance> _light14Add = new(), _light14Sub = new();
    private int _light14Plane;

    /// <summary>Static lights drawn per pixel in the last frame (test probe)</summary>
    public static int Lights14Drawn;

    /// <summary>engine_light14_body.swsl falloffRing: the light reaches this far past its range</summary>
    private const float Light14Ring = 0.6f;

    private bool WallFade => _configManager.GetCVar(OpenDreamCVars.LightWallFade);

    private bool Look14 => _configManager.GetCVar(OpenDreamCVars.LightLook) == 1;

    /// <summary>The static lights of the eye's map round the view, in the view's tiles (after the layers)</summary>
    private void CollectLights14(MapId mapId) {
        _lights14.Clear();
        if (!EngineLightOn || !Look14)
            return;

        _light14Plane = _lightLayers.TryGetValue(_currentLightEyeGrid, out var eyeLayer) ? eyeLayer.Plane : 0;
        foreach (var (light, xform, uid) in LightCandidates(mapId)) {
            if (light.Dynamic || light.Range <= 0 || light.Power == 0 || !StaticLightPlace(light, xform, out var center, out var origin, out var toView))
                continue;

            // The fan's dir turned with its grid (clockwise from north)
            var dirAngle = light.DirAngle - MathF.Atan2(toView.M12, toView.M11) * 180 / MathF.PI;
            dirAngle = (dirAngle % 360 + 360) % 360;
            var power = MathF.Abs(light.Power) * AnimFactor(light, uid);
            _lights14.Add(new Light14(center, origin, light.Range, light.Height, light.Angle, dirAngle,
                new Color(light.Color.R * power, light.Color.G * power, light.Color.B * power, 1), light.Power < 0, WallFade));
        }

        // A change asks for a full draw (no held frame)
        var same = _lights14.Count == _lastLights14.Count;
        for (var i = 0; same && i < _lights14.Count; i++)
            same = _lights14[i] == _lastLights14[i];
        if (!same) {
            _lastLights14.Clear();
            _lastLights14.AddRange(_lights14);
            RequestRedraw();
        }
    }

    private bool StaticLightPlace(DreamLightComponent light, TransformComponent xform, out Vector2 center, out Vector2 origin) =>
        StaticLightPlace(light, xform, out center, out origin, out _);

    /// <summary>A static light's place in the view's tiles, where its holder is drawn now; false off the view's grids</summary>
    private bool StaticLightPlace(DreamLightComponent light, TransformComponent xform, out Vector2 center, out Vector2 origin,
        out Matrix3x2 toView) {
        center = origin = default;
        toView = Matrix3x2.Identity;
        if (xform.GridUid is not { } lightGrid)
            return false;

        var parent = xform.ParentUid;
        var local = parent != lightGrid && _xformQuery.TryGetComponent(parent, out var parentXform)
            ? parentXform.LocalPosition
            : xform.LocalPosition;
        // On a movable: drawn where the movable is drawn now (its glide), not a tile at a time
        var glide = Vector2.Zero;
        if (_spriteQuery.HasComponent(parent) && _xformQuery.TryGetComponent(parent, out var movableXform)) {
            local = LogicalLocal(parent, movableXform);
            if (movableXform.ParentUid == lightGrid)
                glide = movableXform.LocalPosition - local;
        }

        var tileOnGrid = new Vector2(MathF.Floor(local.X + 0.001f), MathF.Floor(local.Y + 0.001f)) + glide;
        if (lightGrid != _currentLightEyeGrid) {
            if (!_otherGridFrames.TryGetValue(lightGrid, out var frame))
                return false;
            toView = frame.ToView;
        }

        center = Vector2.Transform(tileOnGrid + light.Offset, toView);
        // Shadows are cast from inside the light's own tile: a light moved onto the wall it hangs on (tg's wall
        // lights) cast the walls of that row over the row itself, dark wedges down a lit wall
        origin = Vector2.Transform(tileOnGrid + Vector2.Clamp(light.Offset, new Vector2(-0.45f), new Vector2(0.45f)), toView);
        return true;
    }

    private void AddLight14Sprite(Dictionary<int, DreamPlane> planes, Vector2i viewportSize) {
        Lights14Drawn = 0;
        if (_lights14.Count == 0 || _light14Plane == 0)
            return;

        var plane = GetPlane(planes, _light14Plane, viewportSize);
        var sprite = _light14Sprite;
        sprite.Reset();
        sprite.EngineLight = true;
        sprite.Plane = _light14Plane;
        // After every grid's light layer, before the shading and screen objects
        sprite.GridRank = int.MaxValue;
        sprite.Layer = float.MaxValue / 2;
        var at = plane.Sprites.Count;
        for (var i = 0; i < plane.Sprites.Count; i++) {
            if (plane.Sprites[i].IsScreen || plane.Sprites[i] == _fovSprite) {
                at = i;
                break;
            }
        }

        plane.Sprites.Insert(at, sprite);
    }

    private ShaderInstance Light14Shader(bool negative, int index) {
        var pool = negative ? _light14Sub : _light14Add;
        while (pool.Count <= index)
            pool.Add(_protoManager.Index<ShaderPrototype>(negative ? "engine_light14_sub" : "engine_light14").InstanceUnique());
        return pool[index];
    }

    private void DrawLights14(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        handle.SetTransform(ToTarget(CameraPixels(positionOffset) * CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        int adds = 0, subs = 0;
        var soft = _configManager.GetCVar(OpenDreamCVars.EngineLightSoftEdge) ? 1f : 0f;
        var lightSoft = ShadowSoftness;
        foreach (var light in _lights14) {
            // A shader instance a quad: draws with one instance are batched with its last uniforms
            var shader = Light14Shader(light.Negative, light.Negative ? subs++ : adds++);
            SetDynamicWalls(shader, sides: true, gaps: true);
            shader.SetParameter("softSamples", soft);
            shader.SetParameter("lightSoft", lightSoft);
            shader.SetParameter("center", light.Center);
            shader.SetParameter("origin", light.Origin);
            shader.SetParameter("range", light.Range);
            var extent = light.Range + Light14Ring;
            shader.SetParameter("extent", extent);
            shader.SetParameter("height", light.Height);
            shader.SetParameter("cone", light.Cone);
            shader.SetParameter("dirAngle", light.DirAngle);
            shader.SetParameter("lightColor", new Vector4(light.Color.R, light.Color.G, light.Color.B, 1));
            handle.UseShader(shader);
            var corner = (light.Center - new Vector2(extent) + positionOffset) * IconSize;
            handle.DrawTextureRect(Texture.White, Box2.FromDimensions(corner, new Vector2(2 * extent * IconSize)));
            Lights14Drawn++;
        }

        handle.UseShader(null);
        DarkenHiddenTiles(handle, targetSize, positionOffset);
    }

    private Vector2i _hiddenTilesLow;

    /// <summary>
    /// No light on the turfs the eye does not see (BYOND draws no lighting object there): else a lamp behind a wall
    /// lights the edge of a seen sprite that reaches over them. Not with Line of sight, which has its own shading.
    /// </summary>
    private void DarkenHiddenTiles(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        if (_tileInfo == null || _tileInfoRays || _otherGridFrames.Count > 0 || (_viewSight & SightFlags.SeeTurfs) != 0)
            return;

        handle.SetTransform(ToTarget(CameraPixels(positionOffset) * CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        for (var y = 0; y < _tileInfo.GetLength(1); y++) {
            var from = -1;
            for (var x = 0; x <= _tileInfo.GetLength(0); x++) {
                var hidden = x < _tileInfo.GetLength(0) && _tileInfo[x, y] is { IsVisible: false };
                if (hidden && from < 0)
                    from = x;
                if (hidden || from < 0)
                    continue;
                var corner = (_hiddenTilesLow + new Vector2(from - 0.5f, y - 0.5f) + positionOffset) * IconSize;
                handle.DrawRect(Box2.FromDimensions(corner, new Vector2((x - from) * IconSize, IconSize)), Color.Black);
                from = -1;
            }
        }
    }
}
