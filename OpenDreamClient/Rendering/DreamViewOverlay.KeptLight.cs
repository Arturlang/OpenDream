using OpenDreamShared;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using Robust.Shared.Map;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Color = Robust.Shared.Maths.Color;

namespace OpenDreamClient.Rendering;

// opendream.light_keep: the static lights of the Cast shadows look are kept in a picture in the eye grid's coordinates,
// and only tiles that come into view or whose light changed are drawn again. The view's corner is on whole pixels, so
// the picture is copied without resampling. Adding light saturates and never goes down, so it doesn't matter which
// lights are added first and the ones that keep changing can go on top.
internal sealed partial class DreamViewOverlay {
    private readonly KeptLightCells _keptLight = new();
    private readonly KeptLightSources _keptLightSources = new();
    // The windows and doors between walls change the light too
    private readonly KeptLightWalls _keptLightWalls = new(), _keptLightRows = new();
    private readonly List<(EntityUid Uid, bool Animated)> _light14Infos = new();
    private readonly List<Box2i> _keptLightBad = new();
    private readonly List<(Box2i Cells, Vector2i At)> _keptLightBadPieces = new(), _keptLightPieces = new();
    private IRenderTexture? _keptLightTarget;
    private ShaderInstance? _keptLightShader;
    private Action? _drawKeptLightBad;
    private DrawingHandleWorld? _keptLightHandle;
    private (EntityUid Grid, MapId Map, int IconSize, float Soft, float LightSoft, float LampSize, bool WallFade)? _keptLightLook;
    private bool[] _keptLightWallTiles = Array.Empty<bool>(), _keptLightRowTiles = Array.Empty<bool>();
    private (LightLayer? Layer, OwnedTexture? Occ, (Box2i, Box2i, int, int, bool, bool) Key, int Rows) _keptLightWallKey;

    /// <summary>Test probe counters: frames from the kept picture, cells drawn into it, lights drawn into it and on top</summary>
    public static long KeptLightFrames, KeptLightCellsDrawn, KeptLightQuads, KeptLightLive;
    public static readonly Dictionary<string, long> KeptLightFallback = new();

    /// <summary>Cells drawn into the picture in the last frame (test probe)</summary>
    public static int KeptLightLastCells;

    private bool KeptLightVerify => _configManager.GetCVar(OpenDreamCVars.LightKeepVerify);

    /// <summary>Why the static lights have to be drawn in full this frame, or null</summary>
    private string? KeptLightRefusal(Vector2i targetSize, Vector2 positionOffset) {
        if (!_configManager.GetCVar(OpenDreamCVars.LightKeep))
            return "off";
        if (_planeHoldReference)
            return "reference";
        if (_cameraTurned)
            return "turned camera";
        if (_drawScale != 1)
            return "map scale";
        // A ship's walls move against the grid the picture is in
        if (_wallLayers.Count > 1 || (_wallLayers.Count == 1 && !_wallLayers[0].ToView.IsIdentity))
            return "other grid's walls";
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

    /// <summary>Adds the static lights to the plane being drawn, most of them from the kept picture</summary>
    /// <returns>False if they have to be drawn in full</returns>
    private bool DrawKeptLights(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        if (KeptLightRefusal(targetSize, positionOffset) is { } why) {
            KeptLightFallback[why] = KeptLightFallback.GetValueOrDefault(why) + 1;
            return false;
        }

        UpdateKeptLights(handle, targetSize, positionOffset);
        ComposeKeptLights(handle, targetSize, positionOffset);
        KeptLightFrames++;
        KeptLightLive += _keptLightSources.Live.Count;
        if (KeptLightVerify)
            DrawKeptLightCheck(handle, targetSize, positionOffset);
        return true;
    }

    private void UpdateKeptLights(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        var corner = KeptLightCorner(positionOffset);
        var area = new Box2i(FloorDiv(corner.X), FloorDiv(corner.Y),
            FloorDiv(corner.X + targetSize.X - 1) + 1, FloorDiv(corner.Y + targetSize.Y - 1) + 1);

        // One more than the view needs, as it's on part of a tile while gliding
        var size = new Vector2i((targetSize.X + IconSize - 1) / IconSize + 1, (targetSize.Y + IconSize - 1) / IconSize + 1);
        if (_keptLightTarget == null || _keptLight.Size != size || _keptLightTarget.Size != size * IconSize) {
            _keptLightTarget?.Dispose();
            _keptLightTarget = _clyde.CreateRenderTarget(size * IconSize, new(RenderTargetColorFormat.Rgba8), name: "Kept light");
            _keptLight.Reset(size);
        }

        _keptLight.Move(area);
        var look = (_currentLightEyeGrid, _currentLightEyeMap, IconSize,
            _configManager.GetCVar(OpenDreamCVars.EngineLightSoftEdge) ? 1f : 0f, ShadowSoftness, LampSize, WallFade);
        if (_keptLightLook != look) {
            _keptLightLook = look;
            _keptLight.DropAll();
        }

        _keptLightSources.Update(_lights14, _light14Infos, _gameTiming.RealTime.TotalSeconds, _keptLight);
        UpdateKeptLightWalls();
        _keptLight.TakeBad(_keptLightBad);
        KeptLightLastCells = 0;
        if (_keptLightBad.Count == 0)
            return;

        _keptLightBadPieces.Clear();
        foreach (var bad in _keptLightBad) {
            _keptLight.Split(bad, _keptLightBadPieces);
            KeptLightLastCells += bad.Width * bad.Height;
        }

        KeptLightCellsDrawn += KeptLightLastCells;
        _keptLightHandle = handle;
        handle.RenderInRenderTarget(_keptLightTarget, _drawKeptLightBad ??= DrawKeptLightBad, null);
        _keptLightHandle = null;
        return;

        int FloorDiv(int v) => (v - KeptLightCells.Wrap(v, IconSize)) / IconSize;
    }

    private Vector2i KeptLightCorner(Vector2 positionOffset) =>
        new((int)MathF.Round(-positionOffset.X * IconSize), (int)MathF.Round(-positionOffset.Y * IconSize));

    /// <summary>Compares the walls the shader reads (the uploaded texture's pixels) when they were uploaded again</summary>
    private void UpdateKeptLightWalls() {
        var layer = _wallLayers.Count > 0 ? _wallLayers[0] : null;
        var key = (layer, layer?.Occ, layer?.MaskKey ?? default, layer?.RowVersion ?? 0);
        if (key == _keptLightWallKey)
            return;

        _keptLightWallKey = key;
        if (layer == null) {
            _keptLightWalls.Update(_keptLightWallTiles, default, _lights14, _keptLight);
            _keptLightRows.Update(_keptLightRowTiles, default, _lights14, _keptLight);
            return;
        }

        var size = layer.Occ!.Size;
        if (_keptLightWallTiles.Length < size.X * size.Y) {
            _keptLightWallTiles = new bool[size.X * size.Y];
            _keptLightRowTiles = new bool[size.X * size.Y];
        }

        for (var y = 0; y < size.Y; y++) {
            var row = (size.Y - 1 - y) * size.X; // from the north
            for (var x = 0; x < size.X; x++) {
                _keptLightWallTiles[y * size.X + x] = layer.OccPixels[row + x].R > 127;
                _keptLightRowTiles[y * size.X + x] = layer.OccPixels[row + x].G > 127;
            }
        }

        var tiles = Box2i.FromDimensions(layer.TileBox.BottomLeft, size);
        _keptLightWalls.Update(_keptLightWallTiles, tiles, _lights14, _keptLight);
        _keptLightRows.Update(_keptLightRowTiles, tiles, _lights14, _keptLight);
    }

    private void DrawKeptLightBad() {
        var handle = _keptLightHandle!;
        var target = _keptLightTarget!;
        handle.SetTransform(CreateRenderTargetFlipMatrix(target.Size, Vector2.Zero));
        handle.UseShader(null);
        foreach (var (cells, at) in _keptLightBadPieces)
            handle.DrawRect(Box2.FromDimensions(at * IconSize, cells.Size * IconSize), Color.Black);

        foreach (var i in _keptLightSources.Kept) {
            var light = _lights14[i];
            var extent = light.Range + StaticLight.Ring;
            var quad = Box2.FromDimensions((light.Center - new Vector2(extent)) * IconSize, new Vector2(2 * extent * IconSize));
            ShaderInstance? shader = null;
            foreach (var (cells, at) in _keptLightBadPieces) {
                var piece = new Box2(cells.Left * IconSize, cells.Bottom * IconSize, cells.Right * IconSize, cells.Top * IconSize);
                var part = piece.Intersect(quad);
                if (part.Width <= 0 || part.Height <= 0)
                    continue;

                if (shader == null) {
                    shader = NextLight14Shader(false);
                    SetLight14(shader, light);
                    handle.UseShader(shader);
                }

                var from = (part.BottomLeft - quad.BottomLeft) / quad.Size;
                var to = (part.TopRight - quad.BottomLeft) / quad.Size;
                handle.DrawTextureRectRegion(Texture.White, part.Translated((Vector2)(at * IconSize) - piece.BottomLeft), null,
                    new UIBox2(from.X, 1 - to.Y, to.X, 1 - from.Y));
                KeptLightQuads++;
            }
        }

        handle.UseShader(null);
    }

    /// <summary>Copies the view's part of the kept picture and adds the lights that aren't in it</summary>
    private void ComposeKeptLights(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        var corner = KeptLightCorner(positionOffset);
        var view = Box2.FromDimensions(corner, targetSize);
        var size = _keptLightTarget!.Size;
        _keptLightPieces.Clear();
        _keptLight.Split(_keptLight.Area, _keptLightPieces);
        handle.SetTransform(CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero));
        _keptLightShader ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineLightKept).InstanceUnique();
        handle.UseShader(_keptLightShader);
        foreach (var (cells, at) in _keptLightPieces) {
            var piece = new Box2(cells.Left * IconSize, cells.Bottom * IconSize, cells.Right * IconSize, cells.Top * IconSize);
            var part = piece.Intersect(view);
            if (part.Width <= 0 || part.Height <= 0)
                continue;
            var from = part.BottomLeft - piece.BottomLeft + at * IconSize;
            handle.DrawTextureRectRegion(_keptLightTarget.Texture, part.Translated(-(Vector2)corner), null,
                new UIBox2(from.X, size.Y - from.Y - part.Height, from.X + part.Width, size.Y - from.Y));
        }

        SetLight14Transform(handle, targetSize, positionOffset);
        foreach (var i in _keptLightSources.Live)
            DrawLight14(handle, _lights14[i], positionOffset);
        handle.UseShader(null);
    }

    // opendream.light_keep_verify: draw the lights from the kept picture and in full on black, and compare the two

    private IRenderTexture? _keptLightCheckA, _keptLightCheckB;
    private bool _keptLightChecked;

    public static long KeptLightVerified, KeptLightDiffer, KeptLightOff1, KeptLightPixels;
    public static int KeptLightWorst;
    public static string? KeptLightLastDiffer;

    /// <summary>Test probe: write the worst frame's two pictures and their difference on the next compare</summary>
    public static Action<Image<Rgba32>, Image<Rgba32>>? KeptLightDump;

    private void DrawKeptLightCheck(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        if (_keptLightCheckA == null || _keptLightCheckA.Size != targetSize) {
            _keptLightCheckA?.Dispose();
            _keptLightCheckB?.Dispose();
            _keptLightCheckA = _clyde.CreateRenderTarget(targetSize, new(RenderTargetColorFormat.Rgba8), name: "Kept light check A");
            _keptLightCheckB = _clyde.CreateRenderTarget(targetSize, new(RenderTargetColorFormat.Rgba8), name: "Kept light check B");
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
        var live = _keptLightSources.Live.Count;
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
