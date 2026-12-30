using System.Diagnostics.CodeAnalysis;
using OpenDreamClient.Resources;
using OpenDreamClient.Resources.ResourceTypes;
using OpenDreamShared.Dream;
using OpenDreamShared.Resources;
using Robust.Client.Graphics;
using Robust.Shared.Timing;
using System.Globalization;
using System.Linq;
using OpenDreamClient.Interface;

namespace OpenDreamClient.Rendering;

internal sealed class DreamIcon(RenderTargetPool renderTargetPool, IDreamInterfaceManager interfaceManager, IGameTiming gameTiming, IClyde clyde, ClientAppearanceSystem appearanceSystem) : IDisposable, IResourceUpdated {
    public delegate void SizeChangedEventHandler();

    // Made at the first overlay: most atoms have none. The shared empty list is only read.
    public List<DreamIcon> Overlays => _overlays ?? NoIcons;
    public List<DreamIcon> Underlays => _underlays ?? NoIcons;
    private List<DreamIcon>? _overlays, _underlays;
    private static readonly List<DreamIcon> NoIcons = new();
    public event SizeChangedEventHandler? SizeChanged;

    public DMIResource? DMI {
        get => _dmi;
        private set {
            _dmi?.OnUpdateCallbacks.Remove(this);
            _dmi = value;
            BumpTree();
            CheckSizeChange();
        }
    }

    /// <summary>
    /// Steps when a look is put on this icon or an icon under it (overlays, underlays) or its icon file changes: the
    /// map's kept look at the entity holds for one version (PERF-47). Animations are not counted: an icon with one
    /// running is never kept (TreeReadIsPure).
    /// </summary>
    public int TreeVersion { get; private set; }

    private void BumpTree() {
        for (var icon = this; icon != null; icon = icon._clockParent)
            icon.TreeVersion++;
        TellOwner();
    }

    private void LookChanged() {
        _lookVersion++;
        TellOwner();
    }

    // An icon that's still being made has no parent yet, and nothing has used it
    private bool _made = true;

    private void TellOwner() {
        var root = this;
        while (root._clockParent != null)
            root = root._clockParent;
        if (!root._made || _disposed)
            return;

        if (root.SizeOwner.IsValid())
            SpriteChanges.Entity(root.SizeOwner, SpriteChanges.Source.Look);
        else
            SpriteChanges.SharedLook();
    }

    private DMIResource? _dmi;

    void IResourceUpdated.ResourceUpdated() => DirtyTexture();

    private bool _disposed;

    public int AnimationFrame {
        get {
            UpdateAnimation();
            return _animationFrame;
        }
    }

    /// <summary>Test probe "turfbake": frames of the state drawn now (0 or 1 = a still picture)</summary>
    public int StateFrames {
        get {
            if (DMI == null || Appearance == null)
                return 0;
            return CurrentParsedState(out _)?.GetFrames(_direction).Length ?? 0;
        }
    }

    /// <summary>Whether it looks like a window or a closed door that fills its tile</summary>
    public bool FillsTile(int tileSize) {
        // Catwalks have other layers, light and gas overlays can't be clicked
        if (DMI is not { } dmi || dmi.IconSize.X != tileSize || dmi.IconSize.Y != tileSize ||
            Appearance is not { Invisibility: 0, Alpha: > 0, Layer: > 2.55f and < 5f, BlendMode: BlendMode.Default or BlendMode.Overlay } look ||
            look.MouseOpacity == MouseOpacity.Transparent || look.TotalPixelOffset != Vector2i.Zero)
            return false;
        var frames = dmi.GetState(_iconState)?.GetFrames(_direction);
        return frames is { Length: > 0 } && DMIResource.FilledFrames.Contains(frames[0]);
    }

    /// <summary>How long each frame of the state drawn now is shown (test probe)</summary>
    public TimeSpan[] StateDelays() {
        if (DMI == null || Appearance == null || CurrentParsedState(out _) is not { } state)
            return Array.Empty<TimeSpan>();

        var frames = state.GetFrames(_direction);
        var delays = new TimeSpan[frames.Length];
        for (var i = 0; i < frames.Length; i++)
            delays[i] = frames[i].Delay;
        return delays;
    }

    /// <summary>The appearance once all running animate() steps are done</summary>
    public ImmutableAppearance? SettledAppearance {
        get {
            var look = _appearance;
            if (_appearanceAnimations == null)
                return look;
            foreach (var animation in _appearanceAnimations) {
                if (animation.LastInSequence && animation.Sequence.Loops != -1)
                    look = animation.EndAppearance;
            }

            return look;
        }
    }

    /// <summary>animate() steps are running on this icon</summary>
    public bool AnimatesValues => _appearanceAnimations is { Count: > 0 };

    /// <summary>
    /// Test probe "planereuse" (PERF-16 part 5): the running animate() steps: all loop, the vars they change (names),
    /// the longest pass (s), and the largest change from the base look of pixel offsets (px), transform (px at the
    /// icon's edge), alpha and colour (levels of 255)
    /// </summary>
    public (bool Looping, string Vars, double Period, float Pixel, float Transform, float Alpha, float Color) AnimationProbe() {
        var looping = true;
        var vars = AnimatedVars.None;
        double period = 0;
        float pixel = 0, transform = 0, alpha = 0, color = 0;
        var look = _appearance;
        if (_appearanceAnimations == null || look == null)
            return (false, "", 0, 0, 0, 0, 0);

        foreach (var animation in _appearanceAnimations) {
            var sequence = animation.Sequence;
            looping &= sequence.Loops != 0;
            vars |= animation.Vars;
            period = Math.Max(period, (sequence.End - sequence.Start).TotalSeconds);
            var end = animation.EndAppearance;
            var d1 = end.PixelOffset - look.PixelOffset;
            var d2 = end.PixelOffset2 - look.PixelOffset2;
            pixel = Math.Max(pixel, Math.Max(Math.Max(Math.Abs(d1.X), Math.Abs(d1.Y)), Math.Max(Math.Abs(d2.X), Math.Abs(d2.Y))));
            alpha = Math.Max(alpha, Math.Abs(end.Alpha - look.Alpha));
            color = Math.Max(color, 255 * Math.Max(Math.Max(Math.Abs(end.Color.R - look.Color.R),
                Math.Abs(end.Color.G - look.Color.G)), Math.Abs(end.Color.B - look.Color.B)));
            var edge = (DMI?.IconSize.X ?? 32) / 2f;
            for (var i = 0; i < 6; i++) {
                var diff = Math.Abs(end.Transform[i] - look.Transform[i]);
                transform = Math.Max(transform, i is 2 or 5 ? diff : diff * edge);
            }
        }

        return (looping, vars.ToString(), period, pixel, transform, alpha, color);
    }

    [ViewVariables]
    public ImmutableAppearance? Appearance {
        get => _visSource != null && _appearance != null ? VisSourceLook() : CalculateAnimatedAppearance();
        private set {
            if (_appearance?.Equals(value) is true)
                return;

            var wasOpaque = _appearance?.Opacity is true;
            _appearance = value;
            _lookVersion++;
            UpdateIcon();
            if (_clockParent == null && SizeOwner.IsValid() && (value?.Opacity is true) != wasOpaque)
                OwnerOpacityChanged?.Invoke(SizeOwner);
        }
    }

    private ImmutableAppearance? _appearance;

    //acts as a cache for the mutable appearance, so we don't have to ToMutable() every frame
    private MutableAppearance? _animatedAppearance;

    // The animated look of one time. A sprite reads Appearance many times a frame; each read made a new look.
    // _lookVersion goes up on each change of the base look or of the animations.
    private ImmutableAppearance? _animatedLook;
    private TimeSpan _animatedLookTime;
    private int _animatedLookVersion, _lookVersion;
    /// <summary>The animated look stays the same until the next step (opendream.step_animations)</summary>
    private bool _animatedLookHolds;
    private TimeSpan _animatedLookStep;
    private ImmutableAppearance? _visLookSeen;
    /// <summary>Time between two steps of animate(), 0 if it isn't stepped</summary>
    public static long AnimationStepTicks;
    /// <summary>Animated looks made since start (test probe)</summary>
    public static long AnimatedLooksMade, AnimatedLookCopies;
    /// <summary>Look changes put on (UpdateIcon) and overlay/underlay icons made for them, since start (test probe)</summary>
    public static long IconUpdates, OverlayIconsMade;
    // The base look _animatedAppearance was copied from, and whether its filters were changed since
    private ImmutableAppearance? _animatedBase;
    private bool _animatedFilters;

    /// <summary>Puts each var an animation can change back to the base's value</summary>
    private static void ResetAnimatedVars(ImmutableAppearance source, MutableAppearance into, bool filters) {
        into.Direction = source.Direction;
        into.Icon = source.Icon;
        into.IconState = source.IconState;
        into.Invisibility = source.Invisibility;
        into.Maptext = source.Maptext;
        into.Alpha = source.Alpha;
        into.Color = source.Color;
        into.ColorMatrix = source.ColorMatrix;
        into.GlideSize = source.GlideSize;
        into.Layer = source.Layer;
        into.MaptextSize = source.MaptextSize;
        into.MaptextOffset = source.MaptextOffset;
        into.PixelOffset = source.PixelOffset;
        into.PixelOffset2 = source.PixelOffset2;
        if (ReferenceEquals(into.Transform, MutableAppearance.Default.Transform) || ReferenceEquals(into.Transform, source.Transform))
            into.Transform = new float[6];
        Array.Copy(source.Transform, into.Transform, 6);
        if (filters) {
            into.Filters.Clear();
            into.Filters.AddRange(source.Filters);
        }
    }
    private AtomDirection _direction;
    private string? _iconState;

    /// <summary>The parent's icon, for an overlay without an icon of its own</summary>
    private int? _parentIcon;

    /// <summary>The icon drawn: the appearance's own, or the parent's for an overlay that has only an icon_state</summary>
    private int? _effectiveIcon;

    /// <summary>The vis_flags that make this icon use the icon, icon_state or dir of its vis_contents parent</summary>
    private VisFlags _visInherit;
    private int? _visIcon;
    private string? _visIconState;
    private AtomDirection _visDir;

    /// <summary>
    /// The animated vis_contents item this variant copies: its animated look has no id, so the variant is made from
    /// the server's look and takes colour, alpha, transform and the like from the item at each draw
    /// </summary>
    private DreamIcon? _visSource;

    /// <summary>The id of the newest look the server gave (an animated or ended animation's look has none)</summary>
    public uint? ServerAppearanceId => _wantedAppearance;

    /// <summary>
    /// Appearance and the boxes (AnyBoxMeets, GetWorldAABB) of this icon and its under/overlays read with no writes (no animation
    /// running or ending, not a vis_contents copy): a worker may read them while the main thread waits (PERF-47)
    /// </summary>
    internal bool TreeReadIsPure() {
        if (_visSource != null ||
            (_appearanceAnimations != null && (_appearanceAnimations.Count > 0 || _additiveVars != AnimatedVars.None)))
            return false;

        foreach (var underlay in Underlays) {
            if (!underlay.TreeReadIsPure())
                return false;
        }

        foreach (var overlay in Overlays) {
            if (!overlay.TreeReadIsPure())
                return false;
        }

        return true;
    }

    private ImmutableAppearance? VisSourceLook() {
        var animating = _visSource!.Animating;
        var look = _visSource.Appearance ?? _appearance;
        if (animating && !(_visSource._animatedLookHolds && ReferenceEquals(look, _visLookSeen)))
            _textureDirty = true;
        _visLookSeen = look;
        return look;
    }

    public AtomDirection Direction => _direction;
    public string? IconState => _iconState;
    public int? EffectiveIcon => _effectiveIcon;

    // TODO: We could cache these per-appearance instead of per-atom
    public IRenderTexture? CachedTexture {
        get => _cachedTexture;
        private set {
            if (_cachedTexture != null)
                renderTargetPool.Return(_cachedTexture);
            _cachedTexture = value;
        }
    }

    public Vector2 TextureRenderOffset = Vector2.Zero;
    private Vector2 _cachedTextureOffset;
    public Texture? LastRenderedTexture;

    /// <summary>Set by a menu: the next draw of this KEEP_TOGETHER atom copies its look into <see cref="MenuSnapshot"/></summary>
    public bool MenuSnapshotRequested;
    public IRenderTexture? MenuSnapshot;

    /// <summary>
    /// A small picture of the atom for menus: the last drawn texture, or for a larger one (a KEEP_TOGETHER group, drawn
    /// into a big pooled buffer) the icon's own frame
    /// </summary>
    public Texture? MenuTexture {
        get {
            if (MenuSnapshot != null)
                return MenuSnapshot.Texture;

            var iconSize = DMI?.IconSize;
            if (LastRenderedTexture != null && iconSize != null && LastRenderedTexture.Size == iconSize.Value)
                return LastRenderedTexture;

            var frames = DMI?.GetState(_iconState)?.GetFrames(_direction);
            if (frames is { Length: > 0 })
                return frames[0];

            // No icon of its own (a TGMC human is all overlays): the first overlay that has one
            foreach (var overlay in Underlays.Concat(Overlays)) {
                var overlayFrames = overlay.DMI?.GetState(overlay._iconState)?.GetFrames(overlay._direction);
                if (overlayFrames is { Length: > 0 })
                    return overlayFrames[0];
            }

            return null;
        }
    }

    private int _animationFrame;
    private List<AppearanceAnimation>? _appearanceAnimations;

    /// <summary>
    /// Animated vars the server set after the animate() (a state with another value than the sequence's end), and that
    /// state. An animate() that ends the running ones puts them at these values: animate(D) then D.pixel_y = 0.
    /// </summary>
    private AnimatedVars _setAfterAnimate;
    private ImmutableAppearance? _setAfterAppearance;

    /// <summary>The sequence the last animate() call added to: a chained call (no object) adds its step there</summary>
    private AnimationSequence? _lastSequence;

    /// <summary>
    /// One animate() with an object (or ANIMATION_PARALLEL) and the steps chained to it. Each sequence has its own
    /// loops; a parallel one runs beside the others. All steps of an icon shared one loop count and one span
    /// before: a parallel step looped with the endless turn beside it.
    /// </summary>
    private sealed class AnimationSequence(TimeSpan start, int loops) {
        /// <summary>Start and end of one pass; a loop plays each step again one pass later</summary>
        public TimeSpan Start = start, End = start;
        /// <summary>Passes still to play after this one; -1 forever</summary>
        public int Loops = loops;
        /// <summary>The look at the animate() call, when the base took only the animated vars from it</summary>
        public ImmutableAppearance? StartLook;
        /// <summary>The vars its steps change</summary>
        public AnimatedVars Vars;
        /// <summary>The end of its last step as the server sent it (a rebase changes the steps' ends)</summary>
        public ImmutableAppearance? LastSentEnd;
    }

    /// <summary>The vars an animation step changes</summary>
    [Flags]
    private enum AnimatedVars : uint {
        None = 0,
        Direction = 1 << 0, Icon = 1 << 1, IconState = 1 << 2, Invisibility = 1 << 3, Maptext = 1 << 4,
        Alpha = 1 << 5, Color = 1 << 6, ColorMatrix = 1 << 7, GlideSize = 1 << 8, Layer = 1 << 9,
        MaptextSize = 1 << 10, MaptextOffset = 1 << 11,
        // Each pixel offset alone: a parallel animate() of pixel_y took pixel_x too, and stopped a pixel_x slide
        PixelX = 1 << 12, PixelY = 1 << 13, PixelW = 1 << 14, PixelZ = 1 << 15,
        Transform = 1 << 16, Filters = 1 << 17
    }

    private static bool SameFilters(DreamFilter[] a, DreamFilter[] b) {
        if (a.Length != b.Length)
            return false;

        for (var i = 0; i < a.Length; i++) {
            if (!DreamFilter.SameValues(a[i], b[i]))
                return false;
        }

        return true;
    }
    private Box2? _cachedAABB;
    private bool _textureDirty = true;
    private ColorMatrix _cachedColorMatrix = ColorMatrix.Identity;
    private float _cachedAlpha = 1f;
    /// <summary>True if the cached color matrix and alpha are both no-ops</summary>
    private bool _cachedColorPlain = true;
    private bool _animationComplete;
    private IRenderTexture? _cachedTexture;
    private TimeSpan _animationStartTime;

    /// <summary>The icon and icon_state the animation clock started with</summary>
    private bool _animationKeySet;
    private int? _animationIcon;
    private string? _animationIconState;

    /// <summary>
    /// An overlay or underlay runs on its parent's animation clock (BYOND, scenes/animrestart): its icon animation
    /// starts when the parent's icon_state changes, not when the overlay is added.
    /// </summary>
    private DreamIcon? _clockParent;

    private TimeSpan AnimationClockStart => _clockParent?.AnimationClockStart ?? _animationStartTime;

    /// <summary>
    /// The clock started with the icon's first look. BYOND runs a looping state of a new atom on one clock for all
    /// atoms: a new obj shows any frame of it (scenes/conqueror, phase.dmi; TGMC's Domination and its reappearance).
    /// A play-once state, and a new icon or icon_state, start at the first frame.
    /// </summary>
    private bool _animationGlobal;

    private bool AnimationClockGlobal => _clockParent?.AnimationClockGlobal ?? _animationGlobal;

    /// <summary>
    /// The start time of an icon animation that starts now. A game state is applied in a tick at that tick's
    /// CurTime, a tick before the time of the next frame: started there, the first frame was a tick short
    /// (scenes/playonce; BYOND shows all of it).
    /// </summary>
    private TimeSpan AnimationNow => gameTiming.InSimulation ? gameTiming.CurTime + gameTiming.TickPeriod : gameTiming.CurTime;

    public DreamIcon(RenderTargetPool renderTargetPool, IDreamInterfaceManager interfaceManager, IGameTiming gameTiming, IClyde clyde, ClientAppearanceSystem appearanceSystem, uint appearanceId,
        AtomDirection? parentDir = null, string? parentIconState = null, int? parentIcon = null) : this(renderTargetPool, interfaceManager, gameTiming, clyde, appearanceSystem) {
        _parentIcon = parentIcon;
        _madeParentDir = parentDir;
        _madeParentIconState = parentIconState;
        _made = false;
        SetAppearance(appearanceId, parentDir, parentIconState);
        _made = true;
    }

    // What the parent gave this overlay icon when it was made (RebuildLayer keeps it only for the same)
    private AtomDirection? _madeParentDir;
    private string? _madeParentIconState;

    /// <summary>
    /// Makes an icon for a vis_contents member that uses the icon, icon_state or dir of its parent.
    /// <paramref name="inherit"/> selects which of them.
    /// </summary>
    public DreamIcon CreateVisVariant(uint appearanceId, VisFlags inherit, int? parentIcon, string? parentIconState, AtomDirection parentDir, DreamIcon? source = null) {
        var variant = new DreamIcon(renderTargetPool, interfaceManager, gameTiming, clyde, appearanceSystem) {
            _visInherit = inherit,
            _visIcon = parentIcon,
            _visIconState = parentIconState,
            _visDir = parentDir,
            _visSource = source
        };

        variant._made = false;
        variant.SetAppearance(appearanceId);
        variant._made = true;
        return variant;
    }

    public void Dispose() {
        _disposed = true;
        CachedTexture = null;
        LastRenderedTexture = null;
        DMI = null; //triggers the removal of the onUpdateCallback
        // The overlays too: else each stayed in its file's callbacks for the rest of the session
        foreach (var overlay in Overlays)
            overlay.Dispose();
        foreach (var underlay in Underlays)
            underlay.Dispose();
    }

    public Texture? GetTexture(DreamViewOverlay viewOverlay, DrawingHandleWorld handle, RendererMetaData iconMetaData, Texture? textureOverride, ClientAppearanceSystem.Flick? flick) {
        Texture? frame;

        if (textureOverride == null) {
            if (Appearance == null || DMI == null)
                return null;

            // A finished flick hands the atom back to its OWN appearance completely.
            // Falling back to the base frame index while keeping the flick's icon and
            // state left the atom stuck on the flicked sprite - an airlock that was
            // denied kept showing "deny" instead of returning to its normal state.
            var flickPlaying = flick is {Finished: false};
            var dmi = flickPlaying ? flick!.Icon : DMI;
            var iconState = flickPlaying ? flick!.IconState : _iconState;
            var animationFrame = flickPlaying ? flick!.CurrentFrame : AnimationFrame;

            // The cache holds the color and alpha it was drawn with. client.color changes them without a new appearance.
            if (!iconMetaData.ColorMatrixToApply.Equals(_cachedColorMatrix) || iconMetaData.AlphaToApply != _cachedAlpha) {
                _cachedColorMatrix = iconMetaData.ColorMatrixToApply;
                _cachedAlpha = iconMetaData.AlphaToApply;
                _cachedColorPlain = _cachedAlpha == 1f && _cachedColorMatrix.Equals(ColorMatrix.Identity);
                DirtyTexture(); // Also drops the old texture, which a draw without filters or color does not replace
            }

            // A filter that reads a render target can get another image each frame (/tg/ hologram scan line)
            if (CachedTexture != null && !_textureDirty && !flickPlaying && !FiltersReadRenderSource()) {
                // The icon's maptext, filtered on its own canvas, may have set the offset since
                TextureRenderOffset = _cachedTextureOffset;
                return CachedTexture.Texture;
            }

            _textureDirty = false;

            var movementState = !flickPlaying && IsMoving ? dmi.GetMovementState(iconState) : null;
            var frames = (movementState ?? dmi.GetState(iconState))?.GetFrames(_direction);
            // The flick's state and the atom's own can have different frame counts, so
            // never trust an index taken from one against the other.
            frame = frames != null && animationFrame >= 0 && animationFrame < frames.Length
                ? frames[animationFrame]
                : frames is {Length: > 0} ? frames[0] : null;
        } else {
            frame = textureOverride;
        }

        var canSkipFullRender = (Appearance?.Filters.Length is 0 or null || iconMetaData.NoFilters) &&
                                    iconMetaData.ColorMatrixToApply.Equals(ColorMatrix.Identity) &&
                                    iconMetaData.AlphaToApply.Equals(1.0f);

        if (frame == null) {
            CachedTexture = null;
        } else if (canSkipFullRender) {
            TextureRenderOffset = Vector2.Zero;
            iconMetaData.FrameIsShared = textureOverride == null;
            return frame;
        } else {
            if (textureOverride is not null) { //no caching in the presence of overrides
                var texture = FullRenderTexture(viewOverlay, handle, iconMetaData, frame)!;

                renderTargetPool.ReturnAtEndOfFrame(texture);
                return texture.Texture;
            }

            // Colour and no filter: the image depends on the frame and the colour only, so all icons share one
            // (192 TGMC fire tiles of one colour drew their frame 28 times a frame).
            if (Appearance?.Filters.Length is 0 or null || iconMetaData.NoFilters) {
                CachedTexture = null;
                iconMetaData.FrameIsShared = true;
                return SharedColorFrames.Get(this, viewOverlay, handle, iconMetaData, frame);
            }

            CachedTexture = FullRenderTexture(viewOverlay, handle, iconMetaData, frame);
            _cachedTextureOffset = TextureRenderOffset;
        }

        return CachedTexture?.Texture;
    }

    /// <summary>
    /// Cheaper <see cref="GetTexture"/> for sprites without an override, flick, filters, color matrix or alpha.
    /// Returns false if GetTexture has to be used instead.
    /// </summary>
    internal bool TryPlainFrame([NotNullWhen(true)] out Texture? frame) {
        frame = null;
        if (CachedTexture != null || !_cachedColorPlain || Appearance == null || DMI is not { } dmi)
            return false;

        var index = AnimationFrame;
        var moving = IsMoving;
        if (!ReferenceEquals(dmi.Description, _framesMemoDescription) || !ReferenceEquals(_iconState, _framesMemoState) ||
            moving != _framesMemoMoving || _direction != _framesMemoDirection) {
            _framesMemoDescription = dmi.Description;
            _framesMemoState = _iconState;
            _framesMemoMoving = moving;
            _framesMemoDirection = _direction;
            var movementState = moving ? dmi.GetMovementState(_iconState) : null;
            _framesMemo = (movementState ?? dmi.GetState(_iconState))?.GetFrames(_direction);
        }

        if (_framesMemo is not { Length: > 0 } frames)
            return false;

        frame = index >= 0 && index < frames.Length ? frames[index] : frames[0];
        _textureDirty = false;
        TextureRenderOffset = Vector2.Zero;
        return true;
    }

    private DMIParser.ParsedDMIDescription? _framesMemoDescription;
    private string? _framesMemoState;
    private bool _framesMemoMoving;
    private AtomDirection _framesMemoDirection;
    private AtlasTexture[]? _framesMemo;

    /// <summary>Whether the group's filtered texture only changes when its appearance does</summary>
    internal bool CanKeepFiltered(RendererMetaData group) =>
        (Appearance?.Filters.Length > 0 || !group.ColorMatrixToApply.Equals(ColorMatrix.Identity)) && !FiltersReadRenderSource();

    /// <summary>Applies this icon's filters to the group's texture. The caller returns it to the pool.</summary>
    internal IRenderTexture FilterGroup(DreamViewOverlay viewOverlay, DrawingHandleWorld handle, RendererMetaData group) =>
        FullRenderTexture(viewOverlay, handle, group, group.TextureOverride!)!;

    private bool FiltersReadRenderSource() {
        if (Appearance?.Filters is not { Length: > 0 } filters)
            return false;

        foreach (var filter in filters) {
            if (DreamViewOverlay.FilterRenderSource(filter) != null)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Icon frames drawn with a colour matrix and no filter, shared by all icons: the same frame, colour matrix and
    /// premultiplied flag give the same image. A frame not used for 120 drawn frames goes back to the pool.
    /// </summary>
    internal static class SharedColorFrames {
        private readonly record struct Key(Texture Frame, ColorMatrix Matrix, bool Premultiplied);

        private sealed class KeyComparer : IEqualityComparer<Key> {
            public bool Equals(Key a, Key b) {
                var m = b.Matrix;
                return ReferenceEquals(a.Frame, b.Frame) && a.Premultiplied == b.Premultiplied &&
                       a.Matrix.Equals(in m);
            }

            public int GetHashCode(Key k) =>
                HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(k.Frame), k.Matrix.GetHashCode(), k.Premultiplied);
        }

        // A frame on an atlas page (Slot), or a large one in its own target (Target)
        private sealed class Entry(IRenderTexture? target, FrameAtlas.Slot? slot, Vector2 offset, RenderTargetPool pool) {
            public readonly IRenderTexture? Target = target;
            public readonly FrameAtlas.Slot? Slot = slot;
            public readonly Vector2 Offset = offset;
            public readonly RenderTargetPool Pool = pool;
            public uint LastUsed;

            public Texture Texture => Slot?.Texture ?? Target!.Texture;

            public void Release() {
                if (Slot != null)
                    _atlas!.Return(Slot);
                else
                    Pool.Return(Target!);
            }
        }

        private static readonly Dictionary<Key, Entry> Entries = new(new KeyComparer());
        private static readonly List<Key> Old = new();
        private static uint _frame;
        private static FrameAtlas? _atlas;

        /// <summary>Off: each colour frame in its own render target (as before PERF-14), for tests</summary>
        public static bool UseAtlas = true;

        public static int Count => Entries.Count;

        public static Texture Get(DreamIcon icon, DreamViewOverlay overlay, DrawingHandleWorld handle, RendererMetaData meta, Texture frame) {
            var key = new Key(frame, meta.ColorMatrixToApply, meta.IsPlaneMaster || meta.HasRenderSource);
            if (!Entries.TryGetValue(key, out var entry)) {
                // No filters here: the image is the frame's size (FullRenderTexture with none gives the same)
                _atlas ??= new FrameAtlas(IoCManager.Resolve<IClyde>());
                var slot = UseAtlas && meta.TexelScale == 1 ? _atlas.Rent((Vector2i)frame.Size) : null;
                if (slot != null) {
                    icon.DrawColorFrame(handle, meta, frame, slot);
                    icon.TextureRenderOffset = Vector2.Zero;
                    entry = new Entry(null, slot, Vector2.Zero, icon.Pool);
                } else {
                    var target = icon.FullRenderTexture(overlay, handle, meta, frame);
                    entry = new Entry(target, null, icon.TextureRenderOffset, icon.Pool);
                }

                Entries.Add(key, entry);
            }

            entry.LastUsed = _frame;
            icon.TextureRenderOffset = entry.Offset;
            return entry.Texture;
        }

        /// <summary>All go: an icon file changed in place</summary>
        public static void Clear() {
            foreach (var entry in Entries.Values)
                entry.Release();
            Entries.Clear();
            _atlas?.FreeEmptyPages();
            SharedSmoothFrames.Clear();
        }

        /// <summary>End of a drawn map frame: frames unused for a while go back to the pool</summary>
        public static void EndFrame() {
            if (++_frame % 60 != 0)
                return;

            foreach (var (key, entry) in Entries) {
                if (_frame - entry.LastUsed > 120)
                    Old.Add(key);
            }

            foreach (var key in Old) {
                Entries.Remove(key, out var entry);
                SharedSmoothFrames.Drop(entry!.Texture);
                entry.Release();
            }

            Old.Clear();
        }
    }

    /// <summary>
    /// Bilinear copies (<see cref="DreamViewOverlay.SmoothForTransform"/>) of frames that do not change: icon frames
    /// and shared colour frames. All sprites with a transform share one copy per frame. Before, each drew its own copy
    /// each frame: 1500 turned explosions were 1500 render target passes a frame.
    /// </summary>
    internal static class SharedSmoothFrames {
        private sealed class Entry(IRenderTexture target, RenderTargetPool pool) {
            public readonly IRenderTexture Target = target;
            public readonly RenderTargetPool Pool = pool;
            public uint LastUsed;
        }

        private sealed class AtlasEntry(FrameAtlas.Slot slot) {
            public readonly FrameAtlas.Slot Slot = slot;
            public uint LastUsed;
        }

        private static readonly Dictionary<Texture, Entry> Entries = new(ReferenceEqualityComparer.Instance);
        private static readonly Dictionary<Texture, AtlasEntry> AtlasEntries = new(ReferenceEqualityComparer.Instance);
        private static FrameAtlas? _atlas;
        private static readonly List<Texture> Old = new();
        private static uint _frame;

        public static Texture Get(DreamViewOverlay overlay, RenderTargetPool pool, DrawingHandleWorld handle, Texture frame) {
            if (!Entries.TryGetValue(frame, out var entry)) {
                var target = pool.RentFiltered(frame.Size);
                overlay.DrawSmoothed(handle, frame, target);
                entry = new Entry(target, pool);
                Entries.Add(frame, entry);
            }

            entry.LastUsed = _frame;
            return entry.Target.Texture;
        }

        /// <summary>
        /// A copy on a page with others, so that turned sprites draw in one batch. Only for the pixel-art filter, which
        /// never reads past the frame's edge.
        /// </summary>
        /// <returns>Null if the frame is too large for a page</returns>
        public static Texture? GetInAtlas(DreamViewOverlay overlay, DrawingHandleWorld handle, Texture frame) {
            if (!DreamViewOverlay.ShipCuts)
                return null;
            if (!AtlasEntries.TryGetValue(frame, out var entry)) {
                _atlas ??= new FrameAtlas(IoCManager.Resolve<IClyde>(), filtered: true);
                if (_atlas.Rent(frame.Size) is not { } slot)
                    return null;
                overlay.DrawSmoothed(handle, frame, slot);
                entry = new AtlasEntry(slot);
                AtlasEntries.Add(frame, entry);
            }

            entry.LastUsed = _frame;
            return entry.Slot.Texture;
        }

        /// <summary>The source frame goes back to the pool: its copy goes too</summary>
        public static void Drop(Texture frame) {
            if (Entries.Remove(frame, out var entry))
                entry.Pool.Return(entry.Target);
            if (AtlasEntries.Remove(frame, out var atlasEntry))
                _atlas!.Return(atlasEntry.Slot);
        }

        public static void Clear() {
            foreach (var entry in Entries.Values)
                entry.Pool.Return(entry.Target);
            Entries.Clear();
            foreach (var entry in AtlasEntries.Values)
                _atlas!.Return(entry.Slot);
            AtlasEntries.Clear();
            _atlas?.FreeEmptyPages();
        }

        /// <summary>End of a drawn map frame: copies unused for a while go back to the pool</summary>
        public static void EndFrame() {
            if (++_frame % 60 != 0)
                return;

            foreach (var (key, entry) in Entries) {
                if (_frame - entry.LastUsed > 120)
                    Old.Add(key);
            }

            foreach (var (key, entry) in AtlasEntries) {
                if (_frame - entry.LastUsed > 120)
                    Old.Add(key);
            }

            foreach (var key in Old)
                Drop(key);
            Old.Clear();
        }
    }

    private RenderTargetPool Pool => renderTargetPool;

    private uint? _wantedAppearance;

    public void SetAppearance(uint? appearanceId, AtomDirection? parentDir = null, string? parentIconState = null) {
        // An appearance update doesn't stop running animations in BYOND: removing the shadow filter at the end of
        // TGMC's jump cut its fall short. They are rebased onto the new appearance once it loads instead.
        // ANIMATION_CONTINUE keeps its own handling: content like projectiles adjusts pixel offsets directly every
        // tick while a continue-flagged animate() glides them, so only those survive and nothing is rebased.
        if (_appearanceAnimations != null && _appearanceAnimations.Any(anim => (anim.Flags & AnimationFlags.AnimationContinue) != 0))
            _appearanceAnimations.RemoveAll(anim => (anim.Flags & AnimationFlags.AnimationContinue) == 0);
        LookChanged();

        // An appearance still on its way is dropped once another one is set (a toggle back to a known look stays)
        _wantedAppearance = appearanceId;
        var request = ++_appearanceRequest;
        if (appearanceId == null) {
            _iconWaitSince = null;
            _waitingAppearance = null;
            EndAppearanceAnimation(null);
            Appearance = null;
            return;
        }

        appearanceSystem.LoadAppearance(appearanceId.Value, appearance => {
            if (_wantedAppearance != appearance.MustGetId() || _disposed)
                return;

            _waitingAppearance = appearance;
            WhenIconsLoaded(appearance, request, () => {
                ApplyAppearance(appearance, parentDir, parentIconState);
                _appliedRequest = request;
            });
        });
    }

    /// <summary>A look that waits for its icon files (null when the newest look is on)</summary>
    private ImmutableAppearance? _waitingAppearance;

    /// <summary>
    /// glide_size of the newest look. A look that waits for its icon files still glides its atom: a new body walks
    /// before it is drawn, and the view (its eye) must glide with it.
    /// </summary>
    public float? GlideSize => _waitingAppearance?.GlideSize ?? Appearance?.GlideSize;

    /// <summary>False for animate_movement = NO_STEPS: the atom jumps to its new tile (newest look)</summary>
    public bool Glides => (_waitingAppearance ?? _appearance)?.AnimateMovement != 0;

    /// <summary>An animate() step is still to run</summary>
    public bool Animating => _appearanceAnimations is { Count: > 0 };

    /// <summary>
    /// When the short transform animation ends, like the one for putting an item on a table. Zero if there's none or
    /// if a longer one is turning it too.
    /// </summary>
    public TimeSpan ShortTurnEnd {
        get {
            if (_visSource != null)
                return _visSource.ShortTurnEnd;

            var end = TimeSpan.Zero;
            if (_appearanceAnimations == null)
                return end;
            foreach (var animation in _appearanceAnimations) {
                if ((animation.Vars & AnimatedVars.Transform) == 0)
                    continue;
                var sequence = animation.Sequence;
                if (sequence.Loops != 0 || sequence.End - sequence.Start > MaxShortTurn)
                    return TimeSpan.Zero;
                if (sequence.End > end)
                    end = sequence.End;
            }

            return end;
        }
    }

    private static readonly TimeSpan MaxShortTurn = TimeSpan.FromSeconds(1);

    /// <summary>It, or the vis_contents item it copies, has an animate() running</summary>
    public bool LookAnimates => Animating || _visSource?.Animating == true;

    /// <summary>The latest <see cref="SetAppearance"/> call: only its look is put on</summary>
    private int _appearanceRequest;

    /// <summary>The <see cref="SetAppearance"/> call whose look was put on last</summary>
    private int _appliedRequest;

    /// <summary>When the look began to wait for its icon files</summary>
    private TimeSpan? _iconWaitSince;

    private static readonly ISawmill IconSawmill = Logger.GetSawmill("opendream.icon");

    /// <summary>
    /// Puts on a look once the icon files of it, its overlays and underlays (and theirs) are loaded, so the atom shows
    /// whole: drawn as each file came, a new body built up over a second from its overlays. Until then the old look
    /// stays (or nothing is drawn). After opendream.icon_wait seconds the look goes on without the missing files.
    /// </summary>
    private void WhenIconsLoaded(ImmutableAppearance appearance, int request, Action apply) {
        var resources = IoCManager.Resolve<IDreamResourceManager>();
        List<int>? missing = null;
        var icon = (_visInherit & VisFlags.InheritIcon) != 0
            ? _visIcon
            : appearance.Icon ?? (appearance.IconState != null ? _parentIcon : null);
        MissingIcons(appearance, icon, resources, ref missing);
        var wait = missing == null ? 0 : IoCManager.Resolve<Robust.Shared.Configuration.IConfigurationManager>().GetCVar(OpenDreamShared.OpenDreamCVars.IconWait);
        if (missing == null || wait <= 0) {
            apply();
            return;
        }

        var now = gameTiming.RealTime;
        _iconWaitSince ??= now;
        var left = _iconWaitSince.Value + TimeSpan.FromSeconds(wait) - now;
        var pending = 1;
        var applied = false;

        void Done() {
            if (--pending > 0 || applied)
                return;

            applied = true;
            if (request == _appearanceRequest)
                apply();
        }

        // Downloads first: a file on disk loads at once (a big DMI in 10-60 ms), and the requests waited for those
        // loads (TGMC new body: 80 ms before the request of its made icon, T30)
        foreach (var id in missing.Where(resources.NeedsDownload).Concat(missing.Where(id => !resources.NeedsDownload(id))).ToList()) {
            pending++;
            resources.LoadResourceAsync<DMIResource>(id, _ => Done());
        }

        Done();
        if (applied)
            return;

        if (left <= TimeSpan.Zero) {
            applied = true;
            apply();
            return;
        }

        Robust.Shared.Timing.Timer.Spawn(left, () => {
            if (applied || request != _appearanceRequest)
                return;

            applied = true;
            IconSawmill.Warning($"Appearance {appearance.MustGetId()} drawn after {wait} s without icon files: {string.Join(", ", missing.Where(id => !resources.IsLoaded(id)))}");
            apply();
        });
    }

    private static void MissingIcons(ImmutableAppearance appearance, int? icon, IDreamResourceManager resources, ref List<int>? missing) {
        if (icon is { } id && !resources.IsLoaded(id))
            (missing ??= new()).Add(id);

        // As UpdateIcon: an overlay with an icon_state and no icon uses its parent's icon
        foreach (var overlay in appearance.Overlays)
            MissingIcons(overlay, overlay.Icon ?? (overlay.IconState != null ? icon : null), resources, ref missing);
        foreach (var underlay in appearance.Underlays)
            MissingIcons(underlay, underlay.Icon ?? (underlay.IconState != null ? icon : null), resources, ref missing);
    }

    private void ApplyAppearance(ImmutableAppearance appearance, AtomDirection? parentDir, string? parentIconState) {
        _iconWaitSince = null;
        _waitingAppearance = null;
        if (parentDir != null && appearance.InheritsDirection) {
            _direction = parentDir.Value;
        } else {
            _direction = appearance.Direction;
        }

        // BYOND only inherits an overlay's icon_state when it is also using
        // the parent's icon. An appearance with its own icon but no
        // icon_state should render that icon's default state instead of
        // trying to use the parent's state.
        _iconState = (appearance.Icon == null) ? appearance.IconState ?? parentIconState : appearance.IconState;
        if ((_visInherit & VisFlags.InheritDir) != 0)
            _direction = _visDir;
        if ((_visInherit & VisFlags.InheritIconState) != 0)
            _iconState = _visIconState;
        // Decided when the look is here: a new look waits, and the animate() calls of its tick can start first.
        // Not rebased, the end look became their base and the atom showed its end all along.
        if (_appearanceAnimations is { Count: > 0 } && _appearance != null &&
            !_appearanceAnimations.Any(anim => (anim.Flags & AnimationFlags.AnimationContinue) != 0))
            appearance = RebaseAnimations(appearance);
        // A new state's offsets are the newest end of offsets that add up (its tile changed with them)
        if (_additiveVars != AnimatedVars.None)
            _restLook = appearance;

        LookChanged();
        Appearance = appearance;
    }

    /// <summary>
    /// Keeps running animations going across an appearance update. Each step goes on to its own target for the vars it
    /// animates (those its target changes from the current base) and takes everything else from the new appearance,
    /// so a filter removed or a direction changed mid-jump shows at once without ending the jump.
    /// </summary>
    /// <returns>The new base appearance: the update, with the animated vars still at their animation start</returns>
    private ImmutableAppearance RebaseAnimations(ImmutableAppearance updated) {
        var oldBase = _appearance!;
        var newBase = updated.ToMutable();

        // A filter's animate() owns that one filter: the base keeps its start, the rest of the list is the update's.
        // The whole list was held, so a filter taken out stayed for the whole loop (TG-10).
        foreach (var animation in _appearanceAnimations!) {
            if ((animation.Vars & AnimatedVars.Filters) == 0 || FilterKey(animation.Tag) is not { } key)
                continue;
            var u = FilterIndex(updated.Filters, key);
            var o = FilterIndex(oldBase.Filters, key);
            if (u >= 0 && o >= 0)
                newBase.Filters[u] = oldBase.Filters[o];
        }

        List<int>? gone = null;
        for (var i = 0; i < _appearanceAnimations.Count; i++) {
            var animation = _appearanceAnimations[i];
            var filterKey = (animation.Vars & AnimatedVars.Filters) != 0 ? FilterKey(animation.Tag) : null;
            var vars = filterKey != null ? animation.Vars & ~AnimatedVars.Filters : animation.Vars;
            int u = -1, e = -1;
            if (filterKey != null) {
                u = FilterIndex(updated.Filters, filterKey);
                e = FilterIndex(animation.EndAppearance.Filters, filterKey);
                if (u < 0 || e < 0) { // The filter is gone: so is its animation
                    gone ??= new();
                    gone.Add(i);
                    continue;
                }
            }

            // An animated var the server has at another value than the sequence's end was set after the animate()
            if (animation.LastInSequence) {
                var setAfter = DiffVars(updated, animation.EndAppearance) & vars;
                if (filterKey != null && !DreamFilter.SameValues(updated.Filters[u], animation.EndAppearance.Filters[e]))
                    setAfter |= AnimatedVars.Filters;
                if (setAfter != AnimatedVars.None) {
                    _setAfterAnimate |= setAfter;
                    _setAfterAppearance = updated;
                }
            }

            var target = updated.ToMutable();
            CopyVars(vars, animation.EndAppearance, target);
            if (filterKey != null) {
                target.Filters.Clear();
                target.Filters.AddRange(newBase.Filters);
                target.Filters[u] = animation.EndAppearance.Filters[e];
            }

            CopyVars(vars, oldBase, newBase);

            _appearanceAnimations[i] = animation.WithEnd(new ImmutableAppearance(target, null));
        }

        if (gone != null) {
            for (var g = gone.Count - 1; g >= 0; g--)
                _appearanceAnimations.RemoveAt(gone[g]);
        }

        LookChanged();

        return new ImmutableAppearance(newBase, null);
    }

    /// <summary>The filter a filter's animate() runs on (its tag from the server: name, else index), or null</summary>
    private static string? FilterKey(string? tag) =>
        tag != null && tag.StartsWith("\u0001filter ", StringComparison.Ordinal) ? tag.Substring(8) : null;

    private static int FilterIndex(DreamFilter[] filters, string key) {
        for (var i = 0; i < filters.Length; i++) {
            if (filters[i].FilterName == key)
                return i;
        }

        if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) && index >= 0 &&
            index < filters.Length && filters[index].FilterName == null)
            return index;
        return -1;
    }

    /// <summary>
    /// An animated offset as whole pixels, to the nearest. BYOND cuts toward zero, but it draws on tick-aligned
    /// frames, so a step's end value shows for a frame. OD draws at any time: cut toward zero, a 1 px move never showed.
    /// </summary>
    private static Vector2i RoundToInt(Vector2 v) => new((int)MathF.Round(v.X), (int)MathF.Round(v.Y));

    /// <summary>The vars that differ between two appearances</summary>
    private static AnimatedVars DiffVars(ImmutableAppearance a, ImmutableAppearance b) {
        var vars = AnimatedVars.None;
        if (a.Direction != b.Direction) vars |= AnimatedVars.Direction;
        if (a.Icon != b.Icon) vars |= AnimatedVars.Icon;
        if (a.IconState != b.IconState) vars |= AnimatedVars.IconState;
        if (a.Invisibility != b.Invisibility) vars |= AnimatedVars.Invisibility;
        if (a.Maptext != b.Maptext) vars |= AnimatedVars.Maptext;
        if (a.Alpha != b.Alpha) vars |= AnimatedVars.Alpha;
        if (a.Color != b.Color) vars |= AnimatedVars.Color;
        if (!a.ColorMatrix.Equals(b.ColorMatrix)) vars |= AnimatedVars.ColorMatrix;
        if (!a.GlideSize.Equals(b.GlideSize)) vars |= AnimatedVars.GlideSize;
        if (!a.Layer.Equals(b.Layer)) vars |= AnimatedVars.Layer;
        if (a.MaptextSize != b.MaptextSize) vars |= AnimatedVars.MaptextSize;
        if (a.MaptextOffset != b.MaptextOffset) vars |= AnimatedVars.MaptextOffset;
        if (a.PixelOffset.X != b.PixelOffset.X) vars |= AnimatedVars.PixelX;
        if (a.PixelOffset.Y != b.PixelOffset.Y) vars |= AnimatedVars.PixelY;
        if (a.PixelOffset2.X != b.PixelOffset2.X) vars |= AnimatedVars.PixelW;
        if (a.PixelOffset2.Y != b.PixelOffset2.Y) vars |= AnimatedVars.PixelZ;
        if (!a.Transform.SequenceEqual(b.Transform)) vars |= AnimatedVars.Transform;
        if (!SameFilters(a.Filters, b.Filters)) vars |= AnimatedVars.Filters;
        return vars;
    }

    /// <summary>Copies the given vars from <paramref name="source"/></summary>
    private static void CopyVars(AnimatedVars vars, ImmutableAppearance source, MutableAppearance into) {
        if ((vars & AnimatedVars.Direction) != 0) into.Direction = source.Direction;
        if ((vars & AnimatedVars.Icon) != 0) into.Icon = source.Icon;
        if ((vars & AnimatedVars.IconState) != 0) into.IconState = source.IconState;
        if ((vars & AnimatedVars.Invisibility) != 0) into.Invisibility = source.Invisibility;
        if ((vars & AnimatedVars.Maptext) != 0) into.Maptext = source.Maptext;
        if ((vars & AnimatedVars.Alpha) != 0) into.Alpha = source.Alpha;
        if ((vars & AnimatedVars.Color) != 0) into.Color = source.Color;
        if ((vars & AnimatedVars.ColorMatrix) != 0) into.ColorMatrix = source.ColorMatrix;
        if ((vars & AnimatedVars.GlideSize) != 0) into.GlideSize = source.GlideSize;
        if ((vars & AnimatedVars.Layer) != 0) into.Layer = source.Layer;
        if ((vars & AnimatedVars.MaptextSize) != 0) into.MaptextSize = source.MaptextSize;
        if ((vars & AnimatedVars.MaptextOffset) != 0) into.MaptextOffset = source.MaptextOffset;
        if ((vars & AnimatedVars.PixelX) != 0) into.PixelOffset.X = source.PixelOffset.X;
        if ((vars & AnimatedVars.PixelY) != 0) into.PixelOffset.Y = source.PixelOffset.Y;
        if ((vars & AnimatedVars.PixelW) != 0) into.PixelOffset2.X = source.PixelOffset2.X;
        if ((vars & AnimatedVars.PixelZ) != 0) into.PixelOffset2.Y = source.PixelOffset2.Y;
        if ((vars & AnimatedVars.Transform) != 0) into.Transform = (float[])source.Transform.Clone();
        if ((vars & AnimatedVars.Filters) != 0) {
            into.Filters.Clear();
            into.Filters.AddRange(source.Filters);
        }
    }

    private static ImmutableAppearance WithVars(ImmutableAppearance appearance, AnimatedVars vars, ImmutableAppearance source) {
        if (vars == AnimatedVars.None)
            return appearance;

        var mutable = appearance.ToMutable();
        CopyVars(vars, source, mutable);
        return new ImmutableAppearance(mutable, null);
    }

    //three things to do here, chained animations, loops and parallel animations
    public void StartAppearanceAnimation(ImmutableAppearance endingAppearance, TimeSpan duration, AnimationEasing easing, int loops, AnimationFlags flags, int delay, bool chainAnim, string? tag, string? command, Action<string>? commandRunner, ImmutableAppearance? startAppearance = null) {
        _appearance = CalculateAnimatedAppearance(true); //Animation starts from the current animated appearance
        LookChanged();
        if (tag != null) {
            RemoveAppearanceAnimationsByTag(tag);
            flags |= AnimationFlags.AnimationParallel;
            chainAnim = true;
        }

        // No look to start from (the atom's appearance is not here yet and the event's start is not loaded): show
        // the end. The step threw on the null start, and the exception stopped the tick's whole state update.
        if (startAppearance == null && _appearance == null) {
            Appearance = endingAppearance;
            return;
        }

        var parallel = (flags & AnimationFlags.AnimationParallel) != 0;

        // A state at this animate()'s own end came with it: those vars were not set after the old animation
        if (_setAfterAppearance != null)
            _setAfterAnimate &= DiffVars(_setAfterAppearance, endingAppearance);
        // A new animate() ends the running ones first, so its start look is put on after their ends. TGMC moves a
        // slow projectile a tile, sets pixel_x back by the tile and animates it while the last glide still runs:
        // the old end was put over the start, so the ball jumped a tile at a time (T43).
        if (!chainAnim)
            EndAppearanceAnimation(null);

        var running = _appearanceAnimations is { Count: > 0 };
        // A chained step joins the last sequence while it still has steps; else it starts one, as a new animate()
        var chained = chainAnim && !parallel && running && _lastSequence != null &&
                      _appearanceAnimations!.Exists(a => a.Sequence == _lastSequence);

        // A new sequence starts from the vars at the animate() call. Vars set just before it in the same tick reach
        // the client only here (TGMC's teleports set transform and alpha, then animate).
        // The event runs after the state of its tick. When that state's look is on, it is newer than the start: only
        // the vars the steps change come from the start (a chained step adds its own), the rest from that look.
        // TGMC's radial slice gets its choice overlay after the animate(), and a projectile its invisibility 0: the
        // whole start look removed them until the next change of look (T20: choices blank until the hover).
        ImmutableAppearance? startLook = null;
        if (startAppearance != null && !chained && !running) {
            if (_appearance != null && _appliedRequest == _appearanceRequest) {
                startLook = startAppearance;
                Appearance = WithVars(_appearance, DiffVars(startAppearance, endingAppearance), startAppearance);
            } else {
                Appearance = startAppearance;
            }
        }

        // CurTime is the start of the tick, but the next frame draws at the next tick's time. BYOND shows that frame
        // about one frame of client.fps into the animation. Starting earlier makes /tg/ projectiles, which animate every
        // tick, finish early and stop until the next tick.
        var now = gameTiming.CurTime;
        if (gameTiming.InSimulation)
            now += gameTiming.TickPeriod - TimeSpan.FromTicks(Math.Min(FrameTicks, gameTiming.TickPeriod.Ticks / 2));
        TimeSpan start = now + TimeSpan.FromMilliseconds(delay * 100);

        _appearanceAnimations ??= new List<AppearanceAnimation>();
        AnimationSequence sequence;
        ImmutableAppearance from;
        if (chained) {
            sequence = _lastSequence!;
            start = sequence.End;
            var previous = _appearanceAnimations.FindLast(a => a.Sequence == sequence);
            // The step goes on from the last step's end as sent. After a rebase that end has the vars set after the
            // animate() calls: compared with it, such a var looked animated, and the step put back its old value
            // (TGMC's planet parallax layer, hidden in the tick of its scroll, was drawn in transit: T47).
            from = sequence.LastSentEnd ?? previous.EndAppearance;
            // A step chained to a tagged sequence has its tag: a stop by tag (a filter's animate()) ends all of it
            tag ??= previous.Tag;

            // Only one step of a sequence is its last
            var index = _appearanceAnimations.FindLastIndex(a => a.Sequence == sequence && a.LastInSequence);
            if (index >= 0)
                _appearanceAnimations[index] = _appearanceAnimations[index].NotLast();
        } else {
            // loop = N plays N passes (BYOND, scenes/animloop); 0 and no loop play one
            sequence = new AnimationSequence(start, loops > 0 ? loops - 1 : loops);
            from = startAppearance ?? _appearance!;
            sequence.StartLook = startLook;
            // A parallel sequence beside others starts its vars from the call; the base still held the old values
            if (parallel && running && startAppearance != null && _appearance != null)
                _appearance = WithVars(_appearance, DiffVars(startAppearance, endingAppearance), startAppearance);
        }

        _lastSequence = sequence;
        if (start + duration > sequence.End)
            sequence.End = start + duration;

        // The step changes the vars its animate() gave, not every var that differs from the base: a turn started
        // at pixel_x 0 held pixel_x there while a parallel slide moved it
        var vars = DiffVars(from, endingAppearance);
        // A filter's step sets its filter even with no change: tg's stasis ripple loop starts with a step to the
        // values it has. With no vars, the loop's next pass started from the last step's end and stood still.
        if (FilterKey(tag) != null)
            vars |= AnimatedVars.Filters;
        // A chained step's new vars also start at the animate() call (a fade after a grow: alpha 255 there)
        var added = vars & ~sequence.Vars;
        if (chained && sequence.StartLook != null && added != AnimatedVars.None && _appearance != null)
            _appearance = WithVars(_appearance, added, sequence.StartLook);
        sequence.Vars |= vars;
        sequence.LastSentEnd = endingAppearance;

        // An offset that another sequence animates now: the two add up from here (see _additiveVars)
        if ((vars & PixelVars) != AnimatedVars.None) {
            foreach (var other in _appearanceAnimations) {
                if (other.Sequence != sequence)
                    _additiveVars |= vars & other.Vars & PixelVars;
            }
        }

        _restLook = endingAppearance;
        _appearanceAnimations.Add(new AppearanceAnimation(start, duration, endingAppearance, easing, flags, delay, true, tag,
            command, commandRunner, vars, sequence) { FromPixel = from.PixelOffset, FromPixel2 = from.PixelOffset2 });
        LookChanged();
        // An animated offset moves the atom's box: the lookup tree must follow it, or an atom that starts out of the
        // view (a /tg/ supply pod falling in from far above) is never found to draw (DEV-50)
        if ((vars & PixelVars) != AnimatedVars.None && SizeOwner.IsValid())
            OwnerBoxAnimates?.Invoke(SizeOwner);
    }

    /// <summary>The opacity of the <see cref="SizeOwner"/> atom's appearance changed</summary>
    public static Action<EntityUid>? OwnerOpacityChanged;

    /// <summary>Length of a frame at client.fps</summary>
    public static long FrameTicks = TimeSpan.TicksPerSecond / 60;

    /// <summary>The atom of <see cref="SizeOwner"/> runs an animate() of its pixel offsets</summary>
    public static Action<EntityUid>? OwnerBoxAnimates;

    /// <summary>
    /// The box with the look now (an animation step), from the atom's place. The caller moves the atom in the lookup
    /// tree when it moved far enough (without its contents: a human's items cost ms each frame).
    /// </summary>
    public Box2? CurrentBox() {
        Box2? aabb = null;
        GetWorldAABB(Vector2.Zero, ref aabb);
        return aabb;
    }

    public void StopAppearanceAnimation(string? tag) {
        // animate(Object) alone: every animation jumps to its end; the vars set after it in the tick stay
        if (tag == null) {
            EndAppearanceAnimation(null);
            return;
        }

        _appearance = CalculateAnimatedAppearance(true);
        LookChanged();
        RemoveAppearanceAnimationsByTag(tag);
    }

    /// <summary>
    /// Ends the target appearance animation. If appearanceAnimation is null, ends all animations.
    /// </summary>
    /// <param name="appearanceAnimation">Animation to end</param>
    private void EndAppearanceAnimation(AppearanceAnimation? appearanceAnimation) {
        LookChanged();
        if (appearanceAnimation == null) {
            if (_appearanceAnimations?.Count > 0 && _appearance != null) {
                // Each animated var at the end of its sequence: the last step last (a loop's steps are in the list in
                // pass order, so its first step could come last), then the vars the server set after the animate()
                var end = _appearance.ToMutable();
                foreach (var animation in _appearanceAnimations) {
                    if (!animation.LastInSequence)
                        CopyVars(animation.Vars, animation.EndAppearance, end);
                }

                foreach (var animation in _appearanceAnimations) {
                    if (animation.LastInSequence)
                        CopyVars(animation.Vars, animation.EndAppearance, end);
                }

                if (_additiveVars != AnimatedVars.None && _restLook != null)
                    CopyVars(_additiveVars, _restLook, end);
                if (_setAfterAppearance != null)
                    CopyVars(_setAfterAnimate, _setAfterAppearance, end);

                _appearanceAnimations.Clear();
                Appearance = new ImmutableAppearance(end, null);
            }

            _appearanceAnimations?.Clear();
            _additiveVars = AnimatedVars.None;
            _setAfterAnimate = AnimatedVars.None;
            _setAfterAppearance = null;
            return;
        }

        if (_appearanceAnimations != null && _appearanceAnimations.Contains(appearanceAnimation.Value)) {
            // Only its own vars: the whole end appearance put back the vars other running sequences changed
            if (_appearance != null)
                _appearance = WithVars(_appearance, appearanceAnimation.Value.Vars, appearanceAnimation.Value.EndAppearance);
            _appearanceAnimations.Remove(appearanceAnimation.Value);
        }
    }

    private void RemoveAppearanceAnimationsByTag(string tag) {
        if (_appearanceAnimations == null)
            return;

        _appearanceAnimations.RemoveAll(animation => animation.Tag == tag);
        LookChanged();
    }

    /// <summary>
    /// PERF-16 count (probe "keepcount"): the base look, and whether the icon changes by itself (an animate() runs,
    /// the movement state shows, the icon state has more than one frame)
    /// </summary>
    internal (ImmutableAppearance? Look, bool Animating, bool StructureAnimates, bool Moving, bool AnimatedState) KeepInfo() {
        var animating = _appearanceAnimations is { Count: > 0 };
        // Vars that change which sprites there are or what they show beyond a frame index: icon, icon_state,
        // invisibility, maptext, filters. The others (offsets, colour, alpha, transform, dir, layer) are values.
        var structure = false;
        if (animating) {
            const AnimatedVars structureVars = AnimatedVars.Icon | AnimatedVars.IconState | AnimatedVars.Invisibility |
                                               AnimatedVars.Maptext | AnimatedVars.MaptextSize | AnimatedVars.Filters;
            foreach (var animation in _appearanceAnimations!) {
                if ((animation.Vars & structureVars) != 0)
                    structure = true;
            }
        }

        var animatedState = false;
        if (DMI != null && _appearance != null && !_animationComplete) {
            var state = CurrentParsedState(out _);
            animatedState = state != null && state.GetFrames(_direction).Length > 1;
        }

        return (_appearance, animating, structure, IsMoving, animatedState);
    }

    /// <summary>
    /// True when the box of this icon or of one of its under/overlays (as <see cref="GetWorldAABB"/> makes them)
    /// meets the view. Stops at the first one: a /tg/ human in view needs one box, not the union of 20-30.
    /// </summary>
    public bool AnyBoxMeets(Vector2 worldPos, in Box2 view) {
        if (DMI != null && Appearance != null) {
            var size = DMI.IconSize / (float)interfaceManager.IconSize;
            worldPos += Appearance.TotalPixelOffset / (float)interfaceManager.IconSize;
            if (view.Intersects(Box2.CenteredAround(worldPos, size)))
                return true;
        }

        foreach (DreamIcon underlay in Underlays) {
            if (underlay.AnyBoxMeets(worldPos, view))
                return true;
        }

        foreach (DreamIcon overlay in Overlays) {
            if (overlay.AnyBoxMeets(worldPos, view))
                return true;
        }

        return false;
    }

    public void GetWorldAABB(Vector2 worldPos, ref Box2? aabb) {
        // No world icon size yet (no client info): no box. A NaN box kept the atom out of the lookup tree (MISC-46).
        if (interfaceManager.IconSize <= 0)
            return;

        if (DMI != null && Appearance != null) {
            var size = DMI.IconSize / (float)interfaceManager.IconSize;
            var pixelOffset = Appearance.TotalPixelOffset / (float)interfaceManager.IconSize;

            worldPos += pixelOffset;

            var thisAABB = Box2.CenteredAround(worldPos, size);
            aabb = aabb?.Union(thisAABB) ?? thisAABB;
        }

        foreach (DreamIcon underlay in Underlays) {
            underlay.GetWorldAABB(worldPos, ref aabb);
        }

        foreach (DreamIcon overlay in Overlays) {
            overlay.GetWorldAABB(worldPos, ref aabb);
        }
    }

    /// <summary>Test probe "status": AnimationFrame reads, and those of an icon with more than one frame</summary>
    public static long AnimationReads, AnimationReadsMulti;

    /// <summary>Test probe "loopframes on|off|get": looping frames of the one clock taken from another icon this
    /// frame, and worked out (PERF-47)</summary>
    public static bool ShareLoopFrames = true;
    public static long LoopFramesShared, LoopFramesWorked;
    // Main thread only (UpdateAnimation is never run on a worker)
    private static readonly Dictionary<DMIParser.ParsedDMIFrame[], (TimeSpan Time, int Frame)> LoopFrames =
        new(ReferenceEqualityComparer.Instance);

    private static TimeSpan SequenceDuration(DMIParser.ParsedDMIFrame[] frames) {
        var total = TimeSpan.Zero;
        foreach (var frame in frames)
            total += frame.Delay;
        return total;
    }

    /// <summary>The frame of a looping state on the one clock at <paramref name="now"/>; -1 for no time</summary>
    private static int LoopFrameAt(DMIParser.ParsedDMIFrame[] frames, TimeSpan now) {
        var sequenceDuration = SequenceDuration(frames);
        if (sequenceDuration.Ticks <= 0)
            return -1;

        var elapsed = now < TimeSpan.Zero ? TimeSpan.Zero : now;
        var durationDiff = new TimeSpan(elapsed.Ticks % sequenceDuration.Ticks);
        var frame = 0;
        while (durationDiff >= frames[frame].Delay && frames[frame].Delay.Ticks > 0) {
            durationDiff -= frames[frame].Delay;
            frame++;
            if (frame == frames.Length)
                frame = 0;
        }

        return frame;
    }

    private void UpdateAnimation() {
        AnimationReads++;
        if(DMI == null || Appearance == null || _animationComplete)
            return;

        DMIParser.ParsedDMIState? dmiState = CurrentParsedState(out var movement);
        if(dmiState == null)
            return;
        DMIParser.ParsedDMIFrame[] frames = dmiState.GetFrames(_direction);

        if (frames.Length <= 1) return;
        AnimationReadsMulti++;

        var oldFrame = _animationFrame;
        // A looping state on the one clock of all atoms (BYOND: a looping state of an atom shows the same frame on all
        // of them): the frame depends only on the frames and the time, so it is worked out once a frame for all icons
        // that show these frames now (PERF-47)
        if (dmiState.Loop && !movement && AnimationClockGlobal && ShareLoopFrames) {
            var now = gameTiming.CurTime;
            if (LoopFrames.TryGetValue(frames, out var shared) && shared.Time == now) {
                LoopFramesShared++;
            } else {
                shared = (now, LoopFrameAt(frames, now));
                LoopFrames[frames] = shared;
                LoopFramesWorked++;
            }

            if (shared.Frame < 0)
                return;
            _animationFrame = shared.Frame;
            if (oldFrame != _animationFrame)
                DirtyTexture();
            return;
        }

        var sequenceDuration = SequenceDuration(frames);
        if (sequenceDuration.Ticks <= 0)
            return;

        var elapsed = gameTiming.CurTime - (movement ? MovementClockStart
            : dmiState.Loop && AnimationClockGlobal ? TimeSpan.Zero : AnimationClockStart);
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;

        var durationDiff = dmiState.Loop
            ? new TimeSpan(elapsed.Ticks % sequenceDuration.Ticks)
            : elapsed;
        var noLoop = !dmiState.Loop;

        _animationFrame = 0;
        while (durationDiff >= frames[_animationFrame].Delay && frames[_animationFrame].Delay.Ticks > 0) {
            durationDiff -= frames[_animationFrame].Delay;

            _animationFrame++;

            if (noLoop && _animationFrame == frames.Length - 1) {
                _animationComplete = true;
                break;
            } else if (_animationFrame == frames.Length)
                _animationFrame = 0;
        }

        if (oldFrame != _animationFrame)
            DirtyTexture();
    }

    private const float BackOvershoot = 1.70158f;

    /// <summary>Each easing's curve with a fast start and slow finish (its EASE_OUT shape), for 0 &lt;= t &lt;= 1</summary>
    private static float EaseOutCurve(AnimationEasing curve, float timeFactor) {
        float factor = 0;
        switch (curve) {
            case AnimationEasing.Linear:
                factor = timeFactor;
                break;
            case AnimationEasing.Sine:
                factor = MathF.Sin(timeFactor * MathF.PI / 2);
                break;
            case AnimationEasing.Circular:
                factor = MathF.Sqrt(1 - MathF.Pow(1 - timeFactor, 2));
                break;
            case AnimationEasing.Cubic:
                factor = 1 - MathF.Pow(1-timeFactor, 3);
                break;
            case AnimationEasing.Bounce: //https://stackoverflow.com/questions/25249829/bouncing-ease-equation-in-c-sharp great match for byond behaviour
                float bounce = timeFactor*2.75f;
                if(bounce<1)
                    factor = MathF.Pow(bounce, 2);
                else if(bounce<2) {
                    bounce -= 1.5f;
                    factor = MathF.Pow(bounce, 2)+ 0.75f;
                } else if(bounce<2.5) {
                    bounce -= 2.25f;
                    factor = MathF.Pow(bounce, 2) + 0.9375f;
                } else {
                    bounce -= 2.625f;
                    factor = MathF.Pow(bounce, 2) + 0.984375f;
                }

                break;
            case AnimationEasing.Elastic: //http://www.java2s.com/example/csharp/system/easing-equation-function-for-an-elastic-exponentially-decaying-sine-w.html with d=1, s=pi/2, c=2, b = -1
                factor = MathF.Pow(2, -10 * timeFactor) * MathF.Sin((timeFactor - MathF.PI/2.0f) * (2.0f*MathF.PI/0.3f)) + 1.0f;
                break;
            case AnimationEasing.Back: // Penner's back-out, measured in BYOND (scenes/easing)
                factor = 1 + (BackOvershoot + 1) * MathF.Pow(timeFactor - 1, 3) + BackOvershoot * MathF.Pow(timeFactor - 1, 2);
                break;
            case AnimationEasing.Quad:
                factor = 1 - MathF.Pow(1-timeFactor,2);
                break;
            case AnimationEasing.Jump: // EASE_OUT jumps at the start, EASE_IN at the end
                factor = (timeFactor > 0) ? 1 : 0;
                break;
        }

        return factor;
    }

    /// <summary>The part of a step's time that has gone, 0 to 1</summary>
    private static float TimeFactor(AppearanceAnimation animation, TimeSpan now) {
        var animationDurationTicks = Math.Max(animation.Duration.Ticks, 1);
        return Math.Clamp((float)(now - animation.Start).Ticks / animationDurationTicks, 0.0f, 1.0f);
    }

    private static float EasedFactor(AnimationEasing easing, float timeFactor) {
        // The easing type and its EASE_IN/EASE_OUT flags share one value; switching on all of it matched no
        // curve for e.g. CIRCULAR_EASING|EASE_OUT, so the animation snapped instead of moving (TGMC's jump)
        var curve = easing & ~(AnimationEasing.EaseIn | AnimationEasing.EaseOut);
        var easeIn = (easing & AnimationEasing.EaseIn) != 0;
        var easeOut = (easing & AnimationEasing.EaseOut) != 0;
        // With no flag, BYOND eases both ends, except for the curves made for the end
        if (!easeIn && !easeOut) {
            easeOut = true;
            easeIn = curve is not (AnimationEasing.Bounce or AnimationEasing.Elastic or AnimationEasing.Jump);
        }

        if (easeIn && easeOut && curve == AnimationEasing.Back && timeFactor < 0.5f) { // BYOND: Penner's back-in-out first half, then the plain back-out
            const float s = BackOvershoot * 1.525f;
            var t2 = timeFactor * 2;
            return t2 * t2 * ((s + 1) * t2 - s) / 2;
        }

        if (easeIn && easeOut) // in, then out
            return timeFactor < 0.5f
                ? (1 - EaseOutCurve(curve, 1 - timeFactor * 2)) / 2
                : 0.5f + EaseOutCurve(curve, timeFactor * 2 - 1) / 2;
        if (easeIn) // the curve mirrored: slow start, fast finish
            return 1 - EaseOutCurve(curve, 1 - timeFactor);
        return EaseOutCurve(curve, timeFactor);
    }

    private const AnimatedVars PixelVars = AnimatedVars.PixelX | AnimatedVars.PixelY | AnimatedVars.PixelW | AnimatedVars.PixelZ;

    /// <summary>
    /// Pixel offsets that two or more sequences animate at once, and the look with their values when all end (the
    /// newest end or state). BYOND adds the change of each parallel sequence. /tg/ projectiles animate once for each
    /// tile crossed in a tick (PARALLEL | CONTINUE) and move the offsets back a tile between the calls. OD drew the
    /// step that ended last at its end, with the offsets of the tile before: 28-30 px off the line (MISC-34).
    /// </summary>
    private AnimatedVars _additiveVars;
    private ImmutableAppearance? _restLook;

    /// <summary>Each additive offset: its value at the end, less what each sequence has still to move</summary>
    private void ApplyAdditiveOffsets(MutableAppearance into) {
        var rest = _restLook!;
        Vector2 sum = rest.PixelOffset, sum2 = rest.PixelOffset2;
        HashSet<AnimationSequence> seen = new();
        foreach (var animation in _appearanceAnimations!) {
            if ((animation.Vars & _additiveVars) == 0 || !seen.Add(animation.Sequence))
                continue;

            // A step not started yet has all of its move still to go
            var factor = gameTiming.CurTime < animation.Start ? 0f : EasedFactor(animation.Easing, TimeFactor(animation, gameTiming.CurTime));
            var last = animation.Sequence.LastSentEnd ?? animation.EndAppearance;
            var now = Vector2.Lerp(animation.FromPixel, animation.EndAppearance.PixelOffset, factor);
            var now2 = Vector2.Lerp(animation.FromPixel2, animation.EndAppearance.PixelOffset2, factor);
            if ((animation.Vars & AnimatedVars.PixelX) != 0) sum.X += now.X - last.PixelOffset.X;
            if ((animation.Vars & AnimatedVars.PixelY) != 0) sum.Y += now.Y - last.PixelOffset.Y;
            if ((animation.Vars & AnimatedVars.PixelW) != 0) sum2.X += now2.X - last.PixelOffset2.X;
            if ((animation.Vars & AnimatedVars.PixelZ) != 0) sum2.Y += now2.Y - last.PixelOffset2.Y;
        }

        var offset = RoundToInt(sum);
        var offset2 = RoundToInt(sum2);
        if ((_additiveVars & AnimatedVars.PixelX) != 0) into.PixelOffset.X = offset.X;
        if ((_additiveVars & AnimatedVars.PixelY) != 0) into.PixelOffset.Y = offset.Y;
        if ((_additiveVars & AnimatedVars.PixelW) != 0) into.PixelOffset2.X = offset2.X;
        if ((_additiveVars & AnimatedVars.PixelZ) != 0) into.PixelOffset2.Y = offset2.Y;
    }

    /// <summary>Additive offsets that no step animates now go back to one sequence at a time, from their end value</summary>
    private void EndAdditiveOffsets() {
        LookChanged();
        var still = AnimatedVars.None;
        foreach (var animation in _appearanceAnimations!)
            still |= animation.Vars;

        var done = _additiveVars & ~still;
        if (done == AnimatedVars.None)
            return;

        if (_appearance != null)
            _appearance = WithVars(_appearance, done, _restLook!);
        _additiveVars &= ~done;
    }

    // The set of sequences with a step this frame (one per frame and thread: the draw is on the main thread)
    private static readonly HashSet<AnimationSequence> BusySequences = new();
    private ImmutableAppearance? _animatedLookBase;
    private bool _animatedLookFiltersShared;

    /// <summary>Animated looks used again: the values did not change since the last one (test probe)</summary>
    public static long AnimatedLooksKept;

    /// <param name="exact">Don't step, a new animation starts from here</param>
    private ImmutableAppearance? CalculateAnimatedAppearance(bool exact = false) {
        if (_appearanceAnimations == null || _appearanceAnimations.Count == 0 || _appearance == null) {
            if (_additiveVars != AnimatedVars.None && _appearanceAnimations != null)
                EndAdditiveOffsets();
            _animatedAppearance = null; //null it if _appearanceAnimations is empty
            return _appearance;
        }

        var now = gameTiming.CurTime;
        // A gliding atom is drawn every frame anyway, so its animations don't have to wait for a step
        var stepped = AnimationStepTicks > 0 && !exact && !IsMoving;
        var stepTime = stepped ? new TimeSpan(now.Ticks - now.Ticks % AnimationStepTicks) : now;
        if (stepped && _animatedLookHolds && _animatedLook != null && _animatedLookVersion == _lookVersion && _animatedLookStep == stepTime)
            return _animatedLook;

        _textureDirty = true; //if we have animations, we need to recalculate the texture
        if (_animatedLook != null && _animatedLookVersion == _lookVersion && _animatedLookTime == now)
            return _animatedLook;

        // The last frame's copy of the same base: only the vars an animation can change go back to the base
        if (_animatedAppearance != null && ReferenceEquals(_animatedBase, _appearance)) {
            ResetAnimatedVars(_appearance, _animatedAppearance, _animatedFilters);
        } else {
            _animatedAppearance = _appearance.ToMutable();
            AnimatedLookCopies++;
            _animatedBase = _appearance;
        }

        var filtersTouched = false;
        var appearanceBase = _appearance;
        List<AppearanceAnimation>? toRemove = null;
        List<AppearanceAnimation>? toReAdd = null;
        // A kept set (PERF-16: a new one each frame was a quarter of the animated looks' garbage)
        var busy = BusySequences;
        busy.Clear();
        var holds = stepped;
        for(int i = 0; i < _appearanceAnimations.Count; i++) {
            AppearanceAnimation animation = _appearanceAnimations[i];
            // One step of each sequence at a time, the first in the list. A step of a parallel sequence after the
            // first was not parallel itself, so it stopped all steps after it (a jitter beside a turn).
            var time = stepTime;
            if ((animation.Vars & PixelVars) != 0) { // Moving things stay smooth, and only change on whole pixels
                holds = false;
                time = now;
            }

            if (_appearanceAnimations.Count > 1 && !busy.Add(animation.Sequence))
                continue;
            if (time < animation.Start) // Not started: at factor 0 it put back the base over a running step
                continue;

            var timeFactor = TimeFactor(animation, time);
            var factor = EasedFactor(animation.Easing, timeFactor);

            var endAppearance = animation.EndAppearance;
            var vars = animation.Vars;

            //non-smooth animations
            /*
            dir
            icon
            icon_state
            invisibility
            maptext
            suffix
            */

            if ((vars & AnimatedVars.Direction) != 0)
                _animatedAppearance.Direction = endAppearance.Direction;
            if ((vars & AnimatedVars.Icon) != 0)
                _animatedAppearance.Icon = endAppearance.Icon;
            if ((vars & AnimatedVars.IconState) != 0)
                _animatedAppearance.IconState = endAppearance.IconState;
            if ((vars & AnimatedVars.Invisibility) != 0)
                _animatedAppearance.Invisibility = endAppearance.Invisibility;
            if ((vars & AnimatedVars.Maptext) != 0)
                _animatedAppearance.Maptext = endAppearance.Maptext;

            /* TODO suffix
            if (endAppearance.Suffix != _appearance.Suffix)
                appearance.Suffix = endAppearance.Suffix;
            */

            //smooth animation properties
            /*
            alpha
            color
            glide_size
            infra_luminosity
            layer
            maptext_width, maptext_height, maptext_x, maptext_y
            luminosity
            pixel_x, pixel_y, pixel_w, pixel_z
            transform
            */

            if ((vars & AnimatedVars.Alpha) != 0) {
                _animatedAppearance.Alpha = (byte)Math.Clamp(((1-factor) * _appearance.Alpha) + (factor * endAppearance.Alpha), 0, 255);
            }

            if ((vars & AnimatedVars.Color) != 0) {
                // Colours are raw sRGB values, as BYOND mixes them. A Color.FromSrgb here made each colour on the way
                // much darker (TGMC's purple teleports went near black)
                _animatedAppearance.Color = new Color(
                    Math.Clamp(((1-factor) * _appearance.Color.R) + (factor * endAppearance.Color.R), 0, 1),
                    Math.Clamp(((1-factor) * _appearance.Color.G) + (factor * endAppearance.Color.G), 0, 1),
                    Math.Clamp(((1-factor) * _appearance.Color.B) + (factor * endAppearance.Color.B), 0, 1),
                    Math.Clamp(((1-factor) * _appearance.Color.A) + (factor * endAppearance.Color.A), 0, 1)
                );
            }

            if ((vars & AnimatedVars.ColorMatrix) != 0) {
                ColorMatrix.Interpolate(in _appearance.ColorMatrix, in endAppearance.ColorMatrix, factor, out _animatedAppearance.ColorMatrix);
            }

            if ((vars & AnimatedVars.GlideSize) != 0) {
                _animatedAppearance.GlideSize = ((1-factor) * _appearance.GlideSize) + (factor * endAppearance.GlideSize);
            }

            /* TODO infraluminosity
            if (endAppearance.InfraLuminosity != _appearance.InfraLuminosity) {
                appearance.InfraLuminosity = ((1-factor) * _appearance.InfraLuminosity) + (factor * endAppearance.InfraLuminosity);
            }
            */

            if ((vars & AnimatedVars.Layer) != 0) {
                _animatedAppearance.Layer = ((1-factor) * _appearance.Layer) + (factor * endAppearance.Layer);
            }

            /* TODO luminosity
            if (endAppearance.Luminosity != _appearance.Luminosity) {
                appearance.Luminosity = ((1-factor) * _appearance.Luminosity) + (factor * endAppearance.Luminosity);
            }
            */

            if ((vars & AnimatedVars.MaptextSize) != 0) {
                Vector2 startingOffset = _appearance.MaptextSize;
                Vector2 newMaptextSize = Vector2.Lerp(startingOffset, endAppearance.MaptextSize, factor);

                _animatedAppearance.MaptextSize = RoundToInt(newMaptextSize);
            }

            if ((vars & AnimatedVars.MaptextOffset) != 0) {
                Vector2 startingOffset = _appearance.MaptextOffset;
                Vector2 newMaptextOffset = Vector2.Lerp(startingOffset, endAppearance.MaptextOffset, factor);

                _animatedAppearance.MaptextOffset = RoundToInt(newMaptextOffset);
            }

            if ((vars & (AnimatedVars.PixelX | AnimatedVars.PixelY)) != 0) {
                var offset = RoundToInt(Vector2.Lerp(_appearance.PixelOffset, endAppearance.PixelOffset, factor));
                if ((vars & AnimatedVars.PixelX) != 0)
                    _animatedAppearance.PixelOffset.X = offset.X;
                if ((vars & AnimatedVars.PixelY) != 0)
                    _animatedAppearance.PixelOffset.Y = offset.Y;
            }

            if ((vars & (AnimatedVars.PixelW | AnimatedVars.PixelZ)) != 0) {
                var offset = RoundToInt(Vector2.Lerp(_appearance.PixelOffset2, endAppearance.PixelOffset2, factor));
                if ((vars & AnimatedVars.PixelW) != 0)
                    _animatedAppearance.PixelOffset2.X = offset.X;
                if ((vars & AnimatedVars.PixelZ) != 0)
                    _animatedAppearance.PixelOffset2.Y = offset.Y;
            }

            if ((vars & AnimatedVars.Transform) != 0) {
                InterpolateTransform(_appearance.Transform, endAppearance.Transform, factor,
                    (animation.Flags & AnimationFlags.AnimationLinearTransform) != 0, _animatedAppearance.Transform);
            }

            // animate() of a filter: each filter goes from its start to its end vars. Only the ones that change, so
            // two filter animations of one atom both show.
            if ((vars & AnimatedVars.Filters) != 0) {
                var from = _appearance.Filters;
                var to = endAppearance.Filters;
                if (!filtersTouched || from.Length != to.Length) {
                    _animatedAppearance.Filters.Clear();
                    _animatedAppearance.Filters.AddRange(from.Length == to.Length ? from : to);
                }

                filtersTouched = true;
                if (from.Length == to.Length && _animatedAppearance.Filters.Count == to.Length) {
                    for (var f = 0; f < to.Length; f++) {
                        if (!DreamFilter.SameValues(from[f], to[f]))
                            _animatedAppearance.Filters[f] = DreamFilter.Interpolate(from[f], to[f], factor);
                    }
                }
            }

            if (timeFactor >= 1f) {
                if (animation.Command != null)
                    animation.CommandRunner?.Invoke(animation.Command);

                toRemove ??= new();
                toRemove.Add(animation);
                var sequence = animation.Sequence;
                if (sequence.Loops != 0) { //add it back to the list with the times updated
                    if(sequence.Loops != -1 && animation.LastInSequence)
                        sequence.Loops -= 1;
                    toReAdd ??= new();
                    // One pass later. From the end of the list instead, a sequence's first step with ANIMATION_PARALLEL
                    // (TGMC's SpinAnimation) ran beside its own last step, and the spin went back and forth.
                    toReAdd.Add(animation.At(animation.Start + (sequence.End - sequence.Start)));
                }
            }
        }

        if (_additiveVars != AnimatedVars.None && _restLook != null)
            ApplyAdditiveOffsets(_animatedAppearance);

        if(toRemove != null)
            foreach (AppearanceAnimation animation in toRemove) {
                EndAppearanceAnimation(animation);
            }

        if(toReAdd != null)
            foreach (AppearanceAnimation animation in toReAdd) {
                _appearanceAnimations.Add(animation);
            }

        if (_additiveVars != AnimatedVars.None)
            EndAdditiveOffsets();

        if (_appearanceAnimations.Count == 0) {
            // All done: the vars set after the animate() hold, as on the server
            if (_setAfterAppearance != null) {
                _appearance = WithVars(_appearance, _setAfterAnimate, _setAfterAppearance);
                CopyVars(_setAfterAnimate, _setAfterAppearance, _animatedAppearance);
                filtersTouched |= (_setAfterAnimate & AnimatedVars.Filters) != 0;
            }

            _setAfterAnimate = AnimatedVars.None;
            _setAfterAppearance = null;
        }

        // The end of a step is shown for one frame, then the next step or pass has already begun
        _animatedLookHolds = holds && toRemove == null;
        _animatedLookStep = stepTime;
        _animatedFilters = filtersTouched;
        // The same values as the last look of the same base (a step that holds, a time-0 step done): that look again,
        // not a new one each frame (PERF-16). Caches compare looks by reference: it is the same look, so that is right.
        if (_animatedLook != null && ReferenceEquals(_animatedLookBase, appearanceBase) &&
            _animatedLookFiltersShared == !filtersTouched && _animatedLook.EqualsMutable(_animatedAppearance)) {
            AnimatedLooksKept++;
            _animatedLookTime = now;
            _animatedLookVersion = _lookVersion;
            return _animatedLook;
        }

        AnimatedLooksMade++;
        // The lists are those of the base: shared, not copied. One of the very few times it's okay to do this.
        _animatedLook = new(_animatedAppearance, null, appearanceBase, !filtersTouched);
        _animatedLookBase = appearanceBase;
        _animatedLookFiltersShared = !filtersTouched;
        _animatedLookTime = now;
        _animatedLookVersion = _lookVersion;
        return _animatedLook;
    }

    private void UpdateIcon() {
        IconUpdates++;
        BumpTree();
        DirtyTexture();

        if (Appearance == null) {
            DMI = null;
            return;
        }

        // BYOND draws an overlay with no icon, such as a text overlay, with its parent's icon
        var icon = (_visInherit & VisFlags.InheritIcon) != 0
            ? _visIcon
            : Appearance.Icon ?? (Appearance.IconState != null ? _parentIcon : null);
        _effectiveIcon = icon;
        // The icon animation starts again only for a new icon or icon_state. Other changes (opacity, name, overlays)
        // keep it going, as BYOND (scenes/animrestart: a /tg/ airlock sets opacity while "opening" plays).
        var first = !_animationKeySet;
        var restart = first || _animationIcon != icon || _animationIconState != _iconState;
        _animationKeySet = true;
        _animationIcon = icon;
        _animationIconState = _iconState;
        if (restart)
            _animationGlobal = first;
        if (icon == null) {
            DMI = null;
            if (restart)
                _animationStartTime = AnimationNow;
        } else {
            IoCManager.Resolve<IDreamResourceManager>().LoadResourceAsync<DMIResource>(icon.Value, dmi => {
                if (dmi.Id != _effectiveIcon || _disposed) return; //Icon changed while resource was loading
                DMI = dmi;
                dmi.OnUpdateCallbacks.Add(this);
                if (!restart)
                    return;

                _animationFrame = 0;
                _animationComplete = false;
                _animationStartTime = AnimationNow;
            });
        }

        OverlayIconsMade += RebuildLayer(ref _overlays, Appearance.Overlays);
        OverlayIconsMade += RebuildLayer(ref _underlays, Appearance.Underlays);
    }

    /// <summary>
    /// The overlay (or underlay) icons for the looks of a new look. An icon of the old list with the same look made
    /// with the same parent dir, icon_state and icon is kept: a /tg/ blast's thousands of new looks a frame (alpha,
    /// colour, a fire overlay) made all of an atom's 20-30 overlay icons again (PERF-44: GC pauses). Returns those made.
    /// </summary>
    private int RebuildLayer(ref List<DreamIcon>? list, ImmutableAppearance[] looks) {
        if (looks.Length == 0 && list == null)
            return 0;

        list ??= new();
        var made = 0;
        for (var i = 0; i < looks.Length; i++) {
            var id = looks[i].MustGetId();
            var found = -1;
            for (var j = i; j < list.Count; j++) {
                if (Reusable(list[j], id)) {
                    found = j;
                    break;
                }
            }

            if (found >= 0) {
                if (found != i)
                    (list[i], list[found]) = (list[found], list[i]);
                continue;
            }

            var icon = new DreamIcon(renderTargetPool, interfaceManager, gameTiming, clyde, appearanceSystem, id,
                _direction, _iconState, _effectiveIcon) {
                _clockParent = this
            };
            made++;
            if (i < list.Count)
                list.Insert(i, icon);
            else
                list.Add(icon);
        }

        for (var k = list.Count - 1; k >= looks.Length; k--) {
            list[k].Dispose();
            list.RemoveAt(k);
        }

        return made;
    }

    private bool Reusable(DreamIcon icon, uint id) =>
        !icon._disposed && icon._wantedAppearance == id && icon._madeParentDir == _direction &&
        icon._madeParentIconState == _iconState && icon._parentIcon == _effectiveIcon;

    /// <summary>
    /// Perform a full (slower) render of this icon's texture, including filters and color
    /// </summary>
    /// <remarks>In a separate method to avoid closure allocations when not executed</remarks>
    /// <returns>The final texture</returns>
    [SuppressMessage("ReSharper", "AccessToModifiedClosure")] // RenderInRenderTarget executes immediately, shouldn't be an issue
    /// <summary>The colour pass of <see cref="FullRenderTexture"/> (no filters) into an atlas slot</summary>
    private void DrawColorFrame(DrawingHandleWorld handle, RendererMetaData iconMetaData, Texture frame, FrameAtlas.Slot slot) {
        DreamViewOverlay.PerfFullRenders++;
        DreamViewOverlay.FullRenders++;
        var page = slot.Page;
        var clear = page.Cleared ? (Color?)null : Color.Black.WithAlpha(0);
        page.Cleared = true;
        // The matrix's position counts from the bottom of the target (to the frame's bottom)
        var bottomLeft = new Vector2(slot.Position.X, page.Target.Size.Y - slot.Position.Y - frame.Size.Y);
        DreamViewOverlay.BlitInto(handle, page.Target,
            DreamViewOverlay.ColorMatrixShader(iconMetaData.ColorMatrixToApply, iconMetaData.IsPlaneMaster || iconMetaData.HasRenderSource),
            DreamViewOverlay.CreateRenderTargetFlipMatrix(page.Target.Size, bottomLeft), frame,
            new Box2(Vector2.Zero, frame.Size), clear);
    }

    /// <summary>Runs a plane master's filters on the plane, straight into the master's render target if possible</summary>
    /// <returns>The filtered plane if it still has to be copied there, null if not</returns>
    internal Texture? FilterPlane(DreamViewOverlay viewOverlay, DrawingHandleWorld handle, RendererMetaData master, Texture plane, IRenderTexture into) {
        master.TexelScale = 1;
        var texture = FullRenderTexture(viewOverlay, handle, master, plane, into);
        if (texture == null)
            return null;
        renderTargetPool.ReturnAtEndOfFrame(texture);
        return texture.Texture;
    }

    private static bool ChangesNothing(DreamFilter filter) => filter switch {
        DreamFilterBloom bloom => !DreamViewOverlay.HasGlow(bloom),
        DreamFilterColor color => color.Space == 0 && color.Color.Equals(ColorMatrix.Identity),
        DreamFilterOutline outline => outline.Size <= 0.01f,
        _ => false
    };

    /// <summary>
    /// Whether the filter leaves no colour where alpha is 0. The copy to the master's render target would remove it, so
    /// other filters still need that copy.
    /// </summary>
    private static bool KeepsClear(DreamFilter filter) => filter switch {
        DreamFilterBlur or DreamFilterColor or DreamFilterDropShadow or DreamFilterOutline or DreamFilterDisplace or
            DreamFilterGreyscale or DreamFilterBloom => true,
        DreamFilterAlpha alpha => (alpha.Flags & 2) == 0, // MASK_SWAP shows the mask's colour
        _ => false
    };

    /// <param name="into">
    /// The render target of a plane master with nothing but filters. The last filter is drawn into it if possible, and
    /// null is returned then.
    /// </param>
    private IRenderTexture? FullRenderTexture(DreamViewOverlay viewOverlay, DrawingHandleWorld handle, RendererMetaData iconMetaData, Texture frame, IRenderTexture? into = null) {
        Vector2 requiredRenderSpace = frame.Size;
        var filters = iconMetaData.NoFilters ? Array.Empty<DreamFilter>() : iconMetaData.MainIcon!.Appearance!.Filters;
        // A plane image with more texels a map pixel (smooth rotations): the filters' pixel sizes scale with it
        if (iconMetaData.TexelScale != 1 && filters.Length > 0)
            filters = DreamViewOverlay.ScaleFilters(filters, iconMetaData.TexelScale);
        DreamViewOverlay.PerfFullRenders++;
        DreamViewOverlay.FullRenders++;
        if (DreamViewOverlay.GpuTags)
            DreamViewOverlay.GpuTag(iconMetaData.IsPlaneMaster ? "pm color" : "color");
        // A filter that does nothing in this frame is left out (only for render target images: they are drawn again
        // each frame, never cached). TGMC's game rendering plate: no displace pass, and a canvas of 1x, not 2x.
        var skipNoOps = iconMetaData.IsPlaneMaster || iconMetaData.HasRenderSource;
        var direct = into != null;
        var last = -1;
        for (var i = 0; i < filters.Length; i++) {
            var filter = filters[i];
            if (skipNoOps && viewOverlay.IsNoOpFilter(filter) || direct && ChangesNothing(filter))
                continue;
            last = i;

            var requiredSpace = filter.CalculateRequiredRenderSpace(frame.Size, viewOverlay.RenderSourceSize);

            requiredRenderSpace = Vector2.Max(requiredRenderSpace, requiredSpace);
        }

        // Maptext is filtered about the atom's icon (BYOND): the canvas is centred there, not on the text, so an
        // alpha mask covers the icon (/tg/ status display marquee)
        var shift = MaptextFilterShift(viewOverlay, iconMetaData, filters, frame.Size);
        requiredRenderSpace += 2 * Vector2.Abs(shift);

        var ping = renderTargetPool.Rent((Vector2i)requiredRenderSpace);
        var pong = renderTargetPool.Rent(ping.Size);

        TextureRenderOffset = -(pong.Size / 2 - frame.Size / 2) + shift;
        if (last < 0 || !KeepsClear(filters[last]))
            into = null;

        // The first filter can read the plane itself when it doesn't need more room
        var source = pong.Texture;
        if (direct && last >= 0 && pong.Size == frame.Size) {
            source = frame;
        } else {
            //we can use the color matrix shader here, since we don't need to blend
            // The flag doubles as "source is premultiplied": plane masters and render-source
            // relays bake their color matrix from render-target content.
            DreamViewOverlay.BlitInto(handle, pong,
                DreamViewOverlay.ColorMatrixShader(iconMetaData.ColorMatrixToApply, iconMetaData.IsPlaneMaster || iconMetaData.HasRenderSource),
                DreamViewOverlay.CreateRenderTargetFlipMatrix(pong.Size, (pong.Size/2 - frame.Size/2 - shift)), frame,
                new Box2(Vector2.Zero, frame.Size), Color.Black.WithAlpha(0));
        }

        for (var i = 0; i < filters.Length; i++) {
            var filterId = filters[i];
            if (direct && ChangesNothing(filterId))
                continue;
            var filterSource = DreamViewOverlay.FilterRenderSource(filterId);
            if (filterSource != null)
                viewOverlay.NoteRenderSourceRead(filterSource);
            if (skipNoOps && viewOverlay.IsNoOpFilter(filterId))
                continue;

            // A KEEP_TOGETHER group's image is premultiplied too. A drop shadow made on it as straight alpha added
            // its colour whole where its alpha was small: TGMC's jump shadow drew a light ring (scenes/ktshadow).
            ShaderInstance s = appearanceSystem.GetFilterShader(filterId, viewOverlay.RenderSourceLookup,
                iconMetaData.IsPlaneMaster || iconMetaData.HasRenderSource ||
                iconMetaData.TextureOverridePremultiplied && filterId is not DreamFilterColor);
            if (!appearanceSystem.IsFilterReady(filterId)) {
                _textureDirty = true; // Draw again once the filter's mask has loaded
                DreamViewOverlay.RequestRedraw(); // And the map: the next frame is not held
            }

            // The outline shader draws one pixel: size N is N passes, each over the result of the last (BYOND)
            // On a plane image at screen resolution (its size scaled): as many passes, each TexelScale texels wide
            var passes = filterId is DreamFilterOutline outline ? (int)MathF.Ceiling(outline.Size / iconMetaData.TexelScale - 0.01f) : 1;
            if (passes <= 0) // No outline: the image stays in pong
                continue;
            if (filterId is DreamFilterOutline && iconMetaData.TexelScale != 1) {
                s = s.Duplicate();
                s.SetParameter("texelStep", iconMetaData.TexelScale);
            }

            DreamViewOverlay.PerfFilterPasses += filterId.FilterType is "blur" or "drop_shadow" ? passes + 1 : passes;
            if (DreamViewOverlay.GpuTags)
                DreamViewOverlay.GpuTag((iconMetaData.IsPlaneMaster ? "pm " : "") + "filter " + filterId.FilterType);
            IRenderTexture? shadowH = null;
            if (filterId is DreamFilterDropShadow) {
                // The Gaussian in two passes: along x into its own target, then along y with the image over it.
                // At size 4 that is 2 x 25 reads a pixel, not 25 x 25.
                var h = appearanceSystem.GetFilterShader(filterId with { FilterType = "drop_shadow_h" }, viewOverlay.RenderSourceLookup);
                var target = renderTargetPool.Rent(pong.Size);
                shadowH = target;
                DreamViewOverlay.BlitInto(handle, target, h, DreamViewOverlay.CreateRenderTargetFlipMatrix(pong.Size, Vector2.Zero),
                    source, new Box2(Vector2.Zero, pong.Size), Color.Black.WithAlpha(0));
                s.SetParameter("shadow_h", target.Texture);
            }

            IRenderTexture? glow = null;
            if (filterId is DreamFilterBloom bloom) {
                (glow, var place) = viewOverlay.MakeBloomGlow(handle, bloom, source, pong.Size, iconMetaData.IsPlaneMaster,
                    iconMetaData.IsPlaneMaster || iconMetaData.HasRenderSource || iconMetaData.TextureOverridePremultiplied,
                    iconMetaData.TexelScale);
                s.SetParameter("glow", glow.Texture);
                s.SetParameter("glowPlace", place);
            }

            var final = i == last ? into : null;

            for (var pass = 0; pass < passes; pass++) {
                if (pass > 0) {
                    (ping, pong) = (pong, ping);
                    source = pong.Texture;
                }

                DrawFilter(viewOverlay, handle, s, source, ping, pass == passes - 1 && filterId.FilterType != "blur" ? final : null);
            }

            if (shadowH != null)
                renderTargetPool.Return(shadowH);
            if (glow != null)
                renderTargetPool.Return(glow);

            // The blur filter runs a more performant two passes
            if (filterId.FilterType == "blur") {
                s = appearanceSystem.GetFilterShader(filterId with {FilterType = "blur_vertical"}, viewOverlay.RenderSourceLookup);
                (ping, pong) = (pong, ping);
                DrawFilter(viewOverlay, handle, s, pong.Texture, ping, final);
            }

            (ping, pong) = (pong, ping);
            source = pong.Texture;
        }

        DreamViewOverlay.GpuTag(null);
        renderTargetPool.Return(ping);
        if (into == null)
            return pong;
        renderTargetPool.Return(pong);
        return null;
    }

    /// <summary>Draws a filter into the next canvas, or into the plane master's render target if that's given</summary>
    private void DrawFilter(DreamViewOverlay viewOverlay, DrawingHandleWorld handle, ShaderInstance shader, Texture source, IRenderTexture canvas, IRenderTexture? final) {
        // The plane has a margin of a tile that isn't in the render target
        var offset = final != null ? TextureRenderOffset - new Vector2(viewOverlay.IconSize) : Vector2.Zero;
        var target = final ?? canvas;
        DreamViewOverlay.BlitInto(handle, target, shader, DreamViewOverlay.CreateRenderTargetFlipMatrix(target.Size, offset),
            source, new Box2(Vector2.Zero, canvas.Size), Color.Black.WithAlpha(0));
    }

    /// <summary>
    /// For maptext with a filter that has a place (alpha mask, displace, layer): the icon's centre from the text's
    /// centre, in whole pixels (y up). Zero otherwise.
    /// </summary>
    private Vector2 MaptextFilterShift(DreamViewOverlay viewOverlay, RendererMetaData iconMetaData, DreamFilter[] filters,
        Vector2 textSize) {
        if (iconMetaData.Maptext == null || Appearance == null)
            return Vector2.Zero;

        var placed = false;
        foreach (var filter in filters)
            placed |= filter is DreamFilterAlpha or DreamFilterDisplace or DreamFilterLayer;
        if (!placed)
            return Vector2.Zero;

        Vector2 iconSize = DMI?.IconSize ?? new Vector2i(viewOverlay.IconSize, viewOverlay.IconSize);
        var shift = iconSize / 2 - (Vector2)Appearance.MaptextOffset - textSize / 2;
        return new Vector2(MathF.Round(shift.X), MathF.Round(shift.Y));
    }

    private void CheckSizeChange() {
        Box2? aabb = null;
        GetWorldAABB(Vector2.Zero, ref aabb);

        if (aabb != _cachedAABB) {
            _cachedAABB = aabb;
            SizeChanged?.Invoke();
            // An overlay's parent and an atom's sprite are told without a delegate each (bytes per new atom)
            _clockParent?.CheckSizeChange();
            if (SizeOwner.IsValid())
                OwnerSizeChanged?.Invoke(SizeOwner);
        }
    }

    /// <summary>The atom whose sprite this icon is: <see cref="OwnerSizeChanged"/> gets its size changes</summary>
    public EntityUid SizeOwner;

    public static Action<EntityUid>? OwnerSizeChanged;

    private void DirtyTexture() {
        _textureDirty = true;
        CachedTexture = null;
    }

    private bool _moving;
    private TimeSpan _movementStart;

    /// <summary>
    /// The atom glides between tiles (AtomGlideSystem): a state's movement version is drawn, for its overlays too
    /// (BYOND, scenes/movestate). Its animation starts when the move starts.
    /// </summary>
    public bool Moving {
        get => _moving;
        set {
            if (_moving == value)
                return;

            _moving = value;
            if (value)
                _movementStart = gameTiming.CurTime;
            MovementChanged();
            TellOwner();
        }
    }

    private bool IsMoving => _moving || (_clockParent?.IsMoving ?? false);

    /// <summary>A movement state is drawn now (the map's frame hold compares it)</summary>
    public bool ShowsMovementState => IsMoving && DMI?.GetMovementState(_iconState) != null;

    /// <summary>The main icon's frame now (no flick, colour or filter), or null if not loaded</summary>
    public AtlasTexture? CurrentFrame() {
        if (Appearance == null || DMI == null)
            return null;

        var frames = DMI.GetState(_iconState)?.GetFrames(_direction);
        if (frames is not { Length: > 0 })
            return null;

        var i = AnimationFrame;
        return frames[i >= 0 && i < frames.Length ? i : 0];
    }

    /// <summary>
    /// The bounds of the icon's visible pixels, or null if it's fully transparent. A missing icon or state counts as a
    /// whole tile, like in BYOND's right-click menu.
    /// </summary>
    public Box2? DrawnPart(Vector2 size) {
        if (DMI?.GetState(_iconState)?.GetFrames(_direction) is not { Length: > 0 } frames)
            return Box2.FromDimensions(Vector2.Zero, size);

        var part = DMIResource.DrawnPart(frames[0]);
        return part.Width > 0 ? part : null;
    }

    /// <summary>Each frame the icon can show now (its state and dir, no flick, no movement state) has no clear texel</summary>
    public bool AllFramesOpaque() => AllFramesIn(DMIResource.OpaqueFrames);

    /// <summary>Each frame the icon can show now has no see-through texel (only clear or opaque ones)</summary>
    public bool AllFramesHard() => AllFramesIn(DMIResource.HardFrames);

    private bool AllFramesIn(HashSet<AtlasTexture> set) {
        if (Appearance == null || DMI == null || IsMoving)
            return false;

        var frames = DMI.GetState(_iconState)?.GetFrames(_direction);
        if (frames is not { Length: > 0 })
            return false;

        foreach (var frame in frames) {
            if (!set.Contains(frame))
                return false;
        }

        return true;
    }

    private TimeSpan MovementClockStart => _moving || _clockParent == null ? _movementStart : _clockParent.MovementClockStart;

    private void MovementChanged() {
        _animationComplete = false;
        DirtyTexture();
        foreach (var overlay in Overlays)
            overlay.MovementChanged();
        foreach (var underlay in Underlays)
            underlay.MovementChanged();
    }

    /// <summary>The state drawn now: the movement version of the icon_state while moving, if the file has one</summary>
    private DMIParser.ParsedDMIState? CurrentParsedState(out bool movement) {
        var moving = IsMoving;
        var description = DMI!.Description;
        // Read once a frame or more for each sprite: the string lookups were most of UpdateAnimation (PERF-47).
        // A description is never changed after parsing; a new file load is a new object.
        if (MemoStates && ReferenceEquals(description, _stateMemoDescription) &&
            ReferenceEquals(_iconState, _stateMemoName) && moving == _stateMemoMoving) {
            movement = _stateMemoMovement;
            return _stateMemo;
        }

        StateLookups++;
        var state = moving ? description.GetMovementState(_iconState) : null;
        movement = state != null;
        state ??= description.GetStateOrDefault(_iconState);
        _stateMemoDescription = description;
        _stateMemoName = _iconState;
        _stateMemoMoving = moving;
        _stateMemoMovement = movement;
        _stateMemo = state;
        return state;
    }

    /// <summary>Test probe "statememo on|off|get": the memo on, and state lookups by name since start</summary>
    public static bool MemoStates = true;
    public static long StateLookups;
    private DMIParser.ParsedDMIDescription? _stateMemoDescription;
    private string? _stateMemoName;
    private bool _stateMemoMoving, _stateMemoMovement;
    private DMIParser.ParsedDMIState? _stateMemo;

    /// <summary>
    /// A transform between two, as BYOND: "interpolated in a way that preserves size during rotation, by pulling the
    /// rotation step out" (shortest way round). A plain mix of the numbers made a turning sprite shrink to half its
    /// size at 90 degrees (TGMC SpinAnimation, wrist flick). ANIMATION_LINEAR_TRANSFORM, or a mirror at either end,
    /// mixes the numbers. Arrays in [a,d,b,e,c,f] order; BYOND's Turn(t) is a=cos t, b=sin t, d=-sin t, e=cos t.
    /// </summary>
    internal static void InterpolateTransform(float[] from, float[] to, float factor, bool linear, float[] result) {
        if (!linear && from[0] * from[3] - from[2] * from[1] >= 0 && to[0] * to[3] - to[2] * to[1] >= 0) {
            var (angleFrom, u1) = Unrotate(from);
            var (angleTo, u2) = Unrotate(to);
            var delta = (angleTo - angleFrom) % MathF.Tau;
            if (delta > MathF.PI)
                delta -= MathF.Tau;
            else if (delta < -MathF.PI)
                delta += MathF.Tau;

            var angle = angleFrom + delta * factor;
            float u11 = Lerp(u1.U11, u2.U11), u12 = Lerp(u1.U12, u2.U12), u21 = Lerp(u1.U21, u2.U21), u22 = Lerp(u1.U22, u2.U22);
            float c = MathF.Cos(angle), s = MathF.Sin(angle);
            result[0] = c * u11 + s * u21; // a
            result[1] = -s * u11 + c * u21; // d
            result[2] = c * u12 + s * u22; // b
            result[3] = -s * u12 + c * u22; // e
            result[4] = Lerp(from[4], to[4]);
            result[5] = Lerp(from[5], to[5]);
            return;
        }

        for (var i = 0; i < 6; i++)
            result[i] = Lerp(from[i], to[i]);
        return;

        float Lerp(float x, float y) => (1f - factor) * x + factor * y;
    }

    /// <summary>The turn of a transform and what is left without it (scale and shear)</summary>
    private static (float Angle, (float U11, float U12, float U21, float U22) Shape) Unrotate(float[] m) {
        float a = m[0], d = m[1], b = m[2], e = m[3];
        var angle = MathF.Atan2(-d, a);
        float c = MathF.Cos(angle), s = MathF.Sin(angle);
        return (angle, (c * a - s * d, c * b - s * e, s * a + c * d, s * b + c * e));
    }

    private struct AppearanceAnimation(TimeSpan start, TimeSpan duration, ImmutableAppearance endAppearance, AnimationEasing easing, AnimationFlags flags, int delay, bool lastInSequence, string? tag, string? command, Action<string>? commandRunner, AnimatedVars vars, AnimationSequence sequence) : IEquatable<AppearanceAnimation> {
        public readonly TimeSpan Start = start;
        public readonly TimeSpan Duration = duration;
        public readonly ImmutableAppearance EndAppearance = endAppearance;
        public readonly AnimationEasing Easing = easing;
        public readonly AnimationFlags Flags = flags;
        public readonly int Delay = delay;
        public bool LastInSequence = lastInSequence;
        public readonly string? Tag = tag;
        public readonly string? Command = command;
        public readonly Action<string>? CommandRunner = commandRunner;
        /// <summary>The vars this step animates</summary>
        public readonly AnimatedVars Vars = vars;
        public readonly AnimationSequence Sequence = sequence;
        /// <summary>The pixel offsets the step starts from (used when sequences add up, see _additiveVars)</summary>
        public Vector2i FromPixel, FromPixel2;

        public AppearanceAnimation WithEnd(ImmutableAppearance end) =>
            new(Start, Duration, end, Easing, Flags, Delay, LastInSequence, Tag, Command, CommandRunner, Vars, Sequence) { FromPixel = FromPixel, FromPixel2 = FromPixel2 };

        public AppearanceAnimation At(TimeSpan start) =>
            new(start, Duration, EndAppearance, Easing, Flags, Delay, LastInSequence, Tag, Command, CommandRunner, Vars, Sequence) { FromPixel = FromPixel, FromPixel2 = FromPixel2 };

        public AppearanceAnimation NotLast() =>
            new(Start, Duration, EndAppearance, Easing, Flags, Delay, false, Tag, Command, CommandRunner, Vars, Sequence) { FromPixel = FromPixel, FromPixel2 = FromPixel2 };

        public bool Equals(AppearanceAnimation other) {
            return ReferenceEquals(Sequence, other.Sequence) && Vars == other.Vars &&
                Start == other.Start &&
                Duration == other.Duration &&
                EqualityComparer<ImmutableAppearance>.Default.Equals(EndAppearance, other.EndAppearance) &&
                Easing == other.Easing &&
                Flags == other.Flags &&
                Delay == other.Delay &&
                LastInSequence == other.LastInSequence &&
                Tag == other.Tag &&
                Command == other.Command &&
                ReferenceEquals(CommandRunner, other.CommandRunner);
        }

        public override bool Equals(object? obj) {
            return obj is AppearanceAnimation other && Equals(other);
        }

        public override int GetHashCode() {
            HashCode hash = new();
            hash.Add(Start);
            hash.Add(Duration);
            hash.Add(EndAppearance);
            hash.Add(Easing);
            hash.Add(Flags);
            hash.Add(Delay);
            hash.Add(LastInSequence);
            hash.Add(Tag);
            hash.Add(Command);
            hash.Add(CommandRunner);
            return hash.ToHashCode();
        }
    }
}
