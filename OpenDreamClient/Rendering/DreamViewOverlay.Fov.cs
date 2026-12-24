using OpenDreamShared;
using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using Robust.Client.Graphics;
using Robust.Shared.Map;

namespace OpenDreamClient.Rendering;

// PERF-11 B, the SS14 vision mode (opendream.sight_rays): black where lines from the eye, where it is drawn now, do not
// reach past the walls of every grid, each in its own frame as drawn now, soft over a part of a tile (engine_fov.swsl).
// Turfs are drawn whether they're seen or not, on every level, so the shading alone hides them. Movables are left out
// where nothing of them can be seen. Drawn on top of the plane that the light is multiplied into, over everything that
// is lit there or glows (with no light plane, none).
internal sealed partial class DreamViewOverlay {
    private readonly RendererMetaData _fovSprite = new();
    /// <summary>Fades out the level's od_sight_plane where the eye can't see</summary>
    private readonly RendererMetaData _fovFadeSprite = new();
    private bool _fovFades;

    /// <summary>Enables the shading on od_sight_plane planes (test probe "sightplane")</summary>
    public static bool FadeSightPlane = true;
    public static int FovMasks, FovFades;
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
        if (HoldWalkOn && !HoldWalkBreak)
            local = WholePixels(local);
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
        // SEE_TURFS (ghosts, x-ray, mesons) shows every turf. Movables stay hidden by tile unless their flag is set.
        if ((_viewSight & SightFlags.SeeTurfs) != 0)
            return;

        _fovEye = _drawnEyePoint;
        _probeFovEye = _fovEye;
        _probeFovTile = eyeTile.GridIndices;
        var low = eyeTile.GridIndices - _tileInfoEyeIndex;
        _fovArea = Box2.FromDimensions(new Vector2(low.X - 0.5f, low.Y - 0.5f), new Vector2(_tileInfo.GetLength(0), _tileInfo.GetLength(1)));
        // The lean points and near tiles of the tiles' eye (RaySight.SetEyePoint), so the shading and the tiles drawn agree
        _fovLeanWeight = _fovNearWeight = Vector4.Zero;
        if (_raySightReady && _tileInfoRays && _rayPart) {
            for (var i = 0; i < _raySight.LeanCount; i++) {
                var (x, y, weight) = _raySight.LeanPoints[i];
                _fovLean[i] = new Vector2((float)x, (float)y);
                _fovLeanWeight[i] = (float)weight;
            }

            for (var i = 0; i < _raySight.EyeTileCount; i++) {
                var (x, y, weight) = _raySight.EyeTiles[i];
                _fovNear[i] = new Vector4(_nearByondBits[i] & 0x7FFF, _nearByondBits[i] >> 15, x, y);
                _fovNearWeight[i] = (float)weight;
            }
        }

        _fovReady = true;
    }

    private readonly Vector4[] _fovNear = new Vector4[4];
    private readonly Vector2[] _fovLean = new Vector2[4];
    private Vector4 _fovLeanWeight, _fovNearWeight;

    /// <summary>The eye level's own light plane (tg: each level of a stack has its plane offset); 0: none</summary>
    private int FovPlane(EntityUid eyeGrid) {
        _entityManager.TryGetComponent<DreamLightMaskComponent>(eyeGrid, out var levelMask);
        return levelMask is { HasPlane: true } ? levelMask.Plane : _configManager.GetCVar(OpenDreamCVars.EngineLightPlane);
    }

    // What's hidden keeps this share of the lit picture, so the map shows dim, never brighter than the seen part
    private float HiddenShow => _configManager.GetCVar(OpenDreamCVars.SightHiddenOn)
        ? Math.Clamp(_configManager.GetCVar(OpenDreamCVars.SightHiddenShow), 0f, 1f)
        : 0f;

    /// <summary>The eye level's light plane while the shading hides what isn't seen, else 0</summary>
    private int _shadeLight;
    private float _hiddenShowLast;

    /// <summary>What's collected now is on a hidden tile: only turfs, without what the shading can't cover</summary>
    private bool _hiddenTile;
    /// <summary>The hidden tile is next to a seen one, so parts of what's on the levels below it may be in sight</summary>
    private bool _hiddenEdge;

    /// <summary>Hidden turfs drawn in the last frame (test probe)</summary>
    public static int DimTurfs;

    private void StartShading(EntityUid eyeGrid, bool mainMap, SightFlags sight) {
        DimTurfs = 0;
        _shadeLight = 0;
        if (!mainMap)
            return;
        // Nothing hides what is drawn until there are walls to cast from
        if (_tileInfoRays && _rayPart && _wallLayers.Count > 0 && (sight & SightFlags.SeeTurfs) == 0)
            _shadeLight = FovPlane(eyeGrid);
        if (HiddenShow != _hiddenShowLast) {
            _hiddenShowLast = HiddenShow;
            RequestRedraw();
        }
    }

    private void StartHidden(bool edge) {
        _hiddenTile = true;
        _hiddenEdge = edge;
    }

    private void EndHidden() => _hiddenTile = _hiddenEdge = false;

    /// <summary>What's on the levels below a hidden tile is left out, only their turfs are drawn</summary>
    private bool HidesContents => _hiddenTile && !_hiddenEdge;

    /// <summary>Keeps only what the shading covers, and nothing that takes a click</summary>
    private void FinishHidden(List<RendererMetaData> sprites, int first) {
        for (var i = sprites.Count - 1; i >= first; i--) {
            var sprite = sprites[i];
            if (!ShadeCovers(sprite.Plane)) {
                sprites.RemoveAt(i);
                continue;
            }

            sprite.MouseOpacity = MouseOpacity.Transparent;
        }
    }

    /// <summary>Which neighbours of a hidden tile are clear and seen, one bit each</summary>
    private static int SeenRound(ViewAlgorithm.Tile?[,] tiles, int x, int y) {
        var bits = 0;
        for (var i = 0; i < 9; i++) {
            int nx = x + i % 3 - 1, ny = y + i / 3 - 1;
            if (i != 4 && nx >= 0 && ny >= 0 && nx < tiles.GetLength(0) && ny < tiles.GetLength(1) &&
                tiles[nx, ny] is { NoTile: false, Opaque: false, IsVisible: true })
                bits |= 1 << (i < 4 ? i : i - 1);
        }

        return bits;
    }

    /// <summary>How much of a tile a sprite must reach into to count, in tiles</summary>
    private const float SeenReach = 0.1f;

    /// <summary>
    /// Whether a sprite's box reaches from its hidden tile onto a clear one that's seen, like a big tree or a mob that
    /// walks out from behind a wall. Not onto a wall, or we'd see lamps on the other side of it.
    /// </summary>
    private bool ReachesSeen(in Box2 box) {
        if (_shadeLight == 0 || !_viewIsWorld || _tileInfo == null)
            return false;
        var low = _preEyeTile.GridIndices - _tileInfoEyeIndex;
        var (left, bottom, right, top) = TilesUnder(box);
        for (var x = Math.Max(left - low.X, 0); x <= Math.Min(right - low.X, _tileInfo.GetLength(0) - 1); x++) {
            for (var y = Math.Max(bottom - low.Y, 0); y <= Math.Min(top - low.Y, _tileInfo.GetLength(1) - 1); y++) {
                if (_tileInfo[x, y] is { NoTile: false, Opaque: false, IsVisible: true })
                    return true;
            }
        }

        return false;
    }

    private static (int Left, int Bottom, int Right, int Top) TilesUnder(in Box2 box) =>
        ((int)MathF.Floor(box.Left + SeenReach + 0.5f), (int)MathF.Floor(box.Bottom + SeenReach + 0.5f),
            (int)MathF.Floor(box.Right - SeenReach + 0.5f), (int)MathF.Floor(box.Top - SeenReach + 0.5f));

    /// <summary>A movable that only shows a turf of another level, like /tg/'s holders under the floor beside a hole</summary>
    private static bool OnlyShowsLevel(DreamIcon icon) =>
        icon.Appearance is { Icon: null, VisContents.Length: > 0 } look && icon.Overlays.Count == 0 &&
        icon.Underlays.Count == 0 && VisTurfRef.TryDecode(look.VisContents[0], out _, out _, out _);

    // The plane the light ends up multiplied into, and every plane that is drawn into it. Taken from the last drawn
    // frame, as the relays aren't known while the sprites are collected.
    private readonly HashSet<int> _shadeCovers = new(), _shadeCoversNow = new();
    private readonly List<(int From, int To, bool Multiply)> _planeRelays = new();
    private readonly Queue<int> _planeQueue = new();
    /// <summary>Steps when other planes are covered</summary>
    private int _shadeCoversVersion;

    private bool ShadeCovers(int plane) => _shadeCovers.Count > 0 ? _shadeCovers.Contains(plane) : plane <= _shadeLight;

    /// <summary>The plane that the light plane's relays get multiplied into, or the light plane if it has none</summary>
    private int FindShadePlane(Dictionary<int, DreamPlane> planes, int light) {
        _planeRelays.Clear();
        foreach (var (index, plane) in planes) {
            foreach (var sprite in plane.Sprites) {
                if (sprite.IsScreen && sprite.HasRenderSource &&
                    _renderTargetPlanes.TryGetValue(sprite.RenderSource!, out var from) && from.Index != index)
                    _planeRelays.Add((from.Index, index, sprite.BlendMode == BlendMode.Multiply));
            }
        }

        var found = light;
        _shadeCoversNow.Clear();
        _planeQueue.Clear();
        _planeQueue.Enqueue(light);
        while (found == light && _shadeCoversNow.Count < 32 && _planeQueue.TryDequeue(out var at)) {
            if (!_shadeCoversNow.Add(at))
                continue;
            foreach (var (from, to, multiply) in _planeRelays) {
                if (from != at)
                    continue;
                if (multiply) {
                    found = to;
                    break;
                }

                _planeQueue.Enqueue(to);
            }
        }

        _shadeCoversNow.Clear();
        if (found != light) {
            _shadeCoversNow.Add(found);
            for (var more = true; more;) {
                more = false;
                foreach (var (from, to, _) in _planeRelays)
                    more |= _shadeCoversNow.Contains(to) && _shadeCoversNow.Add(from);
            }
        }

        if (!_shadeCoversNow.SetEquals(_shadeCovers)) {
            _shadeCovers.Clear();
            _shadeCovers.UnionWith(_shadeCoversNow);
            _shadeCoversVersion++;
            RequestRedraw();
        }

        return found;
    }

    private void AddFovSprite(Dictionary<int, DreamPlane> planes, Vector2i viewportSize) {
        FovDrawn = false;
        _fovFades = false;
        _fovMaskDrawn = null;
        var planeIndex = FovPlane(_currentLightEyeGrid);
        if (!_fovReady || planeIndex == 0)
            return;

        var light = planeIndex;
        planeIndex = FindShadePlane(planes, light);
        var plane = GetPlane(planes, planeIndex, viewportSize);
        var sprite = _fovSprite;
        sprite.Reset();
        sprite.EngineLight = true;
        sprite.Plane = planeIndex;
        sprite.GridRank = int.MaxValue;
        sprite.Layer = float.MaxValue;
        // The other plane is made of relays, the shading goes over all of them
        var at = plane.Sprites.Count;
        for (var i = 0; planeIndex == light && i < plane.Sprites.Count; i++) {
            if (plane.Sprites[i].IsScreen) {
                at = i;
                break;
            }
        }

        plane.Sprites.Insert(at, sprite);
        FovDrawn = true;

        _entityManager.TryGetComponent<DreamLightMaskComponent>(_currentLightEyeGrid, out var levelMask);
        if (!FadeSightPlane || levelMask is not { HasSightPlane: true } || levelMask.SightPlane == planeIndex ||
            (planeIndex != light && ShadeCovers(levelMask.SightPlane)) ||
            !planes.TryGetValue(levelMask.SightPlane, out var faded) || faded.Sprites.Count == 0)
            return;
        _fovFades = true;
        _fovFadeSprite.Reset();
        _fovFadeSprite.EngineLight = true;
        _fovFadeSprite.Plane = levelMask.SightPlane;
        _fovFadeSprite.GridRank = int.MaxValue;
        _fovFadeSprite.Layer = float.MaxValue;
        faded.Sprites.Add(_fovFadeSprite);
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

    /// <summary>Whether the shading has to be drawn after the plane's own pass</summary>
    public bool FovFeathered => FovFeather > 0 || _fovFades;

    /// <summary>Feathered shading passes since start (test probe)</summary>
    public static int FovFeatherPasses;

    private ShaderInstance? _fovDown, _fovBlurX, _fovBlurY, _fovCombine, _fovFade, _fovCopy;
    private bool _fovMask;
    private DrawingHandleWorld? _fovMaskHandle;
    private Vector2i _fovMaskSize;
    private Vector2 _fovMaskOffset;
    private Action? _fovMaskAction;

    // This frame's sight mask and its blurred copy, shared between both planes
    private IRenderTexture? _fovMaskDrawn, _fovMaskSoft;
    private Vector2 _fovMaskDrawnOffset;

    /// <summary>The sight shading drawn on a plane's target after the plane's own pass</summary>
    public void DrawFovOn(DrawingHandleWorld handle, IRenderTexture target, Vector2i targetSize, Vector2 positionOffset,
        RendererMetaData sprite) {
        if (!FovFeathered) {
            DrawEngineLightOn(handle, target, targetSize, positionOffset, sprite);
            return;
        }

        if (_fovMaskDrawn == null)
            DrawFovMask(handle, target.Size, targetSize, positionOffset);

        // The mask may have been drawn for another plane with a different margin
        var size = target.Size;
        var maskSize = NativeSize(_fovMaskDrawn!.Size);
        var shift = (_fovMaskDrawnOffset - positionOffset) * IconSize;
        var place = new Vector4(targetSize.X / (float)maskSize.X, targetSize.Y / (float)maskSize.Y,
            shift.X / maskSize.X, shift.Y / maskSize.Y);
        var fade = sprite == _fovFadeSprite;
        var shader = fade
            ? _fovFade ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFovFade).InstanceUnique()
            : _fovCombine ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFovFeather).InstanceUnique();
        shader.SetParameter("maskPlace", place);
        shader.SetParameter("featherTex", _fovMaskSoft!.Texture);
        shader.SetParameter("feather", FovFeather);
        shader.SetParameter("hiddenShow", HiddenShow);
        var flip = CreateRenderTargetFlipMatrix(size, Vector2.Zero);
        var box = new Box2(Vector2.Zero, size);
        if (!fade) {
            BlitInto(handle, target, shader, flip, _fovMaskDrawn.Texture, box, null);
            return;
        }

        // No blend mode reduces alpha, so copy the plane and draw it back times the mask
        _fovCopy ??= _protoManager.Index<ShaderPrototype>(OdShaderId.ClearBlack).InstanceUnique();
        var image = _renderTargetPool.Rent(size);
        BlitInto(handle, image, _fovCopy, flip, target.Texture, box, null);
        shader.SetParameter("maskTex", _fovMaskDrawn.Texture);
        BlitInto(handle, target, shader, flip, image.Texture, box, null);
        _renderTargetPool.ReturnAtEndOfFrame(image);
        FovFades++;
    }

    /// <summary>Draws what the eye can see in white and the rest in black, plus a blurred copy when feathering</summary>
    private void DrawFovMask(DrawingHandleWorld handle, Vector2i size, Vector2i targetSize, Vector2 positionOffset) {
        var mask = _renderTargetPool.Rent(size);
        _renderTargetPool.ReturnAtEndOfFrame(mask);
        _fovMaskHandle = handle;
        _fovMaskSize = targetSize;
        _fovMaskOffset = positionOffset;
        _fovMask = true;
        handle.RenderInRenderTarget(mask, _fovMaskAction ??= () => DrawFov(_fovMaskHandle!, _fovMaskSize, _fovMaskOffset), Color.White);
        _fovMask = false;
        _fovMaskHandle = null;
        _fovMaskDrawn = _fovMaskSoft = mask;
        _fovMaskDrawnOffset = positionOffset;
        FovMasks++;
        if (FovFeather <= 0)
            return;

        var tilePx = IconSize * size.X / (float)Math.Max(1, targetSize.X);
        var quarter = new Vector2i(Math.Max(1, (size.X + 3) / 4), Math.Max(1, (size.Y + 3) / 4));
        var q = _renderTargetPool.RentFiltered(quarter);
        var q2 = _renderTargetPool.RentFiltered(quarter);
        _renderTargetPool.ReturnAtEndOfFrame(q);
        _renderTargetPool.ReturnAtEndOfFrame(q2);
        _fovDown ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillDown).InstanceUnique();
        _fovBlurX ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillBlur).InstanceUnique();
        _fovBlurY ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillBlur).InstanceUnique();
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
        _fovMaskSoft = q;
        FovFeatherPasses++;
    }

    /// <summary>The walls that hide something, as in RayTileVisibility: not those of a ship up from the ground</summary>
    private readonly List<LightLayer> _fovWalls = new();

    private void DrawFov(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        _fovShader ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFov).InstanceUnique();
        _fovWalls.Clear();
        foreach (var (uid, layer) in _lightLayers) {
            if (_wallLayers.Contains(layer) && (uid == _currentLightEyeGrid || !IsOffGround(uid)))
                _fovWalls.Add(layer);
        }

        SetDynamicWalls(_fovShader, _fovWalls, sides: true);
        _fovShader.SetParameter("maskOut", _fovMask ? 1f : 0f);
        _fovShader.SetParameter("hiddenShow", HiddenShow);
        _fovShader.SetParameter("softSamples", _configManager.GetCVar(OpenDreamCVars.EngineLightSoftEdge) ? 1f : 0f);
        _fovShader.SetParameter("eye", _fovEye);
        _fovShader.SetParameter("leanWeight", _fovLeanWeight);
        _fovShader.SetParameter("nearWeight", _fovNearWeight);
        _fovShader.SetParameter("near0", _fovNear[0]);
        _fovShader.SetParameter("near1", _fovNear[1]);
        _fovShader.SetParameter("near2", _fovNear[2]);
        _fovShader.SetParameter("near3", _fovNear[3]);
        _fovShader.SetParameter("lean01", new Vector4(_fovLean[0].X, _fovLean[0].Y, _fovLean[1].X, _fovLean[1].Y));
        _fovShader.SetParameter("lean23", new Vector4(_fovLean[2].X, _fovLean[2].Y, _fovLean[3].X, _fovLean[3].Y));
        _fovShader.SetParameter("area", new Vector4(_fovArea.Left, _fovArea.Bottom, _fovArea.Width, _fovArea.Height));
        handle.SetTransform(ToTarget(CameraPixels(positionOffset) * CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        handle.UseShader(_fovShader);
        handle.DrawTextureRect(Texture.White, Box2.FromDimensions((_fovArea.BottomLeft + positionOffset) * IconSize, _fovArea.Size * IconSize));
        handle.UseShader(null);
    }
}
