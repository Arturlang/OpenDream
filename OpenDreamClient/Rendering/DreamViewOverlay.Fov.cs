using OpenDreamShared;
using OpenDreamShared.Dream;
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

    /// <summary>The client mob's sight flags this frame</summary>
    private SightFlags _viewSight;

    /// <summary>After the light layers (their walls): the eye and the view's tiles for the shading</summary>
    private void UpdateFov(TileRef eyeTile) {
        _fovReady = false;
        _hiddenTilesLow = eyeTile.GridIndices - _tileInfoEyeIndex;
        if (!SightRaysOn || _tileInfo == null || _wallLayers.Count == 0)
            return;
        // SEE_TURFS (ghosts, x-ray, mesons) shows every turf; movables stay hidden by the tile rule unless their flag
        if ((_viewSight & SightFlags.SeeTurfs) != 0)
            return;

        _fovEye = _drawnEyePoint;
        _probeFovEye = _fovEye;
        _probeFovTile = eyeTile.GridIndices;
        var low = eyeTile.GridIndices - _tileInfoEyeIndex;
        _fovArea = Box2.FromDimensions(new Vector2(low.X - 0.5f, low.Y - 0.5f), new Vector2(_tileInfo.GetLength(0), _tileInfo.GetLength(1)));
        // The lean points of the tiles' eye (RaySight.SetEyePoint), so the shading and the tiles drawn agree
        _fovLeanCount = 0;
        _fovNear = Vector2.Zero;
        if (_raySightReady && _tileInfoRays && _rayPart) {
            _fovNear = new Vector2(_nearByondBits & 0x7FFF, _nearByondBits >> 15);
            _fovNearEye = _nearByondEye;
        }

        if (_raySightReady && _tileInfoRays) {
            var (ex, ey) = _raySight.EyeTile;
            for (var i = 0; i < 4; i++) {
                if ((_raySight.LeanDirs & (1 << i)) == 0)
                    continue;
                _fovLean[_fovLeanCount++] = new Vector2(ex + ((i & 1) == 0 ? -1 : 1) * (float)RaySight.LeanReach,
                    ey + ((i & 2) == 0 ? -1 : 1) * (float)RaySight.LeanReach);
            }
        }

        _fovReady = true;
    }

    private Vector2 _fovNear;
    private Vector2i _fovNearEye;
    private readonly Vector2[] _fovLean = new Vector2[4];
    private int _fovLeanCount;

    /// <summary>The eye level's own light plane (tg: each level of a stack has its plane offset); 0: none</summary>
    private int FovPlane(EntityUid eyeGrid) {
        _entityManager.TryGetComponent<DreamLightMaskComponent>(eyeGrid, out var levelMask);
        return levelMask is { HasPlane: true } ? levelMask.Plane : _configManager.GetCVar(OpenDreamCVars.EngineLightPlane);
    }

    // SIGHT-25: where Line of sight hides, the turfs are drawn and the shading leaves this share of the lit picture
    // (the light under it), so the map shows dim, never brighter than the seen part. Turfs only: no movables, no turf in
    // vis_contents (open space shows the level below), no client images, nothing above the light plane, no clicks.
    private float HiddenShow => _configManager.GetCVar(OpenDreamCVars.SightHiddenOn)
        ? Math.Clamp(_configManager.GetCVar(OpenDreamCVars.SightHiddenShow), 0f, 1f)
        : 0f;

    /// <summary>The turfs of hidden tiles are drawn dim this frame, under the light plane of this index</summary>
    private int _dimPlane;

    /// <summary>Hidden turfs drawn dim in the last frame (test probe)</summary>
    public static int DimTurfs;

    private void StartDimHidden(EntityUid eyeGrid, bool mainMap) {
        DimTurfs = 0;
        _dimPlane = 0;
        if (mainMap && _tileInfoRays && _rayPart && HiddenShow > 0)
            _dimPlane = FovPlane(eyeGrid);
    }

    /// <summary>A hidden tile's turf may be drawn dim: not one that shows another level (open space)</summary>
    private bool DimTurfAllowed(DreamIcon turfIcon) =>
        _dimPlane != 0 && turfIcon.Appearance is { } look && look.VisContents.Length == 0;

    /// <summary>The sprites of a dim turf (from first): none above the light plane, none takes a click</summary>
    private void FinishDimTurf(int first) {
        for (var i = _spriteContainer.Count - 1; i >= first; i--) {
            var sprite = _spriteContainer[i];
            if (sprite.Plane > _dimPlane) {
                _spriteContainer.RemoveAt(i);
                continue;
            }

            sprite.MouseOpacity = MouseOpacity.Transparent;
        }

        DimTurfs++;
    }

    /// <summary>A hidden tile's turf of the eye's grid, dim (not kept: a kept list of a seen turf has its images)</summary>
    private void DrawDimTurf(EntityUid gridUid, Robust.Shared.Map.Components.MapGridComponent grid, Vector2i tilePos, int z, sbyte seeVis) {
        var tileRef = _mapSystem.GetTileRef(gridUid, grid, tilePos);
        var turfIcon = TurfIconToDraw(tilePos, z, (uint)tileRef.Tile.TypeId);
        if (!DimTurfAllowed(turfIcon))
            return;

        var position = ToView(_mapSystem.GridTileToWorld(gridUid, grid, tilePos).Position) - Vector2.One;
        _turfSortId = TurfSortId(tileRef.X, tileRef.Y, turfIcon.Appearance?.Layer ?? 0);
        var first = _spriteContainer.Count;
        var tValue = 0;
        ProcessIconComponents(turfIcon, position, EntityUid.Invalid, false, ref tValue, _spriteContainer, seeVis);
        AddAreaSprites(tilePos, z, position, seeVis);
        FinishDimTurf(first);
        TagGrid(first, gridUid, null, _viewGridRank);
    }

    private void AddFovSprite(Dictionary<int, DreamPlane> planes, Vector2i viewportSize) {
        FovDrawn = false;
        var planeIndex = FovPlane(_currentLightEyeGrid);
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

    // Feathering (opendream.sight_feather, _width): the shading mixed with a small blur of itself at a quarter size, as
    // the light's feather (ShadowFill), so its edge and the steps of its 9 eye points are soft. Full strength: a mix
    // leaves part of each hard step. The blur reaches a fraction of a tile into the hidden side (0.15 tile sigma: under
    // 0.1 % at half a tile), so what is hidden stays hidden.
    private float FovFeatherSigmaTiles => Math.Clamp(_configManager.GetCVar(OpenDreamCVars.SightFeatherWidth), 0.02f, 1f);

    // One menu pick (Feathering) turns the light's and the sight's feather on and off together
    private float FovFeather => _configManager.GetCVar(OpenDreamCVars.LightFeatherOn)
        ? Math.Clamp(_configManager.GetCVar(OpenDreamCVars.SightFeather), 0f, 1f)
        : 0f;

    /// <summary>The plane draws the shading after its own pass (feathered, or after the light's fill)</summary>
    public bool FovFeathered => FovFeather > 0;

    /// <summary>Feathered shading passes since start (test probe)</summary>
    public static int FovFeatherPasses;

    private ShaderInstance? _fovMaskShader, _fovDown, _fovBlurX, _fovBlurY, _fovCombine;
    private bool _fovMask;
    private DrawingHandleWorld? _fovMaskHandle;
    private Vector2i _fovMaskSize;
    private Vector2 _fovMaskOffset;
    private Action? _fovMaskAction;

    /// <summary>The sight shading drawn on a plane's target after the plane's own pass</summary>
    public void DrawFovOn(DrawingHandleWorld handle, IRenderTexture target, Vector2i targetSize, Vector2 positionOffset,
        RendererMetaData sprite) {
        var feather = FovFeather;
        if (feather <= 0) {
            DrawEngineLightOn(handle, target, targetSize, positionOffset, sprite);
            return;
        }

        var size = target.Size;
        var tilePx = IconSize * size.X / (float)Math.Max(1, NativeSize(size).X);
        var quarter = new Vector2i(Math.Max(1, (size.X + 3) / 4), Math.Max(1, (size.Y + 3) / 4));
        var mask = _renderTargetPool.Rent(size);
        var q = _renderTargetPool.RentFiltered(quarter);
        var q2 = _renderTargetPool.RentFiltered(quarter);
        _fovDown ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillDown).InstanceUnique();
        _fovBlurX ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillBlur).InstanceUnique();
        _fovBlurY ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillBlur).InstanceUnique();
        _fovCombine ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFovFeather).InstanceUnique();

        // What is seen as white (1) to black (0); white where the shading's quad does not reach
        _fovMaskHandle = handle;
        _fovMaskSize = targetSize;
        _fovMaskOffset = positionOffset;
        _fovMask = true;
        handle.RenderInRenderTarget(mask, _fovMaskAction ??= () => DrawFov(_fovMaskHandle!, _fovMaskSize, _fovMaskOffset), Color.White);
        _fovMask = false;
        _fovMaskHandle = null;

        var sigma = MathF.Max(0.5f, FovFeatherSigmaTiles * tilePx / 4);
        _fovDown.SetParameter("taps", 4f);
        _fovDown.SetParameter("square", 0f);
        _fovDown.SetParameter("srcPixel", new Vector2(1f / size.X, 1f / size.Y));
        _fovBlurX.SetParameter("dir", new Vector2(1, 0));
        _fovBlurX.SetParameter("sigma", sigma);
        _fovBlurY.SetParameter("dir", new Vector2(0, 1));
        _fovBlurY.SetParameter("sigma", sigma);
        var qBox = new Box2(Vector2.Zero, quarter);
        var qFlip = CreateRenderTargetFlipMatrix(quarter, Vector2.Zero);
        var clear = Color.White;
        BlitInto(handle, q, _fovDown, qFlip, mask.Texture, qBox, clear);
        BlitInto(handle, q2, _fovBlurX, qFlip, q.Texture, qBox, clear);
        BlitInto(handle, q, _fovBlurY, qFlip, q2.Texture, qBox, clear);

        _fovCombine.SetParameter("featherTex", q.Texture);
        _fovCombine.SetParameter("feather", feather);
        _fovCombine.SetParameter("hiddenShow", HiddenShow);
        BlitInto(handle, target, _fovCombine, CreateRenderTargetFlipMatrix(size, Vector2.Zero), mask.Texture,
            new Box2(Vector2.Zero, size), null);

        _renderTargetPool.ReturnAtEndOfFrame(mask);
        _renderTargetPool.ReturnAtEndOfFrame(q);
        _renderTargetPool.ReturnAtEndOfFrame(q2);
        FovFeatherPasses++;
    }

    private void DrawFov(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        _fovShader ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFov).InstanceUnique();
        SetDynamicWalls(_fovShader, sides: true);
        _fovShader.SetParameter("maskOut", _fovMask ? 1f : 0f);
        _fovShader.SetParameter("hiddenShow", HiddenShow);
        _fovShader.SetParameter("softSamples", _configManager.GetCVar(OpenDreamCVars.EngineLightSoftEdge) ? 1f : 0f);
        _fovShader.SetParameter("eye", _fovEye);
        _fovShader.SetParameter("leanCount", (float)_fovLeanCount);
        _fovShader.SetParameter("nearBits", _fovNear);
        _fovShader.SetParameter("nearEye", (Vector2)_fovNearEye);
        _fovShader.SetParameter("lean01", new Vector4(_fovLean[0].X, _fovLean[0].Y, _fovLean[1].X, _fovLean[1].Y));
        _fovShader.SetParameter("lean23", new Vector4(_fovLean[2].X, _fovLean[2].Y, _fovLean[3].X, _fovLean[3].Y));
        _fovShader.SetParameter("area", new Vector4(_fovArea.Left, _fovArea.Bottom, _fovArea.Width, _fovArea.Height));
        handle.SetTransform(ToTarget(CameraPixels(positionOffset) * CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        handle.UseShader(_fovShader);
        handle.DrawTextureRect(Texture.White, Box2.FromDimensions((_fovArea.BottomLeft + positionOffset) * IconSize, _fovArea.Size * IconSize));
        handle.UseShader(null);
    }
}
