using OpenDreamClient.Interface;
using OpenDreamClient.Rendering.Particles;
using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using Matrix3x2 = System.Numerics.Matrix3x2;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Hold of unchanged map frames. When the sprites of a frame are the same as those of the last drawn frame (same icons,
/// looks, icon animation frames, places, colours, transforms, order) and nothing else that feeds the picture changed,
/// the map is not drawn again: the last image goes to the screen. The mouse map and its sprites stay from that frame.
/// </summary>
internal sealed partial class DreamViewOverlay {
    /// <summary>Changes the picture can have that the sprites do not show (a file updated in place, fonts)</summary>
    private static int _redrawEpoch;

    /// <summary>As <see cref="_redrawEpoch"/>, but not for changes to the light</summary>
    private static int _textureEpoch;

    /// <summary>The next frame of the map is drawn in full</summary>
    /// <param name="asker">What changed about the light. Leave it out if a file, font or other texture changed</param>
    public static void RequestRedraw(string asker = "other") {
        _redrawEpoch++;
        if (asker == "other")
            _textureEpoch++;
        if (HoldWhyOn)
            RedrawAskers.Add(asker);
    }

    /// <summary>A frame is drawn at least this often, also if nothing changed</summary>
    private static readonly TimeSpan MaxHold = TimeSpan.FromSeconds(1);

    private readonly record struct ViewKey(Box2 WorldAABB, Vector2i ViewportSize, string? MapControlId, int Epoch,
        bool MouseMap, bool ScreenOverlay, int DebugPlane, bool DebugPlaneAlpha, int IconSize, Matrix3x2 WorldFromView,
        Vector2 EyePoint, Box2 SightArea);

    /// <summary>What a sprite draws. Icons and looks are compared by reference: a new look is a new frame.</summary>
    private struct SpriteKey {
        public DreamIcon? Icon;
        public ImmutableAppearance? Appearance;
        public object? Dmi;
        public Texture? TextureOverride;
        public int Frame;
        public string? IconState;
        public AtomDirection Dir;
        public Vector2 Position;
        public int Plane;
        public float Layer;
        public bool IsScreen, NoFilters, Background, GroupMember;
        public Color Color;
        public ColorMatrix Matrix;
        public float Alpha;
        public Matrix3x2 Transform;
        public Matrix3x2? GridToView;
        public string? RenderSource, RenderTarget, Maptext;
        public Vector2i? MaptextSize;
        public AppearanceFlags Flags;
        public BlendMode Blend;
        public MouseOpacity MouseOpacity;
        public EntityUid ClickUid;
        public int RepeatX, RepeatY;
        public bool Moving;
        /// <summary>Versions of the render targets it shows (keep-together cache)</summary>
        public int Sources;
        /// <summary>The filters, when the look is not compared (an animated look is new each frame)</summary>
        public DreamFilter[]? Filters;
        /// <summary>The plane whose image the sprite is drawn into (a group member: its group's), or int.MinValue</summary>
        public int DrawPlane;
        /// <summary>Draw order within that plane</summary>
        public int At;

        internal static bool SameFilters(DreamFilter[]? a, DreamFilter[]? b) {
            if (ReferenceEquals(a, b))
                return true;
            if (a == null || b == null || a.Length != b.Length)
                return false;

            for (var i = 0; i < a.Length; i++) {
                if (!DreamFilter.SameValues(a[i], b[i]))
                    return false;
            }

            return true;
        }

        public readonly bool Same(in SpriteKey o) =>
            ReferenceEquals(Icon, o.Icon) && ReferenceEquals(Appearance, o.Appearance) && ReferenceEquals(Dmi, o.Dmi) &&
            ReferenceEquals(TextureOverride, o.TextureOverride) && Frame == o.Frame && IconState == o.IconState &&
            Dir == o.Dir && Position == o.Position && Plane == o.Plane && Layer.Equals(o.Layer) &&
            IsScreen == o.IsScreen && NoFilters == o.NoFilters && Background == o.Background &&
            GroupMember == o.GroupMember && Color == o.Color && Matrix.Equals(in o.Matrix) && Alpha.Equals(o.Alpha) &&
            Transform == o.Transform && RenderSource == o.RenderSource && RenderTarget == o.RenderTarget &&
            Maptext == o.Maptext && MaptextSize == o.MaptextSize && Flags == o.Flags && Blend == o.Blend &&
            MouseOpacity == o.MouseOpacity && ClickUid == o.ClickUid && RepeatX == o.RepeatX && RepeatY == o.RepeatY &&
            GridToView == o.GridToView && Moving == o.Moving && Sources == o.Sources && SameFilters(Filters, o.Filters);
    }

    /// <summary>
    /// Keys in an array, written in place: a List of these big structs copied each key twice on add and on compare
    /// (TG-43: 12% of the /tg/ main thread at a multi-z hole, 3200 sprites). Entries past Count are old, not cleared.
    /// </summary>
    private sealed class KeyBuffer {
        public SpriteKey[] Items = new SpriteKey[256];
        public int Count;

        /// <summary>The index of a new entry. Not a ref return: the client sandbox's IL check rejects it in Debug builds</summary>
        public int Add() {
            if (Count == Items.Length)
                Array.Resize(ref Items, Count * 2);
            return Count++;
        }
    }

    private KeyBuffer _drawnKeys = new();
    private KeyBuffer _frameKeys = new();
    private ViewKey? _drawnView;
    private TimeSpan _lastFullDraw;

    /// <summary>The view of the last frame, drawn or held</summary>
    private ViewKey? _lastView;

    /// <summary>The sprites of the last drawn frame: the mouse map points at them, so they are not given out again</summary>
    private readonly List<RendererMetaData> _drawnMetaData = new();

    /// <summary>This frame showed the last image again</summary>
    private bool _heldThisFrame;

    /// <summary>Frames held and drawn in full, since the client started (test probe)</summary>
    public static int FramesHeld, FramesRendered;

    /// <summary>Sprite keys made for the hold check, since start (test probe)</summary>
    public static long HoldKeysMade;

    /// <summary>Frames whose hold keys were not made: the view moved (test probe)</summary>
    public static long HoldKeysSkipped;

    /// <summary>Test probe "holdskip on|off": the keys are skipped while the view moves (default on; off: as before)</summary>
    public static bool HoldKeysSkipOn = true;

    /// <summary>
    /// True when the frame can show the last image: the same sprites and view, nothing that moves by itself (particles,
    /// a flick), no probe request that needs a drawn frame. Call after the sprites are collected and sorted.
    /// </summary>
    private bool CanHoldFrame(Vector2i viewportSize, Box2 worldAABB, string? mapControlId) {
        var view = new ViewKey(worldAABB, viewportSize, mapControlId, _redrawEpoch, MouseMapRenderEnabled,
            ScreenOverlayEnabled, _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.DebugPlane),
            _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.DebugPlaneAlpha), IconSize, _worldFromView,
            SightRaysOn && !HoldWalkBreak ? _drawnEyePoint : default, _fovReady ? _fovArea : default);
        var lastView = _lastView;
        _lastView = view;

        _frameKeys.Count = 0;
        // The probe's framewatch and screen read the sprites as drawn: those frames are drawn
        var holdable = !ProbeSnapshotRequested && ProbeWatchFramesLeft == 0 && _baseRenderTarget != null &&
                       _baseRenderTarget.Size == viewportSize * MapScale &&_gameTiming.RealTime - _lastFullDraw < MaxHold;
        // Particles or a flick: no frame is held, so no keys. The keys of 4000 /tg/ sprites cost 8% of the frame
        // (TG-17). The next frame is drawn too (no last view to match).
        var changePlanes = _planeHoldOn && ChangeHoldOn;
        if (!changePlanes && !NothingMovesByItself()) {
            _drawnView = null;
            _holdReady = false;
            _lastFullDraw = _gameTiming.RealTime;
            NoPlaneKeys();
            return false;
        }

        // The view moved (the eye glides): this frame is drawn, and its keys are of no use while the view moves on.
        // PERF-16: the keys of a walking /tg/ frame cost 0.5-0.65 ms. The next frame with the same view is drawn too
        // (no keys to match), then frames are held as before.
        // Unchanged planes can still be kept if only the sight or the light changed.
        if (HoldKeysSkipOn && lastView != null && lastView != view && !(HoldWalkOn && ChangeHoldOn) &&
            !(changePlanes && SamePlace(lastView.Value, view))) {
            if (HoldMissWanted)
                HoldMisses["view (no keys)"] = HoldMisses.GetValueOrDefault("view (no keys)") + 1;
            HoldKeysSkipped++;
            _holdReady = false;
            _drawnView = null;
            _lastFullDraw = _gameTiming.RealTime;
            NoPlaneKeys();
            return false;
        }

        if (ChangeHoldOn) {
            foreach (var plane in Planes.Values)
                holdable &= plane.Enabled;
            var same = SameAsLastFrame() && _drawnView == view;
            if (lastView == null || !SamePlace(lastView.Value, view))
                _allPlanesChanged = true;
            _drawnKeys.Count = -1; // From an older frame, so nothing may be compared to them
            if (ListVerifyOn)
                CheckChangeHold(same);
            if (same && holdable) {
                ChangeHolds++;
                return true;
            }

            _drawnView = view;
            _lastFullDraw = _gameTiming.RealTime;
            NoPlaneKeys();
            _planeChanges = changePlanes && !_allPlanesChanged;
            return false;
        }

        _holdReady = false;
        foreach (var sprite in _spriteContainer) {
            var drawPlane = sprite.IsPlaneMaster || string.IsNullOrEmpty(sprite.RenderTarget) ? sprite.Plane : int.MinValue;
            if (!AddKey(sprite, false))
                holdable = false;
            _frameKeys.Items[_frameKeys.Count - 1].DrawPlane = drawPlane;
            if (sprite.KeepTogetherGroup == null)
                continue;

            foreach (var member in sprite.KeepTogetherGroup) {
                if (!AddKey(member, true))
                    holdable = false;
                _frameKeys.Items[_frameKeys.Count - 1].DrawPlane = drawPlane;
            }
        }

        foreach (var plane in Planes.Values) {
            if (!plane.Enabled)
                holdable = false;
        }

        if (holdable && _drawnView == view && SameKeys())
            return true;

        if (HoldMissWanted)
            NoteHoldMiss(holdable, view);

        // The keys of the last drawn frame are those of the plane images now when that frame had keys too
        _planeKeys = _lastDrawKeyed && _drawnView == view;
        _lastDrawKeyed = true;
        _planeKeyIndex = false;
        _drawnView = view;
        (_drawnKeys, _frameKeys) = (_frameKeys, _drawnKeys);
        _lastFullDraw = _gameTiming.RealTime;
        return false;
    }

    /// <summary>Whether only the sight or the light differs</summary>
    private static bool SamePlace(in ViewKey a, in ViewKey b) =>
        a with { Epoch = b.Epoch, EyePoint = b.EyePoint, SightArea = b.SightArea } == b;

    private uint _checkedFrame;
    private KeyBuffer _checkedKeys = new();

    /// <summary>Compares every sprite to the last frame too. They all have to be the same if nothing seemed to change.</summary>
    private void CheckChangeHold(bool same) {
        _frameKeys.Count = 0;
        foreach (var sprite in _spriteContainer) {
            AddKey(sprite, false);
            if (sprite.KeepTogetherGroup == null)
                continue;
            foreach (var member in sprite.KeepTogetherGroup)
                AddKey(member, true);
        }

        if (same && _checkedFrame == _changeFrame - 1 && !SameKeys(_frameKeys, _checkedKeys))
            NoteListDiffer("the last image was kept, but a sprite changed");
        (_checkedKeys, _frameKeys) = (_frameKeys, _checkedKeys);
        _checkedFrame = _changeFrame;
    }

    /// <summary>Second map controls drawn in full and held, since start (test probe)</summary>
    public static int MapControlFramesHeld, MapControlFramesRendered;

    /// <summary>
    /// As <see cref="CanHoldFrame"/>, for a second map control (TG-42: /tg/'s pod launcher drew its 37 planes each
    /// frame). Call after its sprites are collected and sorted.
    /// </summary>
    private bool CanHoldMapControl(MapControlRenderState state, Vector2i viewportSize, string mapControlId, bool sameSize) {
        var view = new ViewKey(default, viewportSize, mapControlId, _redrawEpoch, false, false,
            _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.DebugPlane),
            _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.DebugPlaneAlpha), IconSize, Matrix3x2.Identity, default, default);

        _frameKeys.Count = 0;
        var holdable = sameSize && ProbeMapControlRequest == null && _gameTiming.RealTime - state.LastFullDraw < MaxHold;
        if (!NothingMovesByItself()) {
            state.DrawnView = null;
            state.LastFullDraw = _gameTiming.RealTime;
            return false;
        }

        foreach (var sprite in _spriteContainer) {
            if (!AddKey(sprite, false))
                holdable = false;
            if (sprite.KeepTogetherGroup == null)
                continue;

            foreach (var member in sprite.KeepTogetherGroup) {
                if (!AddKey(member, true))
                    holdable = false;
            }
        }

        foreach (var plane in state.Planes.Values) {
            if (!plane.Enabled)
                holdable = false;
        }

        if (holdable && state.DrawnView == view && SameKeys(_frameKeys, state.DrawnKeys))
            return true;

        state.DrawnView = view;
        (state.DrawnKeys, _frameKeys) = (_frameKeys, state.DrawnKeys);
        state.LastFullDraw = _gameTiming.RealTime;
        return false;
    }

    private bool NothingMovesByItself() {
        foreach (var sprite in _spriteContainer) {
            if (sprite.InList) // Those never do
                continue;
            if (sprite.Particles != null || sprite.Flick != null)
                return false;
            if (sprite.KeepTogetherGroup == null)
                continue;

            foreach (var member in sprite.KeepTogetherGroup) {
                if (member.Particles != null || member.Flick != null)
                    return false;
            }
        }

        return true;
    }

    /// <summary>Test probe "holdmiss": why the last frames were not held (counts by reason, the last sprites that changed)</summary>
    public static bool HoldMissWanted;
    public static readonly Dictionary<string, int> HoldMisses = new();

    private void NoteHoldMiss(bool holdable, ViewKey view) {
        string why;
        if (!holdable) {
            why = "not holdable";
        } else if (_drawnView != view) {
            why = "view";
        } else if (_frameKeys.Count != _drawnKeys.Count) {
            why = $"count {_drawnKeys.Count}->{_frameKeys.Count}";
        } else {
            var i = 0;
            while (i < _frameKeys.Count && _frameKeys.Items[i].Same(in _drawnKeys.Items[i]))
                i++;
            var a = _drawnKeys.Items[i];
            var b = _frameKeys.Items[i];
            var field = !ReferenceEquals(a.Icon, b.Icon) ? "icon" : !ReferenceEquals(a.Appearance, b.Appearance) ? "look"
                : a.Frame != b.Frame ? "frame" : a.Position != b.Position ? "pos" : a.Plane != b.Plane ? "plane"
                : !a.Layer.Equals(b.Layer) ? "layer" : a.Color != b.Color ? "color" : !a.Alpha.Equals(b.Alpha) ? "alpha"
                : a.Transform != b.Transform ? "transform" : a.Sources != b.Sources ? "sources" : "other";
            why = $"{field} plane {a.Plane}->{b.Plane} state {a.IconState}->{b.IconState} pos {a.Position}->{b.Position}";
        }

        HoldMisses[why] = HoldMisses.GetValueOrDefault(why) + 1;
    }

    /// <summary>Test probe "planestats": the planes of the last drawn map frame (index:sprites:how, filters of the master)</summary>
    public static bool PlaneStatsWanted;
    public static readonly List<string> PlaneStats = new();
    private int _planeStatsFrame = -1;

    private void NotePlaneStats(int planeIndex, DreamPlane plane) {
        if (_planeStatsFrame != FramesRendered) {
            _planeStatsFrame = FramesRendered;
            PlaneStats.Clear();
        }

        var how = plane.SkippedEmpty ? "skip" : plane.DrewDirect ? "direct" : plane.Master == null ? "nomaster" : "copy";
        var filters = plane.Master?.MainIcon?.Appearance?.Filters.Length ?? 0;
        PlaneStats.Add($"{planeIndex}:{plane.Sprites.Count}:{how}:f{filters}:{plane.Master?.RenderTarget}");
    }

    private bool SameKeys() => SameKeys(_frameKeys, _drawnKeys);

    private static bool SameKeys(KeyBuffer a, KeyBuffer b) {
        if (a.Count != b.Count)
            return false;

        var x = a.Items;
        var y = b.Items;
        for (var i = 0; i < a.Count; i++) {
            if (!x[i].Same(in y[i]))
                return false;
        }

        return true;
    }

    /// <summary>Adds the sprite's key; false when the sprite changes by itself from frame to frame</summary>
    private bool AddKey(RendererMetaData sprite, bool groupMember) {
        HoldKeysMade++;
        var icon = sprite.MainIcon;
        var at = _frameKeys.Add();
        ref var key = ref _frameKeys.Items[at];
        key.Icon = icon;
        key.Appearance = icon?.Appearance;
        key.Dmi = icon?.DMI;
        key.TextureOverride = sprite.InList ? null : sprite.TextureOverride; // Left over from an earlier draw
        key.Frame = icon?.AnimationFrame ?? 0;
        key.IconState = icon?.IconState;
        key.Dir = icon?.Direction ?? default;
        key.Position = sprite.Position;
        key.Plane = sprite.Plane;
        key.Layer = sprite.Layer;
        key.IsScreen = sprite.IsScreen;
        key.NoFilters = sprite.NoFilters;
        key.Background = sprite.IsBackgroundLayer;
        key.GroupMember = groupMember;
        key.Color = sprite.ColorToApply;
        key.Matrix = sprite.ColorMatrixToApply;
        key.Alpha = sprite.AlphaToApply;
        key.Transform = sprite.TransformToApply;
        key.GridToView = sprite.GridToView;
        key.RenderSource = sprite.RenderSource;
        key.RenderTarget = sprite.RenderTarget;
        key.Maptext = sprite.Maptext;
        key.MaptextSize = sprite.MaptextSize;
        key.Flags = sprite.AppearanceFlags;
        key.Blend = sprite.BlendMode;
        key.MouseOpacity = sprite.MouseOpacity;
        key.ClickUid = sprite.ClickUid;
        key.RepeatX = sprite.RepeatX;
        key.RepeatY = sprite.RepeatY;
        key.Moving = icon?.ShowsMovementState ?? false;
        key.Sources = sprite.BakeVersion;
        key.Filters = null;

        return sprite.Particles == null && sprite.Flick == null;
    }

    /// <summary>
    /// End of frame: the sprites of a drawn frame are kept until the next drawn frame (the mouse map holds them); those
    /// of a held frame go back to the pool.
    /// </summary>
    private void ReturnMetaData() {
        if (!_heldThisFrame) {
            foreach (var kept in _drawnMetaData)
                _rendererMetaDataRental.Push(kept);
            _drawnMetaData.Clear();
            while (_rendererMetaDataToReturn.Count > 0)
                _drawnMetaData.Add(_rendererMetaDataToReturn.Pop());
            return;
        }

        while (_rendererMetaDataToReturn.Count > 0)
            _rendererMetaDataRental.Push(_rendererMetaDataToReturn.Pop());
    }
}
