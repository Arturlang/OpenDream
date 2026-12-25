using OpenDreamShared;
using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using System.IO;
using OpenDreamClient.Resources.ResourceTypes;
using Robust.Client.Graphics;
using Robust.Shared.Graphics;
using Robust.Shared.Map;

namespace OpenDreamClient.Rendering;

// PERF-11 step B: moving lights (od_set_light Dynamic; /tg/'s overlay lights: flashlights, PDAs, lit mobs, cones and
// beams). Each frame each is drawn per pixel where its holder is drawn now (with the glide), facing the holder's dir,
// on the dynamic light plane (tg: O_LIGHTING_VISUAL_PLANE), with tg's profile and alpha. Walls of every grid in view stop
// it, each grid's tiles in its own frame (a turned or moving ship's walls cast exact shadows). No field, no appearance.
internal sealed partial class DreamViewOverlay {
    /// <summary>Moving lights drawn in the last frame (test probe)</summary>
    public static int DynamicLightsDrawn;

    /// <summary>Grids whose walls the last moving light was drawn with (test probe)</summary>
    public static int DynamicWallLayers;

    private readonly record struct DynamicLight(Vector2 Center, Vector2 Origin, float Radius, Vector2 Axis, Vector2 Dir,
        Color Color, float Alpha, float ConeAlpha, bool Cone, bool Negative, bool Walls, AtomDirection ConeDir);

    // The game's cone image (od_light_cone), a texture a dir; its side in tiles
    private string _coneKey = "";
    private readonly Dictionary<AtomDirection, OwnedTexture> _coneTextures = new();
    private float _coneSide;

    private static readonly AtomDirection[] ConeDirs = {
        AtomDirection.North, AtomDirection.South, AtomDirection.East, AtomDirection.West,
        AtomDirection.Northeast, AtomDirection.Northwest, AtomDirection.Southeast, AtomDirection.Southwest
    };

    /// <summary>Loads the cone image when the game names another one</summary>
    private void UpdateCone() {
        var key = _configManager.GetCVar(OpenDreamCVars.EngineLightCone);
        if (key == _coneKey)
            return;
        _coneKey = key;
        foreach (var texture in _coneTextures.Values)
            texture.Dispose();
        _coneTextures.Clear();
        var colon = key.IndexOf(':');
        if (colon <= 0 || !int.TryParse(key.AsSpan(0, colon), out var id))
            return;

        var state = key.Substring(colon + 1);
        _dreamResourceManager.LoadResourceAsync<DMIResource>(id, dmi => {
            if (key != _coneKey)
                return;
            var parameters = new TextureLoadParameters { Srgb = false, SampleParameters = new TextureSampleParameters { Filter = false } };
            foreach (var dir in ConeDirs) {
                if (dmi.GetStateAsPng(state, dir) is not { } png)
                    continue;
                using var stream = new MemoryStream(png);
                _coneTextures[dir] = _clyde.LoadTextureFromPNGStream(stream, "Engine light cone", parameters);
            }

            _coneSide = dmi.IconSize.X / (float)IconSize;
            RequestRedraw("light cone");
        });
    }

    /// <summary>The 8-way dir nearest a vector of the view</summary>
    private static AtomDirection NearestDir(Vector2 v) {
        var angle = MathF.Atan2(v.X, v.Y) * 180 / MathF.PI; // 0 north, clockwise
        var octant = ((int)MathF.Round(angle / 45) % 8 + 8) % 8;
        return octant switch {
            0 => AtomDirection.North, 1 => AtomDirection.Northeast, 2 => AtomDirection.East, 3 => AtomDirection.Southeast,
            4 => AtomDirection.South, 5 => AtomDirection.Southwest, 6 => AtomDirection.West, _ => AtomDirection.Northwest
        };
    }

    private readonly List<DynamicLight> _dynamicLights = new();
    private readonly List<DynamicLight> _lastDynamicLights = new();
    private readonly RendererMetaData _dynamicLightSprite = new();
    private int _dynamicPlane;

    private bool DynamicLightOn => _configManager.GetCVar(OpenDreamCVars.EngineDynamicLightOn) && EngineLightChosen;

    /// <summary>tg's light_overlay: SHORT_CAST, a cast of this or less is not shortened on a diagonal</summary>
    private const float ShortCast = 2;

    /// <summary>The moving lights of the eye's map, where their holders are drawn now</summary>
    private void CollectDynamicLights(MapId mapId) {
        _dynamicLights.Clear();
        if (!DynamicLightOn)
            return;

        UpdateCone();
        _entityManager.TryGetComponent<DreamLightMaskComponent>(_currentLightEyeGrid, out var levelMask);
        _dynamicPlane = levelMask is { HasDynamicPlane: true } ? levelMask.DynamicPlane : _configManager.GetCVar(OpenDreamCVars.EngineDynamicLightPlane);
        foreach (var (light, xform, uid) in LightCandidates(mapId)) {
            if (!light.Dynamic || xform.GridUid is not { } lightGrid)
                continue;

            // Where the holder is drawn now (the glide), in the view's tiles
            var origin = ToView(_transformSystem.GetWorldPosition(xform));
            if (HoldWalkOn && lightGrid == _currentLightEyeGrid)
                origin = WholePixels(origin);
            // The holder's dir, turned with its grid into the view
            var dir = DirVector(light.DirAngle);
            if (_spriteQuery.TryGetComponent(xform.ParentUid, out var holderSprite) && holderSprite.Icon.Appearance is { } look)
                dir = DirVector(look.Direction);
            if (lightGrid != _currentLightEyeGrid && _otherGridFrames.TryGetValue(lightGrid, out var frame)) {
                var turned = Vector2.TransformNormal(dir, frame.ToView);
                dir = turned.LengthSquared() > 0 ? Vector2.Normalize(turned) : dir;
            }

            var range = light.Range;
            var radius = MathF.Max(range - 0.5f, 0.5f);
            var power = MathF.Abs(light.Power);
            var center = origin + light.Offset;
            var axis = Vector2.One;
            var cast = light.Cast > 0;
            if (cast) {
                // tg's cast_directional_light: forward up to cast tiles, onto the first wall; diagonals do not move
                var cardinal = MathF.Abs(dir.X) < 0.01f || MathF.Abs(dir.Y) < 0.01f;
                if (cardinal) {
                    var distance = light.Cast;
                    for (var i = 1; i <= (int)light.Cast; i++) {
                        if (OpaqueAtView(origin + dir * i)) {
                            distance = i;
                            break;
                        }
                    }

                    center += dir * distance;
                }

                if (light.Beam && range > 1)
                    axis = new Vector2(1, range - range / 5);
            }

            // tg's alpha from the base power; an animation scales the light drawn
            var anim = AnimFactor(light, uid);
            _dynamicLights.Add(new DynamicLight(center, origin, radius, axis, dir, light.Color,
                anim * MathF.Min(230, power * 120 + 30) / 255f, anim * MathF.Min(120, power * 60 + 15) / 255f, cast,
                light.Power < 0, light.Walls, NearestDir(dir)));
        }

        // A change asks for a full draw (no held frame)
        var same = _dynamicLights.Count == _lastDynamicLights.Count;
        for (var i = 0; same && i < _dynamicLights.Count; i++)
            same = _dynamicLights[i] == _lastDynamicLights[i];
        if (!same) {
            _lastDynamicLights.Clear();
            _lastDynamicLights.AddRange(_dynamicLights);
            RequestRedraw("dynamic lights");
        }
    }

    private static Vector2 DirVector(float dirAngle) {
        var a = dirAngle * MathF.PI / 180;
        return new Vector2(MathF.Sin(a), MathF.Cos(a));
    }

    private static Vector2 DirVector(AtomDirection direction) {
        float x = 0, y = 0;
        if ((direction & AtomDirection.North) != 0) y += 1;
        if ((direction & AtomDirection.South) != 0) y -= 1;
        if ((direction & AtomDirection.East) != 0) x += 1;
        if ((direction & AtomDirection.West) != 0) x -= 1;
        var v = new Vector2(x, y);
        return v.LengthSquared() > 0 ? Vector2.Normalize(v) : new Vector2(0, -1);
    }

    /// <summary>A wall of any grid in view at a point of the view (its own tiles, in its own frame)</summary>
    private bool OpaqueAtView(Vector2 view) {
        foreach (var layer in _wallLayers) {
            Matrix3x2.Invert(layer.ToView, out var fromView);
            var g = Vector2.Transform(view, fromView);
            var t = new Vector2i((int)MathF.Floor(g.X + 0.5f), (int)MathF.Floor(g.Y + 0.5f)) - layer.TileBox.BottomLeft;
            var h = layer.TileBox.Height + 1;
            if (t.X < 0 || t.Y < 0 || t.X > layer.TileBox.Width || t.Y >= h)
                continue;
            if (layer.OwnTiles[t.X * h + t.Y] == 2)
                return true;
        }

        return false;
    }

    private void AddDynamicLightSprite(Dictionary<int, DreamPlane> planes, Vector2i viewportSize) {
        DynamicLightsDrawn = 0;
        if (!DynamicLightOn || _dynamicLights.Count == 0)
            return;

        var plane = GetPlane(planes, _dynamicPlane, viewportSize);
        var sprite = _dynamicLightSprite;
        sprite.Reset();
        sprite.EngineLight = true;
        sprite.Plane = _dynamicPlane;
        // After every grid's sprites (the host's are erased under hulls first), before screen objects
        sprite.GridRank = int.MaxValue;
        var at = plane.Sprites.Count;
        for (var i = 0; i < plane.Sprites.Count; i++) {
            if (plane.Sprites[i].IsScreen) {
                at = i;
                break;
            }
        }

        plane.Sprites.Insert(at, sprite);
    }

    // A shader instance a quad: draws with one instance are batched with its last uniforms
    private readonly List<ShaderInstance> _dynamicAddShaders = new(), _dynamicSubShaders = new();

    private ShaderInstance DynamicShader(bool negative, int index) {
        var pool = negative ? _dynamicSubShaders : _dynamicAddShaders;
        while (pool.Count <= index)
            pool.Add(_protoManager.Index<ShaderPrototype>(negative ? "engine_dynlight_sub" : "engine_dynlight").InstanceUnique());
        return pool[index];
    }

    private void DrawDynamicLights(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        handle.SetTransform(ToTarget(CameraPixels(positionOffset) * CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        int adds = 0, subs = 0;
        foreach (var light in _dynamicLights) {
            var shader = DynamicShader(light.Negative, light.Negative ? subs++ : adds++);
            DrawDynamicQuad(handle, shader, light, light.Center, light.Radius, light.Axis, light.Alpha, 0, positionOffset);
            // The cone: round the holder, a fan along its dir (tg's light_cone)
            if (light.Cone) {
                var cone = DynamicShader(light.Negative, light.Negative ? subs++ : adds++);
                // The game's image, the frame of the holder's dir, centred on it; else a fan
                if (_coneTextures.TryGetValue(light.ConeDir, out var coneTexture))
                    DrawDynamicQuad(handle, cone, light, light.Origin, _coneSide / 2, Vector2.One, light.ConeAlpha, 0, positionOffset, coneTexture);
                else
                    DrawDynamicQuad(handle, cone, light, light.Origin, light.Radius, Vector2.One, light.ConeAlpha, 45, positionOffset);
            }

            DynamicLightsDrawn++;
        }

        handle.UseShader(null);
    }

    // The layers whose walls the shaders walk this frame, in a fixed order
    private readonly List<LightLayer> _wallLayers = new();

    /// <summary>Once a frame after the layers: up to 4 grids of the eye's map with walls (levels below are not)</summary>
    private void CollectWallLayers() {
        _wallLayers.Clear();
        foreach (var layer in _lightLayers.Values) {
            if (_wallLayers.Count == 4)
                break;
            if (layer.Ready && layer.Occ != null && layer.Map == _currentLightEyeMap && Matrix3x2.Invert(layer.ToView, out _))
                _wallLayers.Add(layer);
        }
    }

    /// <summary>The walls of up to 4 grids in view, each in its own frame. sides: a wall's pixel takes the light of its
    /// open sides (the SS14 look and vision shading), else the mix of its corners. gaps: a 1-tile gap in a wall
    /// (window, door) too.</summary>
    private void SetDynamicWalls(ShaderInstance shader, List<LightLayer>? walls = null, bool sides = false, bool gaps = false,
        bool ownTiles = false) {
        shader.SetParameter("wallSides", sides ? 1f : 0f);
        shader.SetParameter("gapSides", gaps ? 1f : 0f);
        shader.SetParameter("wallFade", gaps && WallFade ? 1f : 0f);
        var count = 0;
        foreach (var layer in walls ?? _wallLayers) {
            var fromView = Matrix3x2.Identity;
            if (!ownTiles)
                Matrix3x2.Invert(layer.ToView, out fromView);
            shader.SetParameter(OccNames[count], layer.Occ!);
            shader.SetParameter(LinNames[count], new Vector4(fromView.M11, fromView.M12, fromView.M21, fromView.M22));
            shader.SetParameter(TrNames[count], new Vector2(fromView.M31, fromView.M32));
            shader.SetParameter(BoxNames[count], new Vector4(layer.TileBox.Left, layer.TileBox.Bottom,
                layer.TileBox.Width + 1, layer.TileBox.Height + 1));
            shader.SetParameter(WallNames[count], layer.WallBox);
            count++;
        }

        // Unused samplers still need a texture
        for (var i = count; i < 4; i++)
            shader.SetParameter(OccNames[i], Texture.White);
        shader.SetParameter("occCount", (float)count);
        DynamicWallLayers = count;
    }

    private static readonly string[] OccNames = { "occ0", "occ1", "occ2", "occ3" };
    private static readonly string[] LinNames = { "lin0", "lin1", "lin2", "lin3" };
    private static readonly string[] TrNames = { "tr0", "tr1", "tr2", "tr3" };
    private static readonly string[] BoxNames = { "box0", "box1", "box2", "box3" };
    private static readonly string[] WallNames = { "wall0", "wall1", "wall2", "wall3" };

    private void DrawDynamicQuad(DrawingHandleWorld handle, ShaderInstance shader, in DynamicLight light, Vector2 center,
        float radius, Vector2 axis, float alpha, float fan, Vector2 positionOffset, Texture? image = null) {
        var color = light.Color;
        SetDynamicWalls(shader);
        shader.SetParameter("origin", light.Origin);
        shader.SetParameter("dir", light.Dir);
        shader.SetParameter("walls", light.Walls ? 1f : 0f);
        shader.SetParameter("center", center);
        shader.SetParameter("radius", radius);
        shader.SetParameter("axis", axis);
        shader.SetParameter("fan", fan);
        shader.SetParameter("useImage", image != null ? 1f : 0f);
        shader.SetParameter("lightColor", new Vector4(color.R, color.G, color.B, alpha));
        shader.SetParameter("softSamples", _configManager.GetCVar(OpenDreamCVars.EngineLightSoftEdge) ? 1f : 0f);
        shader.SetParameter("lightSoft", light.Walls ? ShadowSoftness : 0f);
        // Sprite space: tile t is drawn from t - 0.5 to t + 0.5
        var corner = (center - new Vector2(radius) + positionOffset) * IconSize;
        handle.UseShader(shader);
        handle.DrawTextureRect(image ?? Texture.White, Box2.FromDimensions(corner, new Vector2(2 * radius * IconSize)));
    }
}
