using OpenDreamShared;
using OpenDreamShared.Rendering;
using Robust.Client.Graphics;
using Robust.Shared.Map;

namespace OpenDreamClient.Rendering;

// PERF-11 B, the SS14 vision mode (opendream.sight_rays): black where lines from the eye, where it is drawn now, do not
// reach past the walls of every grid, each in its own frame as drawn now, soft over a part of a tile (engine_fov.swsl).
// Tiles are drawn when some part of them is reached (RaySight.PartSeen), so the shading alone hides the rest. Drawn
// last on the game's light plane (od_light_plane), so tg's light (lighting objects or the engine's) is darkened there;
// with no light plane, none.
internal sealed partial class DreamViewOverlay {
    private readonly RendererMetaData _fovSprite = new();
    private ShaderInstance? _fovShader;
    private Vector2 _fovEye;
    private Box2 _fovArea;
    private bool _fovReady;

    /// <summary>The shading was drawn in the last frame (test probe)</summary>
    public static bool FovDrawn;

    /// <summary>The shading's eye point and the eye's tile in the last frame (test probe)</summary>
    public static string FovEyeText =>
        _probeFovEye.X.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "," +
        _probeFovEye.Y.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " tile " +
        _probeFovTile.X + "," + _probeFovTile.Y;

    private static Vector2 _probeFovEye;
    private static Vector2i _probeFovTile;

    /// <summary>The rule this client's picture is drawn by: its own pick when the server lets players pick, else the
    /// server's (the server's sight answers always follow the server's)</summary>
    private bool SightRaysOn => PictureRays(_configManager);

    public static bool PictureRays(Robust.Shared.Configuration.IConfigurationManager cfg) =>
        cfg.GetCVar(OpenDreamCVars.SightPictureChoice) ? cfg.GetCVar(OpenDreamCVars.SightPicture) : cfg.GetCVar(OpenDreamCVars.SightRays);

    /// <summary>The eye where it is drawn in this frame (its glide, its pixel steps, its ship's frame) in the eye grid's
    /// tiles, tile t centred on t: the SS14 vision shading and its tiles are cast from it</summary>
    private Vector2 _drawnEyePoint;

    private Vector2 DrawnEyePoint(TransformComponent eyeXform, EntityUid gridUid, TileRef eyeTile) {
        var local = eyeXform.ParentUid == gridUid ? eyeXform.LocalPosition : ToView(_transformSystem.GetWorldPosition(eyeXform));
        // An atom on tile t is at t in its grid's frame
        return new Vector2(OffEdge(local.X, eyeTile.GridIndices.X), OffEdge(local.Y, eyeTile.GridIndices.Y));
    }

    /// <summary>A point on the line between two tiles is moved a little to the eye tile's side: a line from the edge
    /// starts in the tile past it, and a wall there would be seen through for that frame</summary>
    private static float OffEdge(float v, int tile) {
        var edge = MathF.Round(v + 0.5f) - 0.5f;
        if (MathF.Abs(v - edge) >= 0.01f)
            return v;
        return edge + (tile > edge ? 0.01f : -0.01f);
    }

    /// <summary>After the light layers (their walls): the eye and the view's tiles for the shading</summary>
    private void UpdateFov(TileRef eyeTile) {
        _fovReady = false;
        if (!SightRaysOn || _tileInfo == null || _wallLayers.Count == 0)
            return;

        _fovEye = _drawnEyePoint;
        _probeFovEye = _fovEye;
        _probeFovTile = eyeTile.GridIndices;
        var low = eyeTile.GridIndices - _tileInfoEyeIndex;
        _fovArea = Box2.FromDimensions(new Vector2(low.X - 0.5f, low.Y - 0.5f), new Vector2(_tileInfo.GetLength(0), _tileInfo.GetLength(1)));
        _fovReady = true;
    }

    private void AddFovSprite(Dictionary<int, DreamPlane> planes, Vector2i viewportSize) {
        FovDrawn = false;
        // The eye level's own light plane (tg: each level of a stack has its plane offset), as its light layer
        _entityManager.TryGetComponent<DreamLightMaskComponent>(_currentLightEyeGrid, out var levelMask);
        var planeIndex = levelMask is { HasPlane: true } ? levelMask.Plane : _configManager.GetCVar(OpenDreamCVars.EngineLightPlane);
        if (!_fovReady || planeIndex == 0)
            return;

        var plane = GetPlane(planes, planeIndex, viewportSize);
        var sprite = _fovSprite;
        sprite.Reset();
        sprite.EngineLight = true;
        sprite.Plane = planeIndex;
        sprite.GridRank = int.MaxValue;
        sprite.Layer = float.MaxValue;
        var at = plane.Sprites.Count;
        for (var i = 0; i < plane.Sprites.Count; i++) {
            if (plane.Sprites[i].IsScreen) {
                at = i;
                break;
            }
        }

        plane.Sprites.Insert(at, sprite);
        FovDrawn = true;
    }

    private void DrawFov(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        _fovShader ??= _protoManager.Index<ShaderPrototype>("engine_fov").InstanceUnique();
        SetDynamicWalls(_fovShader, sides: true);
        _fovShader.SetParameter("softSamples", _configManager.GetCVar(OpenDreamCVars.EngineLightSoftEdge) ? 1f : 0f);
        _fovShader.SetParameter("eye", _fovEye);
        _fovShader.SetParameter("area", new Vector4(_fovArea.Left, _fovArea.Bottom, _fovArea.Width, _fovArea.Height));
        handle.SetTransform(ToTarget(CameraPixels(positionOffset) * CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        handle.UseShader(_fovShader);
        handle.DrawTextureRect(Texture.White, Box2.FromDimensions((_fovArea.BottomLeft + positionOffset) * IconSize, _fovArea.Size * IconSize));
        handle.UseShader(null);
    }
}
