using System.Diagnostics;
using OpenDreamShared;
using OpenDreamShared.Dream;
using OpenDreamShared.Rendering;
using Robust.Client.Graphics;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Rendering;

// PERF-11 (engine lighting, option B): the light of od_set_light() sources drawn as content of one plane
// (od_light_plane), in /tg/'s look: corner sums as tg's lighting objects (TgLightField), each tile the bilinear mix
// of its corners at px / 31 (engine_light.swsl). Only the eye's grid for now.
internal sealed partial class DreamViewOverlay {
    /// <summary>Light field builds since start; sources and ms of the last build; ms of the last frame's check</summary>
    public static int EngineLightBuilds, EngineLightSources;
    public static double EngineLightBuildMs, EngineLightCheckMs;

    private readonly TgLightField _lightField = new();
    private readonly RendererMetaData _lightSprite = new();
    private OwnedTexture? _lightPosTexture, _lightNegTexture;
    private Rgba32[] _lightPos = Array.Empty<Rgba32>(), _lightNeg = Array.Empty<Rgba32>();
    private ShaderInstance? _engineLightShader;
    private bool _engineLightReady;
    private Vector2 _lightBottomLeft;

    // The inputs of the last build: when all are the same, the field is too
    private readonly record struct LightInput(Vector2i Tile, float Range, float Power, Color Color, float Height,
        Vector2 Offset, float Angle, float DirAngle);

    private readonly List<LightInput> _lightSources = new();
    private readonly List<LightInput> _lastLightSources = new();
    private sbyte _lightSeeVis;
    private byte[] _lightMask = Array.Empty<byte>(), _lastLightMask = Array.Empty<byte>();
    private bool _lightUseMask, _lastLightUseMask;
    private int _lightPlane, _lastLightPlane;
    private OwnedTexture? _lightMaskTexture;
    private Rgba32[] _lightMaskPixels = Array.Empty<Rgba32>();
    private byte[] _lightTiles = Array.Empty<byte>(), _lastLightTiles = Array.Empty<byte>();
    private Box2i _lightTileBox, _lastLightTileBox;
    private Box2i _lastLightFieldBox;
    private readonly Stopwatch _lightWatch = new();

    private bool EngineLightOn => _configManager.GetCVar(OpenDreamCVars.EngineLightOn);

    /// <summary>
    /// Works out the light of the tiles of the view (with its margin) when a source or an opacity changed. A change asks
    /// for a full draw (no held frame).
    /// </summary>
    private void UpdateEngineLight(EntityUid gridUid, MapGridComponent grid, TileRef eyeTile, MapId mapId) {
        _engineLightReady = false;
        if (!EngineLightOn || _tileInfo == null)
            return;

        _lightWatch.Restart();
        var eyeZ = _levelSystem.GetZ(gridUid);
        // The field: the tiles taken for sight (the view, its margin and pads)
        var min = eyeTile.GridIndices - _tileInfoEyeIndex;
        var fieldBox = new Box2i(min, min + new Vector2i(_tileInfo.GetLength(0), _tileInfo.GetLength(1)));

        // Sources on the eye's grid that can reach the field
        _lightSources.Clear();
        var maxRange = 0;
        var query = _entityManager.EntityQueryEnumerator<DreamLightComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var light, out var xform)) {
            if (xform.MapID != mapId || xform.GridUid != gridUid)
                continue;

            // On a movable: the movable's own tile, not its glide
            var parent = xform.ParentUid;
            var world = _spriteQuery.HasComponent(parent) && _xformQuery.TryGetComponent(parent, out var parentXform)
                ? GetLogicalWorldPosition(parent, parentXform)
                : _transformSystem.GetWorldPosition(xform);
            var tile = ViewTile(gridUid, grid, world);
            var reach = DreamLightComponent.Reach(light.Range, light.Offset);
            if (tile.X + reach < fieldBox.Left || tile.X - reach > fieldBox.Right ||
                tile.Y + reach < fieldBox.Bottom || tile.Y - reach > fieldBox.Top)
                continue;

            maxRange = Math.Max(maxRange, reach);
            _lightSources.Add(new LightInput(tile, light.Range, light.Power, light.Color, light.Height, light.Offset,
                light.Angle, light.DirAngle));
        }

        _lightSources.Sort(static (a, b) => a.Tile.X != b.Tile.X ? a.Tile.X.CompareTo(b.Tile.X) : a.Tile.Y != b.Tile.Y ? a.Tile.Y.CompareTo(b.Tile.Y) : a.Power.CompareTo(b.Power));

        // Opacity of the tiles a source can see: the field and the reach round it
        var tileBox = new Box2i(fieldBox.BottomLeft - new Vector2i(maxRange, maxRange), fieldBox.TopRight + new Vector2i(maxRange, maxRange));
        var w = tileBox.Width + 1;
        var h = tileBox.Height + 1;
        if (_lightTiles.Length != w * h)
            _lightTiles = new byte[w * h];
        for (var x = 0; x < w; x++) {
            for (var y = 0; y < h; y++) {
                var pos = new Vector2i(tileBox.Left + x, tileBox.Bottom + y);
                byte kind = 0;
                if (_mapSystem.TryGetTileRef(gridUid, grid, pos, out var tileRef) && !tileRef.Tile.IsEmpty) {
                    var look = TurfIconToDraw(pos, eyeZ, (uint)tileRef.Tile.TypeId).Appearance;
                    kind = look?.Opacity == true ? (byte)2 : (byte)1;
                }

                _lightTiles[x * h + y] = kind;
            }
        }

        // Opaque movables (seen or not: opacity blocks light either way)
        foreach (var entity in EntitiesInView) {
            if (!_spriteQuery.TryGetComponent(entity, out var sprite) || sprite.Icon.Appearance?.Opacity != true)
                continue;
            var xform = _xformQuery.GetComponent(entity);
            if (xform.GridUid != gridUid)
                continue;

            var t = ViewTile(gridUid, grid, GetLogicalWorldPosition(entity, xform)) - tileBox.BottomLeft;
            if (t.X >= 0 && t.Y >= 0 && t.X < w && t.Y < h && _lightTiles[t.X * h + t.Y] == 1)
                _lightTiles[t.X * h + t.Y] = 2;
        }

        // The tiles the light is drawn on (od_light_tile), when the level has a mask
        _entityManager.TryGetComponent<DreamLightMaskComponent>(gridUid, out var mask);
        _lightUseMask = mask is { HasMask: true };
        _lightPlane = mask is { HasPlane: true } ? mask.Plane : _configManager.GetCVar(OpenDreamCVars.EngineLightPlane);
        if (!_lightUseMask)
            mask = null;
        var fw = fieldBox.Width;
        var fh = fieldBox.Height;
        if (_lightMask.Length != fw * fh)
            _lightMask = new byte[fw * fh];
        if (mask != null) {
            for (var y = 0; y < fh; y++) {
                for (var x = 0; x < fw; x++)
                    _lightMask[y * fw + x] = mask.Lit(fieldBox.Left + x, fieldBox.Bottom + y) ? (byte)1 : (byte)0;
            }
        }

        var same = fieldBox == _lastLightFieldBox && tileBox == _lastLightTileBox && LightTextureReady() &&
                   SameSources() && _lightTiles.AsSpan().SequenceEqual(_lastLightTiles) &&
                   _lightUseMask == _lastLightUseMask && (!_lightUseMask || _lightMask.AsSpan().SequenceEqual(_lastLightMask)) &&
                   _lightPlane == _lastLightPlane;
        if (!same) {
            BuildLightField(fieldBox, tileBox, w, h);
            _lastLightUseMask = _lightUseMask;
            _lastLightPlane = _lightPlane;
            if (_lastLightMask.Length != _lightMask.Length)
                _lastLightMask = new byte[_lightMask.Length];
            _lightMask.CopyTo(_lastLightMask, 0);
            _lastLightFieldBox = fieldBox;
            _lastLightTileBox = tileBox;
            _lastLightSources.Clear();
            _lastLightSources.AddRange(_lightSources);
            if (_lastLightTiles.Length != _lightTiles.Length)
                _lastLightTiles = new byte[_lightTiles.Length];
            _lightTiles.CopyTo(_lastLightTiles, 0);
            RequestRedraw();
        }

        // The field's south-west tile, as a turf sprite is placed
        _lightBottomLeft = ToView(_mapSystem.GridTileToWorld(gridUid, grid, fieldBox.BottomLeft).Position) - Vector2.One;
        _engineLightReady = true;
        EngineLightCheckMs = _lightWatch.Elapsed.TotalMilliseconds;
    }

    private bool LightTextureReady() =>_lightPosTexture != null &&
                                         _lightPosTexture.Size == new Vector2i(_lightField.CornersX, _lightField.CornersY);

    private bool SameSources() {
        if (_lightSources.Count != _lastLightSources.Count)
            return false;
        for (var i = 0; i < _lightSources.Count; i++) {
            if (_lightSources[i] != _lastLightSources[i])
                return false;
        }

        return true;
    }

    private void BuildLightField(Box2i fieldBox, Box2i tileBox, int w, int h) {
        var start = _lightWatch.Elapsed.TotalMilliseconds;
        var tiles = _lightTiles;
        _lightField.Reset(fieldBox.Left, fieldBox.Bottom, fieldBox.Width, fieldBox.Height);
        TgLightField.TileAt tileAt = (x, y) => {
            x -= tileBox.Left;
            y -= tileBox.Bottom;
            return x < 0 || y < 0 || x >= w || y >= h ? (byte)0 : tiles[x * h + y];
        };
        foreach (var s in _lightSources) {
            _lightField.AddSource(s.Tile.X, s.Tile.Y, s.Range, s.Power, s.Color.R, s.Color.G, s.Color.B, tileAt,
                s.Height, s.Offset.X, s.Offset.Y, s.Angle, s.DirAngle);
        }

        _lightField.Finish();

        // Two textures, the light and the light taken away; rows from the north
        var cx = _lightField.CornersX;
        var cy = _lightField.CornersY;
        if (_lightPos.Length != cx * cy) {
            _lightPos = new Rgba32[cx * cy];
            _lightNeg = new Rgba32[cx * cy];
        }

        for (var j = 0; j < cy; j++) {
            var row = (cy - 1 - j) * cx;
            for (var i = 0; i < cx; i++) {
                var k = j * cx + i;
                float r = _lightField.R[k], g = _lightField.G[k], b = _lightField.B[k];
                _lightPos[row + i] = new Rgba32(Byte(r), Byte(g), Byte(b), 255);
                _lightNeg[row + i] = new Rgba32(Byte(-r), Byte(-g), Byte(-b), 255);
            }
        }

        var size = new Vector2i(cx, cy);
        if (_lightPosTexture == null || _lightPosTexture.Size != size) {
            _lightPosTexture?.Dispose();
            _lightNegTexture?.Dispose();
            var parameters = new TextureLoadParameters { Srgb = false, SampleParameters = new TextureSampleParameters { Filter = false } };
            _lightPosTexture = _clyde.CreateBlankTexture<Rgba32>(size, "Engine light", parameters);
            _lightNegTexture = _clyde.CreateBlankTexture<Rgba32>(size, "Engine light taken", parameters);
        }

        _lightPosTexture.SetSubImage<Rgba32>(Vector2i.Zero, size, _lightPos);
        _lightNegTexture!.SetSubImage<Rgba32>(Vector2i.Zero, size, _lightNeg);

        // The tile mask, rows from the north (white: drawn)
        var fw = _lightField.Width;
        var fh = _lightField.Height;
        var maskSize = new Vector2i(fw, fh);
        if (_lightMaskPixels.Length != fw * fh)
            _lightMaskPixels = new Rgba32[fw * fh];
        for (var y = 0; y < fh; y++) {
            var row = (fh - 1 - y) * fw;
            for (var x = 0; x < fw; x++) {
                var on = !_lightUseMask || _lightMask[y * fw + x] != 0;
                _lightMaskPixels[row + x] = on ? new Rgba32(255, 255, 255, 255) : new Rgba32(0, 0, 0, 255);
            }
        }

        if (_lightMaskTexture == null || _lightMaskTexture.Size != maskSize) {
            _lightMaskTexture?.Dispose();
            _lightMaskTexture = _clyde.CreateBlankTexture<Rgba32>(maskSize, "Engine light mask",
                new TextureLoadParameters { Srgb = false, SampleParameters = new TextureSampleParameters { Filter = false } });
        }

        _lightMaskTexture.SetSubImage<Rgba32>(Vector2i.Zero, maskSize, _lightMaskPixels);
        EngineLightBuilds++;
        EngineLightSources = _lightSources.Count;
        EngineLightBuildMs = _lightWatch.Elapsed.TotalMilliseconds - start;
        return;

        static byte Byte(float v) => (byte)MathF.Round(Math.Clamp(v, 0f, 1f) * 255f);
    }

    /// <summary>Puts the light into its plane's sprites, after the sprites of lower layers</summary>
    private void AddEngineLightSprite(Dictionary<int, DreamPlane> planes, Vector2i viewportSize) {
        if (!_engineLightReady || _lightSeeVis < _configManager.GetCVar(OpenDreamCVars.EngineLightInvisibility))
            return;

        var plane = GetPlane(planes, _lightPlane, viewportSize);
        var layer = _configManager.GetCVar(OpenDreamCVars.EngineLightLayer);
        _lightSprite.Reset();
        _lightSprite.EngineLight = true;
        _lightSprite.Plane = _lightPlane;
        _lightSprite.Layer = layer;
        var at = plane.Sprites.Count;
        for (var i = 0; i < plane.Sprites.Count; i++) {
            var s = plane.Sprites[i];
            if (s.IsScreen || s.GridRank > 0 || s.Layer > layer) {
                at = i;
                break;
            }
        }

        plane.Sprites.Insert(at, _lightSprite);
    }

    /// <summary>The light texture over the field's tiles, into a plane's image (DreamPlane.Draw)</summary>
    public void DrawEngineLight(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        if (_lightPosTexture == null || _lightNegTexture == null)
            return;

        _engineLightShader ??= _protoManager.Index<ShaderPrototype>("engine_light").InstanceUnique();
        var tiles = new Vector2(_lightField.Width, _lightField.Height);
        _engineLightShader.SetParameter("negTex", _lightNegTexture);
        if (_lightMaskTexture != null)
            _engineLightShader.SetParameter("maskTex", _lightMaskTexture);
        _engineLightShader.SetParameter("tiles", tiles);
        _engineLightShader.SetParameter("iconSize", (float)IconSize);
        handle.UseShader(_engineLightShader);
        handle.SetTransform(ToTarget(CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        handle.DrawTextureRect(_lightPosTexture, Box2.FromDimensions((_lightBottomLeft + positionOffset) * IconSize, tiles * IconSize));
        handle.UseShader(null);
    }
}
