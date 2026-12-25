using OpenDreamShared;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using Robust.Shared.Map;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Color = Robust.Shared.Maths.Color;

namespace OpenDreamClient.Rendering;

// opendream.light_keep: the static lights of the Cast shadows look are kept in a picture for each grid, in the grid's own
// tiles, and only tiles that come into view or whose light changed are drawn again. The view's corner is on whole pixels,
// so the eye grid's picture is copied without resampling. Another grid's is drawn turned, as one quad. Adding light
// saturates and never goes down, so it doesn't matter which lights are added first and the ones that keep changing can go
// on top. So do those that another grid's walls could shade.
internal sealed partial class DreamViewOverlay {
    private sealed class KeptLightPicture {
        public readonly KeptLightCells Cells = new();
        public readonly KeptLightSources Sources = new();
        // The windows and doors between walls change the light too
        public readonly KeptLightWalls Walls = new(), Rows = new();
        public IRenderTexture? Target;
        /// <summary>Pixels a tile</summary>
        public int Unit;
        public (MapId Map, float Soft, float LightSoft, float LampSize, bool WallFade)? Look;
        public bool[] WallTiles = Array.Empty<bool>(), RowTiles = Array.Empty<bool>();
        public (LightLayer? Layer, OwnedTexture? Occ, (Box2i, Box2i, int, int, bool, bool) Key, int Rows) WallKey;
        public LightLayer? Layer;
        public Matrix3x2 ToView;
        /// <summary>Its pixels fall on the view's</summary>
        public bool Straight;
        /// <summary>The grid's lights in its own tiles, and their indices in _lights14</summary>
        public readonly List<StaticLight> Lights = new();
        public readonly List<(EntityUid Uid, bool Animated)> Infos = new();
        public readonly List<int> Indices = new();
        public uint LastUsed;
    }

    /// <summary>Fewer lights than this on another grid aren't worth a picture</summary>
    private const int KeptLightMinimum = 6;

    private readonly Dictionary<EntityUid, KeptLightPicture> _keptLights = new();
    private readonly List<EntityUid> _keptLightsOld = new();
    private readonly List<int> _keptLightLive = new();
    private readonly List<(EntityUid Uid, bool Animated, EntityUid Grid, StaticLight Local)> _light14Infos = new();
    private readonly List<LightLayer> _keptLightLayer = new();
    private readonly List<Box2i> _keptLightBad = new();
    private readonly List<(Box2i Cells, Vector2i At)> _keptLightBadPieces = new(), _keptLightPieces = new();
    private ShaderInstance? _keptLightShader, _keptLightTurnedShader;
    private Action? _drawKeptLightBad, _drawKeptLightWhole;
    private DrawingHandleWorld? _keptLightHandle;
    private KeptLightPicture? _keptLightNow;
    private uint _keptLightFrame;

    /// <summary>Test probe counters: frames from the kept pictures, cells drawn into them, lights drawn into them and on top</summary>
    public static long KeptLightFrames, KeptLightCellsDrawn, KeptLightQuads, KeptLightLive, KeptLightTurned;
    public static readonly Dictionary<string, long> KeptLightFallback = new();

    /// <summary>Cells drawn into the pictures in the last frame (test probe)</summary>
    public static int KeptLightLastCells, KeptLightLiveNow;

    private bool KeptLightVerify => _configManager.GetCVar(OpenDreamCVars.LightKeepVerify);

    /// <summary>Why the static lights have to be drawn in full this frame, or null</summary>
    private string? KeptLightRefusal(Vector2i targetSize, Vector2 positionOffset) {
        if (!_configManager.GetCVar(OpenDreamCVars.LightKeep))
            return "off";
        if (_planeHoldReference)
            return "reference";
        if (!ShipCuts && (_cameraTurned || _drawScale != 1 || _wallLayers.Count > 1))
            return "ship cuts off";
        var corner = -positionOffset * IconSize;
        if (MathF.Abs(corner.X - MathF.Round(corner.X)) > 0.01f || MathF.Abs(corner.Y - MathF.Round(corner.Y)) > 0.01f)
            return "part of a pixel";

        var view = Box2.FromDimensions(-positionOffset, (Vector2)targetSize / IconSize);
        foreach (var light in _lights14) {
            if (light.Negative && KeptLightSources.BoxOf(light).Intersects(view))
                return "negative light";
        }

        return null;
    }

    /// <summary>Adds the static lights to the plane being drawn, most of them from the kept pictures</summary>
    /// <returns>False if they have to be drawn in full</returns>
    private bool DrawKeptLights(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        if (KeptLightRefusal(targetSize, positionOffset) is { } why) {
            KeptLightFallback[why] = KeptLightFallback.GetValueOrDefault(why) + 1;
            return false;
        }

        GatherKeptLights();
        KeptLightLastCells = 0;
        foreach (var picture in _keptLights.Values) {
            if (picture.LastUsed == _keptLightFrame)
                UpdateKeptLights(picture, handle, targetSize, positionOffset);
        }

        ComposeKeptLights(handle, targetSize, positionOffset);
        KeptLightFrames++;
        KeptLightLive += _keptLightLive.Count;
        KeptLightLiveNow = _keptLightLive.Count;
        if (KeptLightVerify)
            DrawKeptLightCheck(handle, targetSize, positionOffset);
        return true;
    }

    /// <summary>Hands the lights out to the pictures of their grids</summary>
    private void GatherKeptLights() {
        _keptLightFrame++;
        _keptLightLive.Clear();
        foreach (var picture in _keptLights.Values) {
            picture.Lights.Clear();
            picture.Infos.Clear();
            picture.Indices.Clear();
        }

        for (var i = 0; i < _lights14.Count; i++) {
            var info = _light14Infos[i];
            if (!_keptLights.TryGetValue(info.Grid, out var picture)) {
                picture = new KeptLightPicture();
                _keptLights.Add(info.Grid, picture);
            }

            if (picture.Lights.Count == 0) {
                picture.ToView = info.Grid != _currentLightEyeGrid && _otherGridFrames.TryGetValue(info.Grid, out var frame)
                    ? frame.ToView : Matrix3x2.Identity;
                picture.Layer = _lightLayers.TryGetValue(info.Grid, out var layer) && _wallLayers.Contains(layer) ? layer : null;
                picture.Straight = info.Grid == _currentLightEyeGrid && !_cameraTurned;
            }

            picture.Lights.Add(info.Local);
            picture.Infos.Add((info.Uid, info.Animated || NearOtherWalls(picture, info.Local)));
            picture.Indices.Add(i);
        }

        _keptLightsOld.Clear();
        foreach (var (grid, picture) in _keptLights) {
            var few = picture.Lights.Count < KeptLightMinimum && grid != _currentLightEyeGrid;
            if (picture.Lights.Count > 0 && !few && ScaleOf(picture.ToView) == 1) {
                picture.LastUsed = _keptLightFrame;
                continue;
            }

            _keptLightLive.AddRange(picture.Indices);
            if (_keptLightFrame - picture.LastUsed > 240)
                _keptLightsOld.Add(grid);
        }

        foreach (var grid in _keptLightsOld) {
            _keptLights.Remove(grid, out var picture);
            picture!.Target?.Dispose();
        }
    }

    /// <summary>Whether another grid's walls, or a grid above this one, reach into a light</summary>
    private bool NearOtherWalls(KeptLightPicture picture, in StaticLight local) {
        if (_wallLayers.Count < 2)
            return false;
        // The soft edges look a little past the light
        var reach = local.Range + StaticLight.Ring + ShadowSoftness + 0.1f;
        // And a big lamp is as wide as this
        var width = MathF.Max(1.7f * ShadowSoftness, MathF.Min(LampSize * local.Range, LampSizeMax));
        reach = MathF.Max(reach, (local.Origin - local.Center).Length() + width + 0.1f);
        foreach (var other in _wallLayers) {
            if (other == picture.Layer)
                continue;
            if (!Matrix3x2.Invert(other.ToView, out var fromView))
                return true;
            var middle = Vector2.Transform(local.Center, picture.ToView * fromView);
            var near = Box2.CenteredAround(middle + new Vector2(0.5f), new Vector2(2 * reach));
            var size = other.Occ!.Size;
            var low = other.TileBox.BottomLeft;
            var over = picture.Layer == null || other.Rank > picture.Layer.Rank;
            int left = Math.Max((int)MathF.Floor(near.Left) - low.X, 0), right = Math.Min((int)MathF.Floor(near.Right) - low.X, size.X - 1);
            int bottom = Math.Max((int)MathF.Floor(near.Bottom) - low.Y, 0), top = Math.Min((int)MathF.Floor(near.Top) - low.Y, size.Y - 1);
            for (var y = bottom; y <= top; y++) {
                var row = (size.Y - 1 - y) * size.X;
                for (var x = left; x <= right; x++) {
                    var tile = other.OccPixels[row + x];
                    if (tile.R == 0 && tile.G == 0 && !(over && tile.B != 0))
                        continue;
                    var past = Vector2.Max(Vector2.Abs(new Vector2(low.X + x, low.Y + y) - middle) - new Vector2(0.5f), Vector2.Zero);
                    if (past.LengthSquared() < reach * reach)
                        return true;
                }
            }
        }

        return false;
    }

    private void UpdateKeptLights(KeptLightPicture picture, DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        Box2i area;
        Vector2i size;
        var unit = IconSize;
        if (picture.Straight) {
            var corner = KeptLightCorner(positionOffset);
            area = new Box2i(FloorDiv(corner.X), FloorDiv(corner.Y),
                FloorDiv(corner.X + targetSize.X - 1) + 1, FloorDiv(corner.Y + targetSize.Y - 1) + 1);
            // One more than the view needs, as it's on part of a tile while gliding
            size = new Vector2i((targetSize.X + IconSize - 1) / IconSize + 1, (targetSize.Y + IconSize - 1) / IconSize + 1);
            unit *= _drawScale;
        } else {
            // Any turn of the view fits, so the size stays the same in a turn
            var view = Box2.FromDimensions(-positionOffset, (Vector2)targetSize / IconSize);
            var side = (int)MathF.Ceiling(view.Size.Length()) + 2;
            size = new Vector2i(side, side);
            Matrix3x2.Invert(picture.ToView * _camera, out var fromDrawn);
            var middle = Vector2.Transform(view.Center, fromDrawn);
            area = Box2i.FromDimensions(new Vector2i((int)MathF.Floor(middle.X - side / 2f + 0.5f), (int)MathF.Floor(middle.Y - side / 2f + 0.5f)), size);
        }

        if (picture.Target == null || picture.Cells.Size != size || picture.Unit != unit) {
            picture.Target?.Dispose();
            picture.Target = _clyde.CreateRenderTarget(size * unit, new(RenderTargetColorFormat.Rgba8), name: "Kept light");
            picture.Unit = unit;
            picture.Cells.Reset(size);
        }

        picture.Cells.Move(area);
        var look = (_currentLightEyeMap, _configManager.GetCVar(OpenDreamCVars.EngineLightSoftEdge) ? 1f : 0f, ShadowSoftness, LampSize, WallFade);
        if (picture.Look != look) {
            picture.Look = look;
            picture.Cells.DropAll();
        }

        picture.Sources.Update(picture.Lights, picture.Infos, _gameTiming.RealTime.TotalSeconds, picture.Cells);
        foreach (var i in picture.Sources.Live)
            _keptLightLive.Add(picture.Indices[i]);
        UpdateKeptLightWalls(picture);
        picture.Cells.TakeBad(_keptLightBad);
        if (_keptLightBad.Count == 0)
            return;

        _keptLightBadPieces.Clear();
        foreach (var bad in _keptLightBad) {
            picture.Cells.Split(bad, _keptLightBadPieces);
            KeptLightLastCells += bad.Width * bad.Height;
            KeptLightCellsDrawn += bad.Width * bad.Height;
        }

        _keptLightHandle = handle;
        _keptLightNow = picture;
        handle.RenderInRenderTarget(picture.Target, _drawKeptLightBad ??= DrawKeptLightBad, null);
        _keptLightHandle = null;
        return;

        int FloorDiv(int v) => (v - KeptLightCells.Wrap(v, IconSize)) / IconSize;
    }

    private Vector2i KeptLightCorner(Vector2 positionOffset) =>
        new((int)MathF.Round(-positionOffset.X * IconSize), (int)MathF.Round(-positionOffset.Y * IconSize));

    /// <summary>Compares the walls the shader reads (the uploaded texture's pixels) when they were uploaded again</summary>
    private static void UpdateKeptLightWalls(KeptLightPicture picture) {
        var layer = picture.Layer;
        var key = (layer, layer?.Occ, layer?.MaskKey ?? default, layer?.RowVersion ?? 0);
        if (key == picture.WallKey)
            return;

        picture.WallKey = key;
        if (layer == null) {
            picture.Walls.Update(picture.WallTiles, default, picture.Lights, picture.Cells);
            picture.Rows.Update(picture.RowTiles, default, picture.Lights, picture.Cells);
            return;
        }

        var size = layer.Occ!.Size;
        if (picture.WallTiles.Length < size.X * size.Y) {
            picture.WallTiles = new bool[size.X * size.Y];
            picture.RowTiles = new bool[size.X * size.Y];
        }

        for (var y = 0; y < size.Y; y++) {
            var row = (size.Y - 1 - y) * size.X; // from the north
            for (var x = 0; x < size.X; x++) {
                picture.WallTiles[y * size.X + x] = layer.OccPixels[row + x].R > 127;
                picture.RowTiles[y * size.X + x] = layer.OccPixels[row + x].G > 127;
            }
        }

        var tiles = Box2i.FromDimensions(layer.TileBox.BottomLeft, size);
        picture.Walls.Update(picture.WallTiles, tiles, picture.Lights, picture.Cells);
        picture.Rows.Update(picture.RowTiles, tiles, picture.Lights, picture.Cells);
    }

    private void DrawKeptLightBad() {
        var handle = _keptLightHandle!;
        var picture = _keptLightNow!;
        var unit = picture.Unit;
        handle.SetTransform(CreateRenderTargetFlipMatrix(picture.Target!.Size, Vector2.Zero));
        handle.UseShader(null);
        foreach (var (cells, at) in _keptLightBadPieces)
            handle.DrawRect(Box2.FromDimensions(at * unit, cells.Size * unit), Color.Black);

        _keptLightLayer.Clear();
        if (picture.Layer != null)
            _keptLightLayer.Add(picture.Layer);
        foreach (var i in picture.Sources.Kept) {
            var light = picture.Lights[i];
            var extent = light.Range + StaticLight.Ring;
            var quad = Box2.FromDimensions((light.Center - new Vector2(extent)) * unit, new Vector2(2 * extent * unit));
            ShaderInstance? shader = null;
            foreach (var (cells, at) in _keptLightBadPieces) {
                var piece = new Box2(cells.Left * unit, cells.Bottom * unit, cells.Right * unit, cells.Top * unit);
                var part = piece.Intersect(quad);
                if (part.Width <= 0 || part.Height <= 0)
                    continue;

                if (shader == null) {
                    shader = NextLight14Shader(false);
                    SetLight14(shader, light, _keptLightLayer, unit);
                    handle.UseShader(shader);
                }

                var from = (part.BottomLeft - quad.BottomLeft) / quad.Size;
                var to = (part.TopRight - quad.BottomLeft) / quad.Size;
                handle.DrawTextureRectRegion(Texture.White, part.Translated((Vector2)(at * unit) - piece.BottomLeft), null,
                    new UIBox2(from.X, 1 - to.Y, to.X, 1 - from.Y));
                KeptLightQuads++;
            }
        }

        handle.UseShader(null);
    }

    /// <summary>Copies the view's part of the kept pictures and adds the lights that aren't in them</summary>
    private void ComposeKeptLights(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        _keptLightShader ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineLightKept).InstanceUnique();
        foreach (var picture in _keptLights.Values) {
            if (picture.LastUsed != _keptLightFrame || picture.Sources.Kept.Count == 0)
                continue;
            if (picture.Straight)
                DrawKeptLightStraight(picture, handle, targetSize, positionOffset);
            else
                DrawKeptLightTurned(picture, handle, targetSize, positionOffset);
        }

        if (_drawScale > 1 && ShipCuts && _keptLightLive.Count >= KeptLightMinimum) {
            DrawLiveLightsSmall(handle, targetSize, positionOffset);
            return;
        }

        SetLight14Transform(handle, targetSize, positionOffset);
        foreach (var i in _keptLightLive)
            DrawLight14(handle, _lights14[i], positionOffset);
        handle.UseShader(null);
    }

    private Action? _drawLiveLights;
    private Vector2i _liveLightsSize;
    private Vector2 _liveLightsOffset;

    /// <summary>
    /// The lights that aren't in a picture, at the map's own size and then enlarged. Hundreds of them on a map drawn at
    /// twice its size were most of the GPU's work.
    /// </summary>
    private void DrawLiveLightsSmall(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        var small = _renderTargetPool.RentFiltered(targetSize);
        _renderTargetPool.ReturnAtEndOfFrame(small);
        _keptLightHandle = handle;
        _liveLightsSize = targetSize;
        _liveLightsOffset = positionOffset;
        var scale = BeginNative();
        handle.RenderInRenderTarget(small, _drawLiveLights ??= DrawLiveLights, Color.Black);
        _drawScale = scale;
        _keptLightHandle = null;

        handle.SetTransform(ToTarget(CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        handle.UseShader(_keptLightShader);
        handle.DrawTextureRect(small.Texture, new Box2(Vector2.Zero, targetSize));
        handle.UseShader(null);
    }

    private void DrawLiveLights() {
        var handle = _keptLightHandle!;
        SetLight14Transform(handle, _liveLightsSize, _liveLightsOffset);
        foreach (var i in _keptLightLive)
            DrawLight14(handle, _lights14[i], _liveLightsOffset);
        handle.UseShader(null);
    }

    private void DrawKeptLightStraight(KeptLightPicture picture, DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        var corner = KeptLightCorner(positionOffset) * _drawScale;
        var pixels = targetSize * _drawScale;
        handle.SetTransform(CreateRenderTargetFlipMatrix(pixels, Vector2.Zero));
        handle.UseShader(_keptLightShader);
        DrawKeptLightPieces(picture, handle, Box2.FromDimensions(corner, pixels), corner);
    }

    private void DrawKeptLightPieces(KeptLightPicture picture, DrawingHandleWorld handle, Box2 view, Vector2i corner) {
        var unit = picture.Unit;
        var size = picture.Target!.Size;
        _keptLightPieces.Clear();
        picture.Cells.Split(picture.Cells.Area, _keptLightPieces);
        foreach (var (cells, at) in _keptLightPieces) {
            var piece = new Box2(cells.Left * unit, cells.Bottom * unit, cells.Right * unit, cells.Top * unit);
            var part = piece.Intersect(view);
            if (part.Width <= 0 || part.Height <= 0)
                continue;
            var from = part.BottomLeft - piece.BottomLeft + at * unit;
            handle.DrawTextureRectRegion(picture.Target.Texture, part.Translated(-(Vector2)corner), null,
                new UIBox2(from.X, size.Y - from.Y - part.Height, from.X + part.Width, size.Y - from.Y));
        }
    }

    /// <summary>Another grid's picture: put back in one piece first, or the seams would show where it wraps round</summary>
    private void DrawKeptLightTurned(KeptLightPicture picture, DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        var whole = _renderTargetPool.RentFiltered(picture.Target!.Size);
        _renderTargetPool.ReturnAtEndOfFrame(whole);
        _keptLightHandle = handle;
        _keptLightNow = picture;
        handle.RenderInRenderTarget(whole, _drawKeptLightWhole ??= DrawKeptLightWhole, Color.Black);
        _keptLightHandle = null;

        if (_keptLightTurnedShader == null) {
            _keptLightTurnedShader = _protoManager.Index<ShaderPrototype>(OdShaderId.EngineLightKept).InstanceUnique();
            _keptLightTurnedShader.SetParameter("freeVertex", true);
        }

        var area = picture.Cells.Area;
        handle.SetTransform(ToTarget(GridPixelMatrix(picture.ToView * _camera, positionOffset, IconSize) *
                                     CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        handle.UseShader(_keptLightTurnedShader);
        handle.DrawTextureRect(whole.Texture, Box2.FromDimensions((area.BottomLeft + positionOffset) * IconSize, (Vector2)area.Size * IconSize));
        KeptLightTurned++;
    }

    private void DrawKeptLightWhole() {
        var handle = _keptLightHandle!;
        var picture = _keptLightNow!;
        var corner = picture.Cells.Area.BottomLeft * picture.Unit;
        handle.SetTransform(CreateRenderTargetFlipMatrix(picture.Target!.Size, Vector2.Zero));
        handle.UseShader(_keptLightShader);
        DrawKeptLightPieces(picture, handle, Box2.FromDimensions(corner, picture.Target.Size), corner);
        handle.UseShader(null);
    }

    // opendream.light_keep_verify: draw the lights from the kept picture and in full on black, and compare the two

    private IRenderTexture? _keptLightCheckA, _keptLightCheckB;
    private bool _keptLightChecked;

    public static long KeptLightVerified, KeptLightDiffer, KeptLightOff1, KeptLightOff16, KeptLightPixels;
    public static int KeptLightWorst;
    public static string? KeptLightLastDiffer;

    /// <summary>Test probe: write the worst frame's two pictures and their difference on the next compare</summary>
    public static Action<Image<Rgba32>, Image<Rgba32>>? KeptLightDump;

    private void DrawKeptLightCheck(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        var pixels = targetSize * _drawScale;
        if (_keptLightCheckA == null || _keptLightCheckA.Size != pixels) {
            _keptLightCheckA?.Dispose();
            _keptLightCheckB?.Dispose();
            _keptLightCheckA = _clyde.CreateRenderTarget(pixels, new(RenderTargetColorFormat.Rgba8), name: "Kept light check A");
            _keptLightCheckB = _clyde.CreateRenderTarget(pixels, new(RenderTargetColorFormat.Rgba8), name: "Kept light check B");
        }

        handle.RenderInRenderTarget(_keptLightCheckA, () => ComposeKeptLights(handle, targetSize, positionOffset), Color.Black);
        handle.RenderInRenderTarget(_keptLightCheckB!, () => DrawAllLights14(handle, targetSize, positionOffset), Color.Black);
        _keptLightChecked = true;
    }

    /// <summary>After the planes are drawn: read the two pictures back</summary>
    private void ReadKeptLightCheck() {
        if (!_keptLightChecked)
            return;

        _keptLightChecked = false;
        // The two can come back in either order
        Image<Rgba32>? kept = null, full = null;
        var cells = KeptLightLastCells;
        var live = _keptLightLive.Count;
        _keptLightCheckA!.CopyPixelsToMemory<Rgba32>(image => {
            kept = image;
            Compare();
        });
        _keptLightCheckB!.CopyPixelsToMemory<Rgba32>(image => {
            full = image;
            Compare();
        });
        return;

        void Compare() {
            if (kept == null || full == null)
                return;
            CompareKeptLight(kept, full, cells, live);
            kept.Dispose();
            full.Dispose();
        }
    }

    private void CompareKeptLight(Image<Rgba32> kept, Image<Rgba32> full, int cells, int live) {
        KeptLightVerified++;
        if (kept.Width != full.Width || kept.Height != full.Height)
            return;

        var a = kept.GetPixelSpan();
        var b = full.GetPixelSpan();
        int worst = 0, at = 0;
        long off = 0, over = 0;
        for (var i = 0; i < a.Length; i++) {
            if (a[i] == b[i])
                continue;
            var d = Math.Max(Math.Abs(a[i].R - b[i].R), Math.Max(Math.Abs(a[i].G - b[i].G), Math.Abs(a[i].B - b[i].B)));
            off++;
            if (d > 1)
                over++;
            if (d > 16)
                KeptLightOff16++;
            if (d <= worst)
                continue;
            worst = d;
            at = i;
        }

        KeptLightPixels += a.Length;
        KeptLightOff1 += off;
        KeptLightWorst = Math.Max(KeptLightWorst, worst);
        if (worst <= 1)
            return;

        KeptLightDiffer++;
        KeptLightLastDiffer = $"{over} px over 1 (worst {worst}) at {at % kept.Width},{at / kept.Width}: {a[at]} kept, {b[at]} full, " +
                              $"{cells} cells drawn in that frame, {live} live lights";
        if (KeptLightDiffer <= 10)
            _sawmill.Warning($"KEPTLIGHT DIFFER {KeptLightLastDiffer}");
        KeptLightDump?.Invoke(kept, full);
        KeptLightDump = null;
    }
}
