using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using Robust.Shared.Map.Components;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Ships up in the air (/datum/od_grid height). Everything is drawn at its size over the eye's own height: from the
/// ground a ship is larger, from on board the ground is smaller. Both change about the middle of the ship, so its
/// middle stays over the same place on the ground. Its shadow is straight under it, as large, and softer the higher it
/// is.
/// </summary>
internal sealed partial class DreamViewOverlay {
    private readonly GridGlideSystem _gridGlideSystem;

    /// <summary>The size of the ground over the eye's ship: view to view, identity with the eye on the ground</summary>
    private Matrix3x2 _groundLens = Matrix3x2.Identity;
    private Matrix3x2 _groundLensInverse = Matrix3x2.Identity;
    private bool _groundLensOn;
    /// <summary>The eye is on a ship</summary>
    private bool _onBoard;

    /// <summary>A ship's size over its host level. On board of a ship it's over the ground: with a level in between that
    /// is a whole level more, so nothing jumps when it goes from one to the other.</summary>
    private (float Scale, float Alpha) HeightLook(EntityUid grid) {
        if (!_levelSystem.TryGetLevel(grid, out var level) || level.HostZ == 0)
            return (1, 1);
        var h = _gridGlideSystem.DrawnHeight(grid);
        var scale = level.Height.ScaleAt(h);
        if (_onBoard && level.Height.BelowZ != 0)
            scale *= level.Height.TopScale;
        return (scale, level.Height.AlphaAt(h));
    }

    /// <summary>The point of a ship's tiles that the server places and turns, and its size changes about</summary>
    private Vector2 ShipMiddle(EntityUid grid) {
        var (_, _, _, x, y) = _levelSystem.GetSightPose(grid);
        if (x != 0 || y != 0)
            return new Vector2(x, y);
        return _entityManager.TryGetComponent(grid, out MapGridComponent? comp) ? comp.LocalAABB.Center - new Vector2(0.5f) : Vector2.Zero;
    }

    private static Matrix3x2 ScaleAbout(Vector2 point, float scale) => Matrix3x2.CreateScale(scale, point);

    private void ResetHeights() {
        _groundLens = _groundLensInverse = Matrix3x2.Identity;
        _groundLensOn = false;
        _onBoard = false;
        _shadows.Clear();
        _shadowMask = null;
    }

    /// <summary>Before the other grids are placed</summary>
    private void SetGroundLens(EntityUid eyeGrid) {
        _onBoard = _levelSystem.IsHosted(eyeGrid);
        var (scale, _) = HeightLook(eyeGrid);
        if (scale == 1)
            return;

        var middle = ShipMiddle(eyeGrid);
        _groundLens = ScaleAbout(middle, 1 / scale);
        _groundLensInverse = ScaleAbout(middle, scale);
        _groundLensOn = true;
    }

    /// <summary>The part of the view's frame that can come on the screen, with the ground drawn smaller</summary>
    private Box2 GroundBox(Box2 viewAABB) => BoundsOf(viewAABB, _groundLensInverse);

    /// <summary>Another grid's tiles to the view, at the size it's drawn at</summary>
    private Matrix3x2 HeightToView(EntityUid grid, Matrix3x2 world, float scale) {
        var toView = scale == 1 ? world : ScaleAbout(ShipMiddle(grid), scale) * world;
        toView *= _viewFromWorld;
        return _groundLensOn ? toView * _groundLens : toView;
    }

    /// <summary>Ships whose own place is off the view but that are drawn large enough to reach into it</summary>
    private void AddLargeGrids(EntityUid eyeGrid, Robust.Shared.Map.MapId map, Box2 lookupBox) {
        var query = _entityManager.EntityQueryEnumerator<DreamLevelComponent, MapGridComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var level, out var grid, out var xform)) {
            if (level.HostZ == 0 || uid == eyeGrid || xform.MapID != map)
                continue;
            var (scale, _) = HeightLook(uid);
            if (scale == 1 || _otherGrids.Exists(g => g.Owner == uid))
                continue;
            var toWorld = ScaleAbout(ShipMiddle(uid), scale) * _transformSystem.GetWorldMatrix(xform);
            if (BoundsOf(grid.LocalAABB, toWorld).Intersects(lookupBox))
                _otherGrids.Add((uid, grid));
        }
    }

    private static float ScaleOf(in Matrix3x2 m) {
        var scale = MathF.Sqrt(m.M11 * m.M11 + m.M12 * m.M12);
        return MathF.Abs(scale - 1) < 1e-4f ? 1 : scale;
    }

    #region Fade
    /// <summary>How much of the ships is drawn (near the top of a level they fade out). One value: two ships that fade
    /// at the same time in one view both take the fainter's.</summary>
    private float _shipAlpha = 1;
    public bool ShipsFade => _shipAlpha < 1;

    private ShaderInstance? _shipFadeShader;

    /// <summary>A copy of a plane's image inside its draw</summary>
    public IRenderTexture CopyPlane(DrawingHandleWorld handle, IRenderTexture target) {
        var copy = _renderTargetPool.Rent(target.Size);
        _renderTargetPool.ReturnAtEndOfFrame(copy);
        BlitInto(handle, copy, _clearBlackInstance, CreateRenderTargetFlipMatrix(target.Size, Vector2.Zero), target.Texture,
            new Box2(Vector2.Zero, target.Size), new Color());
        return copy;
    }

    /// <summary>The plane becomes a mix of its image without the ships and with them</summary>
    public void DrawShipFade(DrawingHandleWorld handle, IRenderTexture target, IRenderTexture without) {
        var with = CopyPlane(handle, target);
        _shipFadeShader ??= _protoManager.Index<ShaderPrototype>(OdShaderId.ShipFade).InstanceUnique();
        _shipFadeShader.SetParameter("without", without.Texture);
        _shipFadeShader.SetParameter("part", _shipAlpha);
        handle.UseShader(_shipFadeShader);
        handle.SetTransform(CreateRenderTargetFlipMatrix(target.Size, Vector2.Zero));
        handle.DrawTextureRect(with.Texture, new Box2(Vector2.Zero, target.Size));
        handle.UseShader(null);
    }
    #endregion

    #region Shadow
    /// <param name="RoofZ">The level the ship is on when that's the one above: only its open turfs let the shadow through</param>
    private readonly record struct ShipShadow(GridFootprint Footprint, Matrix3x2 ToView, float Dark, float Blur, int RoofZ);

    private readonly List<ShipShadow> _shadows = new();
    private IRenderTexture? _shadowMask;
    private ShaderInstance? _shadowShader, _shadowBlurX, _shadowBlurY;
    private int _shadowKey;
    private bool _hadShadows, _hasShadows;

    public bool HasShipShadows => _shadows.Count > 0;

    /// <summary>For the test probe: the shadows of the last frame of the main map (middle in the view, size, darkness)</summary>
    public static readonly List<(Vector2 Middle, float Scale, float Dark)> ProbeShadows = new();

    /// <summary>The ships whose shadow falls on what this view shows: those over the eye's level, and those over the
    /// level above it that have it as their below_z</summary>
    private void CollectShadows(EntityUid eyeGrid, Box2 viewAABB, bool mainMap) {
        var eyeZ = _levelSystem.GetZ(eyeGrid);
        if (_levelSystem.TryGetLevel(eyeGrid, out var eyeLevel) && eyeLevel.HostZ != 0)
            eyeZ = eyeLevel.HostZ;
        var query = _entityManager.EntityQueryEnumerator<DreamLevelComponent, MapGridComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var level, out var grid, out var xform)) {
            if (level.HostZ == 0 || level.Height.Shadow <= 0)
                continue;
            var onBelow = level.HostZ != eyeZ;
            if (onBelow && (level.Height.BelowZ == 0 || level.Height.BelowZ != eyeZ))
                continue;
            // For someone on a roof the ship is as high as it is over that roof
            var levelsUp = level.Height.BelowZ != 0 && (onBelow || _onBoard) ? 1 : 0;
            var height = levelsUp + _gridGlideSystem.DrawnHeight(uid);
            if (height <= 0 || grid.ChunkCount == 0)
                continue;

            var bounds = grid.LocalAABB;
            var size = level.Height.ScaleAt(height - levelsUp) * (levelsUp > 0 ? level.Height.TopScale : 1);
            var toView = HeightToView(uid, _transformSystem.GetWorldMatrix(xform), size);
            if (!BoundsOf(bounds.Translated(new Vector2(-0.5f)), toView).Enlarged(2).Intersects(viewAABB))
                continue;
            if (_cameraTurned)
                toView *= _camera;
            // Fainter and softer the further down it falls
            _shadows.Add(new ShipShadow(GetFootprint(uid, grid), toView, level.Height.Shadow * (1 - 0.25f * height), 0.1f + 0.3f * height,
                onBelow ? level.HostZ : 0));
        }

        if (!mainMap)
            return;

        _hadShadows = _hasShadows;
        _hasShadows = _shadows.Count > 0;
        // A held frame knows only the sprites
        var key = new HashCode();
        key.Add(_shipAlpha);
        foreach (var shadow in _shadows) {
            key.Add(shadow.ToView);
            key.Add(shadow.Dark);
            key.Add(shadow.Footprint.Version);
        }

        var now = key.ToHashCode();
        if (now != _shadowKey)
            RequestRedraw();
        _shadowKey = now;

        ProbeShadows.Clear();
        foreach (var shadow in _shadows)
            ProbeShadows.Add((Vector2.Transform(ShipMiddle(shadow.Footprint.Uid), shadow.ToView), ScaleOf(shadow.ToView), shadow.Dark));
    }

    private const int ShadowShrink = 4;

    /// <summary>The shadows in a small image of the view, once a frame: 1 in the light, less in the shadow</summary>
    public void DrawShadowMask(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        if (_shadowMask != null)
            return;

        // The same size and place as the plane images with a margin
        var size = Vector2i.ComponentMax(targetSize / ShadowShrink, Vector2i.One);
        var mask = _renderTargetPool.RentFiltered(size);
        var other = _renderTargetPool.RentFiltered(size);
        _renderTargetPool.ReturnAtEndOfFrame(mask);
        _renderTargetPool.ReturnAtEndOfFrame(other);
        var shrink = Matrix3x2.CreateScale(size.X / (float)targetSize.X, size.Y / (float)targetSize.Y);
        var blur = 0f;
        if (_gridShadowShape == null) {
            _gridShadowShape = _protoManager.Index<ShaderPrototype>(OdShaderId.ShipShadowShape).InstanceUnique();
            _gridShadowShape.SetParameter("freeVertex", true);
        }

        handle.RenderInRenderTarget(mask, () => {
            foreach (var shadow in _shadows) {
                blur = MathF.Max(blur, shadow.Blur);
                handle.UseShader(_gridShadowShape);
                handle.SetTransform(GridPixelMatrix(shadow.ToView, positionOffset, IconSize) * CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero) * shrink);
                var light = new Color(1, 1, 1, 1 - shadow.Dark);
                foreach (var (y, x0, x1) in shadow.Footprint.Rows) {
                    handle.DrawRect(new Box2((x0 - 0.5f + positionOffset.X) * IconSize, (y - 0.5f + positionOffset.Y) * IconSize,
                        (x1 + 0.5f + positionOffset.X) * IconSize, (y + 0.5f + positionOffset.Y) * IconSize), light);
                }

                foreach (var (tile, _) in shadow.Footprint.Shaped) {
                    handle.DrawRect(Box2.FromDimensions((tile.X - 0.5f + positionOffset.X) * IconSize,
                        (tile.Y - 0.5f + positionOffset.Y) * IconSize, IconSize, IconSize), light);
                }
            }

            handle.UseShader(null);
        }, Color.White);

        _shadowBlurX ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillBlur).InstanceUnique();
        _shadowBlurY ??= _protoManager.Index<ShaderPrototype>(OdShaderId.EngineFillBlur).InstanceUnique();
        var sigma = MathF.Max(0.6f, blur * IconSize / ShadowShrink);
        _shadowBlurX.SetParameter("dir", new Vector2(1, 0));
        _shadowBlurX.SetParameter("sigma", sigma);
        _shadowBlurY.SetParameter("dir", new Vector2(0, 1));
        _shadowBlurY.SetParameter("sigma", sigma);
        var box = new Box2(Vector2.Zero, size);
        var flip = CreateRenderTargetFlipMatrix(size, Vector2.Zero);
        BlitInto(handle, other, _shadowBlurX, flip, mask.Texture, box, Color.White);
        BlitInto(handle, mask, _shadowBlurY, flip, other.Texture, box, Color.White);
        CutRoofs(handle, mask, targetSize, positionOffset, shrink);
        _shadowMask = mask;
        _shadowMaskOffset = positionOffset;
        _shadowMaskSize = targetSize;
    }

    /// <summary>No shadow under a roof: a turf of the level above that shows nothing of this one stops it</summary>
    private void CutRoofs(DrawingHandleWorld handle, IRenderTexture mask, Vector2i targetSize, Vector2 positionOffset, Matrix3x2 shrink) {
        _roofs.Clear();
        foreach (var shadow in _shadows) {
            if (shadow.RoofZ == 0 || !_levelSystem.TryGetGrid(shadow.RoofZ, out var uid) || !_entityManager.TryGetComponent(uid, out MapGridComponent? grid))
                continue;

            if (!Matrix3x2.Invert(_viewFromWorld * _groundLens * _camera, out var fromView))
                continue;
            var lo = new Vector2(float.MaxValue);
            var hi = new Vector2(float.MinValue);
            foreach (var tile in shadow.Footprint.Tiles) {
                var p = Vector2.Transform(Vector2.Transform(tile, shadow.ToView), fromView);
                lo = Vector2.Min(lo, p);
                hi = Vector2.Max(hi, p);
            }

            for (var x = (int)MathF.Floor(lo.X) - 3; x <= hi.X + 3; x++) {
                for (var y = (int)MathF.Floor(lo.Y) - 3; y <= hi.Y + 3; y++) {
                    var pos = new Vector2i(x, y);
                    if (_mapSystem.TryGetTileRef(uid, grid, pos, out var turf) && !turf.Tile.IsEmpty &&
                        TurfIconToDraw(pos, shadow.RoofZ, (uint)turf.Tile.TypeId).Appearance?.VisContents.Length == 0)
                        _roofs.Add(pos);
                }
            }
        }

        if (_roofs.Count == 0)
            return;

        handle.RenderInRenderTarget(mask, () => {
            handle.UseShader(_gridShadowShape);
            handle.SetTransform(GridPixelMatrix(_viewFromWorld * _groundLens * _camera, positionOffset, IconSize) *
                                CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero) * shrink);
            foreach (var pos in _roofs) {
                handle.DrawRect(Box2.FromDimensions((pos.X - 0.5f + positionOffset.X) * IconSize,
                    (pos.Y - 0.5f + positionOffset.Y) * IconSize, IconSize, IconSize), Color.White);
            }

            handle.UseShader(null);
        }, null);
    }

    private readonly HashSet<Vector2i> _roofs = new();
    private ShaderInstance? _gridShadowShape;
    private Vector2 _shadowMaskOffset;
    private Vector2i _shadowMaskSize;

    /// <summary>Darkens what is on a plane so far, the ground and what stands on it</summary>
    public void DrawShadows(DrawingHandleWorld handle, Vector2i targetSize, Vector2 positionOffset) {
        if (_shadowMask == null)
            return;

        _shadowShader ??= _protoManager.Index<ShaderPrototype>(OdShaderId.ShipShadow).InstanceUnique();
        handle.UseShader(_shadowShader);
        handle.SetTransform(ToTarget(CreateRenderTargetFlipMatrix(targetSize, Vector2.Zero)));
        handle.DrawTextureRect(_shadowMask.Texture, Box2.FromDimensions((positionOffset - _shadowMaskOffset) * IconSize, _shadowMaskSize));
        handle.UseShader(null);
    }
    #endregion
}
