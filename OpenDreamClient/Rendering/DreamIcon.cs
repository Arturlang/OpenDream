using System.Diagnostics.CodeAnalysis;
using OpenDreamClient.Resources;
using OpenDreamClient.Resources.ResourceTypes;
using OpenDreamShared.Dream;
using OpenDreamShared.Resources;
using Robust.Client.Graphics;
using Robust.Shared.Timing;
using System.Linq;
using OpenDreamClient.Interface;

namespace OpenDreamClient.Rendering;

internal sealed class DreamIcon(RenderTargetPool renderTargetPool, IDreamInterfaceManager interfaceManager, IGameTiming gameTiming, IClyde clyde, ClientAppearanceSystem appearanceSystem) : IDisposable {
    public delegate void SizeChangedEventHandler();

    public List<DreamIcon> Overlays { get; } = new();
    public List<DreamIcon> Underlays { get; } = new();
    public event SizeChangedEventHandler? SizeChanged;

    public DMIResource? DMI {
        get => _dmi;
        private set {
            _dmi?.OnUpdateCallbacks.Remove(DirtyTexture);
            _dmi = value;
            CheckSizeChange();
        }
    }

    private DMIResource? _dmi;

    public int AnimationFrame {
        get {
            UpdateAnimation();
            return _animationFrame;
        }
    }

    [ViewVariables]
    public ImmutableAppearance? Appearance {
        get => CalculateAnimatedAppearance();
        private set {
            if (_appearance?.Equals(value) is true)
                return;

            _appearance = value;
            UpdateIcon();
        }
    }

    private ImmutableAppearance? _appearance;

    //acts as a cache for the mutable appearance, so we don't have to ToMutable() every frame
    private MutableAppearance? _animatedAppearance;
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
    private int _appearanceAnimationsLoops;

    /// <summary>Start and end of one pass through the animation sequence; a loop plays each step again one pass later</summary>
    private TimeSpan _sequenceStart, _sequenceEnd;
    private Box2? _cachedAABB;
    private bool _textureDirty = true;
    private ColorMatrix _cachedColorMatrix = ColorMatrix.Identity;
    private float _cachedAlpha = 1f;
    private bool _animationComplete;
    private IRenderTexture? _cachedTexture;
    private TimeSpan _animationStartTime;

    public DreamIcon(RenderTargetPool renderTargetPool, IDreamInterfaceManager interfaceManager, IGameTiming gameTiming, IClyde clyde, ClientAppearanceSystem appearanceSystem, uint appearanceId,
        AtomDirection? parentDir = null, string? parentIconState = null, int? parentIcon = null) : this(renderTargetPool, interfaceManager, gameTiming, clyde, appearanceSystem) {
        _parentIcon = parentIcon;
        SetAppearance(appearanceId, parentDir, parentIconState);
    }

    /// <summary>
    /// Makes an icon for a vis_contents member that uses the icon, icon_state or dir of its parent.
    /// <paramref name="inherit"/> selects which of them.
    /// </summary>
    public DreamIcon CreateVisVariant(uint appearanceId, VisFlags inherit, int? parentIcon, string? parentIconState, AtomDirection parentDir) {
        var variant = new DreamIcon(renderTargetPool, interfaceManager, gameTiming, clyde, appearanceSystem) {
            _visInherit = inherit,
            _visIcon = parentIcon,
            _visIconState = parentIconState,
            _visDir = parentDir
        };

        variant.SetAppearance(appearanceId);
        return variant;
    }

    public void Dispose() {
        CachedTexture = null;
        LastRenderedTexture = null;
        DMI = null; //triggers the removal of the onUpdateCallback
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
                DirtyTexture(); // Also drops the old texture, which a draw without filters or color does not replace
            }

            if (CachedTexture != null && !_textureDirty && !flickPlaying)
                return CachedTexture.Texture;

            _textureDirty = false;

            var frames = dmi.GetState(iconState)?.GetFrames(_direction);
            // The flick's state and the atom's own can have different frame counts, so
            // never trust an index taken from one against the other.
            frame = frames != null && animationFrame >= 0 && animationFrame < frames.Length
                ? frames[animationFrame]
                : frames is {Length: > 0} ? frames[0] : null;
        } else {
            frame = textureOverride;
        }

        var canSkipFullRender = Appearance?.Filters.Length is 0 or null &&
                                    iconMetaData.ColorMatrixToApply.Equals(ColorMatrix.Identity) &&
                                    iconMetaData.AlphaToApply.Equals(1.0f);

        if (frame == null) {
            CachedTexture = null;
        } else if (canSkipFullRender) {
            TextureRenderOffset = Vector2.Zero;
            return frame;
        } else {
            if (textureOverride is not null) { //no caching in the presence of overrides
                var texture = FullRenderTexture(viewOverlay, handle, iconMetaData, frame);

                renderTargetPool.ReturnAtEndOfFrame(texture);
                return texture.Texture;
            }

            CachedTexture = FullRenderTexture(viewOverlay, handle, iconMetaData, frame);
        }

        return CachedTexture?.Texture;
    }

    public void SetAppearance(uint? appearanceId, AtomDirection? parentDir = null, string? parentIconState = null) {
        // An appearance update doesn't stop running animations in BYOND: removing the shadow filter at the end of
        // TGMC's jump cut its fall short. They are rebased onto the new appearance once it loads instead.
        // ANIMATION_CONTINUE keeps its own handling: content like projectiles adjusts pixel offsets directly every
        // tick while a continue-flagged animate() glides them, so only those survive and nothing is rebased.
        var rebaseAnimations = false;
        if (_appearanceAnimations != null && _appearanceAnimations.Count > 0) {
            if (_appearanceAnimations.Any(anim => (anim.Flags & AnimationFlags.AnimationContinue) != 0))
                _appearanceAnimations.RemoveAll(anim => (anim.Flags & AnimationFlags.AnimationContinue) == 0);
            else
                rebaseAnimations = true;
        }

        if (appearanceId == null) {
            EndAppearanceAnimation(null);
            Appearance = null;
            return;
        }

        appearanceSystem.LoadAppearance(appearanceId.Value, appearance => {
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
            if (rebaseAnimations && _appearanceAnimations is { Count: > 0 } && _appearance != null)
                appearance = RebaseAnimations(appearance);

            Appearance = appearance;
        });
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

        for (var i = 0; i < _appearanceAnimations!.Count; i++) {
            var animation = _appearanceAnimations[i];
            var target = updated.ToMutable();
            CopyAnimatedVars(animation.EndAppearance, oldBase, animation.EndAppearance, target);
            CopyAnimatedVars(animation.EndAppearance, oldBase, oldBase, newBase);

            _appearanceAnimations[i] = new AppearanceAnimation(animation.Start, animation.Duration,
                new ImmutableAppearance(target, null), animation.Easing, animation.Flags, animation.Delay,
                animation.LastInSequence, animation.Tag, animation.Command, animation.CommandRunner);
        }

        return new ImmutableAppearance(newBase, null);
    }

    /// <summary>Copies from <paramref name="source"/> each var the step towards <paramref name="end"/> changes from <paramref name="start"/></summary>
    private static void CopyAnimatedVars(ImmutableAppearance end, ImmutableAppearance start, ImmutableAppearance source, MutableAppearance into) {
        if (end.Direction != start.Direction) into.Direction = source.Direction;
        if (end.Icon != start.Icon) into.Icon = source.Icon;
        if (end.IconState != start.IconState) into.IconState = source.IconState;
        if (end.Invisibility != start.Invisibility) into.Invisibility = source.Invisibility;
        if (end.Maptext != start.Maptext) into.Maptext = source.Maptext;
        if (end.Alpha != start.Alpha) into.Alpha = source.Alpha;
        if (end.Color != start.Color) into.Color = source.Color;
        if (!end.ColorMatrix.Equals(start.ColorMatrix)) into.ColorMatrix = source.ColorMatrix;
        if (!end.GlideSize.Equals(start.GlideSize)) into.GlideSize = source.GlideSize;
        if (!end.Layer.Equals(start.Layer)) into.Layer = source.Layer;
        if (end.MaptextSize != start.MaptextSize) into.MaptextSize = source.MaptextSize;
        if (end.MaptextOffset != start.MaptextOffset) into.MaptextOffset = source.MaptextOffset;
        if (end.PixelOffset != start.PixelOffset) into.PixelOffset = source.PixelOffset;
        if (end.PixelOffset2 != start.PixelOffset2) into.PixelOffset2 = source.PixelOffset2;
        if (!end.Transform.SequenceEqual(start.Transform))
            into.Transform = (float[])source.Transform.Clone();
    }

    //three things to do here, chained animations, loops and parallel animations
    public void StartAppearanceAnimation(ImmutableAppearance endingAppearance, TimeSpan duration, AnimationEasing easing, int loops, AnimationFlags flags, int delay, bool chainAnim, string? tag, string? command, Action<string>? commandRunner, ImmutableAppearance? startAppearance = null) {
        _appearance = CalculateAnimatedAppearance(); //Animation starts from the current animated appearance
        // With nothing running, it starts from the vars at the animate() call instead. Vars set just before it in
        // the same tick reach the client only here (TGMC's teleports set transform and alpha, then animate).
        if (startAppearance != null && !chainAnim && _appearanceAnimations is not { Count: > 0 })
            Appearance = startAppearance;
        if (tag != null) {
            RemoveAppearanceAnimationsByTag(tag);
            flags |= AnimationFlags.AnimationParallel;
            chainAnim = true;
        }

        TimeSpan start = gameTiming.CurTime + TimeSpan.FromMilliseconds(delay * 100);
        if(!chainAnim)
            EndAppearanceAnimation(null);
        else
            if(_appearanceAnimations != null && _appearanceAnimations.Count > 0)
                if((flags & AnimationFlags.AnimationParallel) != 0)
                    start = _appearanceAnimations[^1].Start; //either that's also a parallel, or its one that this should be parallel with
                else
                    start = _appearanceAnimations[^1].Start + _appearanceAnimations[^1].Duration; //if it's not parallel, it's chained

        _appearanceAnimations ??= new List<AppearanceAnimation>();
        if(_appearanceAnimations.Count == 0) {//only valid on the first animation
            _appearanceAnimationsLoops = loops;
            _sequenceStart = start;
            _sequenceEnd = start;
        }

        if (start + duration > _sequenceEnd)
            _sequenceEnd = start + duration;

        for(int i=_appearanceAnimations.Count-1; i>=0; i--) //there can be only one last-in-sequence, and it might not be the last element of the list because it could be added to mid-loop
            if(_appearanceAnimations[i].LastInSequence) {
                var lastAnim =  _appearanceAnimations[i];
                lastAnim.LastInSequence = false;
                _appearanceAnimations[i] = lastAnim;
                break;
            }

        _appearanceAnimations.Add(new AppearanceAnimation(start, duration, endingAppearance, easing, flags, delay, true, tag, command, commandRunner));
    }

    public void StopAppearanceAnimation(string? tag) {
        if (tag == null)
            return;

        _appearance = CalculateAnimatedAppearance();
        RemoveAppearanceAnimationsByTag(tag);
    }

    /// <summary>
    /// Ends the target appearance animation. If appearanceAnimation is null, ends all animations.
    /// </summary>
    /// <param name="appearanceAnimation">Animation to end</param>
    private void EndAppearanceAnimation(AppearanceAnimation? appearanceAnimation) {
        if (appearanceAnimation == null) {
            if (_appearanceAnimations?.Count > 0) {
                Appearance = _appearanceAnimations[^1].EndAppearance;
                _appearanceAnimations.Clear();
            }

            return;
        }

        if (_appearanceAnimations != null && _appearanceAnimations.Contains(appearanceAnimation.Value)) {
            _appearance = appearanceAnimation.Value.EndAppearance;
            _appearanceAnimations.Remove(appearanceAnimation.Value);
        }
    }

    private void RemoveAppearanceAnimationsByTag(string tag) {
        if (_appearanceAnimations == null)
            return;

        _appearanceAnimations.RemoveAll(animation => animation.Tag == tag);
    }

    public void GetWorldAABB(Vector2 worldPos, ref Box2? aabb) {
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

    private void UpdateAnimation() {
        if(DMI == null || Appearance == null || _animationComplete)
            return;

        DMIParser.ParsedDMIState? dmiState = DMI.Description.GetStateOrDefault(_iconState);
        if(dmiState == null)
            return;
        DMIParser.ParsedDMIFrame[] frames = dmiState.GetFrames(_direction);

        if (frames.Length <= 1) return;

        var oldFrame = _animationFrame;
        var sequenceDuration = frames.Aggregate(TimeSpan.Zero, (duration, frame) => duration + frame.Delay);
        if (sequenceDuration.Ticks <= 0)
            return;

        var elapsed = gameTiming.CurTime - _animationStartTime;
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

    private ImmutableAppearance? CalculateAnimatedAppearance() {
        if (_appearanceAnimations == null || _appearanceAnimations.Count == 0 || _appearance == null) {
            _animatedAppearance = null; //null it if _appearanceAnimations is empty
            return _appearance;
        }

        _textureDirty = true; //if we have animations, we need to recalculate the texture
        _animatedAppearance = _appearance.ToMutable();
        List<AppearanceAnimation>? toRemove = null;
        List<AppearanceAnimation>? toReAdd = null;
        for(int i = 0; i < _appearanceAnimations.Count; i++) {
            AppearanceAnimation animation = _appearanceAnimations[i];
            //if it's not the first one, and it's not parallel, break
            if((animation.Flags & AnimationFlags.AnimationParallel) == 0 && i != 0)
                break;
            if (gameTiming.CurTime < animation.Start) // Not started: at factor 0 it put back the base over a running step
                continue;

            var animationDurationTicks = Math.Max(animation.Duration.Ticks, 1);
            float timeFactor = Math.Clamp((float)(gameTiming.CurTime - animation.Start).Ticks / animationDurationTicks, 0.0f, 1.0f);
            // The easing type and its EASE_IN/EASE_OUT flags share one value; switching on all of it matched no
            // curve for e.g. CIRCULAR_EASING|EASE_OUT, so the animation snapped instead of moving (TGMC's jump)
            var curve = animation.Easing & ~(AnimationEasing.EaseIn | AnimationEasing.EaseOut);
            var easeIn = (animation.Easing & AnimationEasing.EaseIn) != 0;
            var easeOut = (animation.Easing & AnimationEasing.EaseOut) != 0;
            // With no flag, BYOND eases both ends, except for the curves made for the end
            if (!easeIn && !easeOut) {
                easeOut = true;
                easeIn = curve is not (AnimationEasing.Bounce or AnimationEasing.Elastic or AnimationEasing.Jump);
            }

            float factor;
            if (easeIn && easeOut && curve == AnimationEasing.Back && timeFactor < 0.5f) { // BYOND: Penner's back-in-out first half, then the plain back-out
                const float s = BackOvershoot * 1.525f;
                var t2 = timeFactor * 2;
                factor = t2 * t2 * ((s + 1) * t2 - s) / 2;
            } else if (easeIn && easeOut) // in, then out
                factor = timeFactor < 0.5f
                    ? (1 - EaseOutCurve(curve, 1 - timeFactor * 2)) / 2
                    : 0.5f + EaseOutCurve(curve, timeFactor * 2 - 1) / 2;
            else if (easeIn) // the curve mirrored: slow start, fast finish
                factor = 1 - EaseOutCurve(curve, 1 - timeFactor);
            else
                factor = EaseOutCurve(curve, timeFactor);

            var endAppearance = animation.EndAppearance;

            //non-smooth animations
            /*
            dir
            icon
            icon_state
            invisibility
            maptext
            suffix
            */

            if (endAppearance.Direction != _appearance.Direction)
                _animatedAppearance.Direction = endAppearance.Direction;
            if (endAppearance.Icon != _appearance.Icon)
                _animatedAppearance.Icon = endAppearance.Icon;
            if (endAppearance.IconState != _appearance.IconState)
                _animatedAppearance.IconState = endAppearance.IconState;
            if (endAppearance.Invisibility != _appearance.Invisibility)
                _animatedAppearance.Invisibility = endAppearance.Invisibility;
            if (endAppearance.Maptext != _appearance.Maptext)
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

            if (endAppearance.Alpha != _appearance.Alpha) {
                _animatedAppearance.Alpha = (byte)Math.Clamp(((1-factor) * _appearance.Alpha) + (factor * endAppearance.Alpha), 0, 255);
            }

            if (endAppearance.Color != _appearance.Color) {
                // Colours are raw sRGB values, as BYOND mixes them. A Color.FromSrgb here made each colour on the way
                // much darker (TGMC's purple teleports went near black)
                _animatedAppearance.Color = new Color(
                    Math.Clamp(((1-factor) * _appearance.Color.R) + (factor * endAppearance.Color.R), 0, 1),
                    Math.Clamp(((1-factor) * _appearance.Color.G) + (factor * endAppearance.Color.G), 0, 1),
                    Math.Clamp(((1-factor) * _appearance.Color.B) + (factor * endAppearance.Color.B), 0, 1),
                    Math.Clamp(((1-factor) * _appearance.Color.A) + (factor * endAppearance.Color.A), 0, 1)
                );
            }

            if (!endAppearance.ColorMatrix.Equals(_appearance.ColorMatrix)){
                ColorMatrix.Interpolate(in _appearance.ColorMatrix, in endAppearance.ColorMatrix, factor, out _animatedAppearance.ColorMatrix);
            }

            if (!endAppearance.GlideSize.Equals(_appearance.GlideSize)) {
                _animatedAppearance.GlideSize = ((1-factor) * _appearance.GlideSize) + (factor * endAppearance.GlideSize);
            }

            /* TODO infraluminosity
            if (endAppearance.InfraLuminosity != _appearance.InfraLuminosity) {
                appearance.InfraLuminosity = ((1-factor) * _appearance.InfraLuminosity) + (factor * endAppearance.InfraLuminosity);
            }
            */

            if (!endAppearance.Layer.Equals(_appearance.Layer)) {
                _animatedAppearance.Layer = ((1-factor) * _appearance.Layer) + (factor * endAppearance.Layer);
            }

            /* TODO luminosity
            if (endAppearance.Luminosity != _appearance.Luminosity) {
                appearance.Luminosity = ((1-factor) * _appearance.Luminosity) + (factor * endAppearance.Luminosity);
            }
            */

            if (endAppearance.MaptextSize != _appearance.MaptextSize) {
                Vector2 startingOffset = _appearance.MaptextSize;
                Vector2 newMaptextSize = Vector2.Lerp(startingOffset, endAppearance.MaptextSize, factor);

                _animatedAppearance.MaptextSize = (Vector2i)newMaptextSize;
            }

            if (endAppearance.MaptextOffset != _appearance.MaptextOffset) {
                Vector2 startingOffset = _appearance.MaptextOffset;
                Vector2 newMaptextOffset = Vector2.Lerp(startingOffset, endAppearance.MaptextOffset, factor);

                _animatedAppearance.MaptextOffset = (Vector2i)newMaptextOffset;
            }

            if (endAppearance.PixelOffset != _appearance.PixelOffset) {
                Vector2 startingOffset = _appearance.PixelOffset;
                Vector2 newPixelOffset = Vector2.Lerp(startingOffset, endAppearance.PixelOffset, factor);

                _animatedAppearance.PixelOffset = (Vector2i)newPixelOffset;
            }

            if (endAppearance.PixelOffset2 != _appearance.PixelOffset2) {
                Vector2 startingOffset = _appearance.PixelOffset2;
                Vector2 newPixelOffset = Vector2.Lerp(startingOffset, endAppearance.PixelOffset2, factor);

                _animatedAppearance.PixelOffset2 = (Vector2i)newPixelOffset;
            }

            if (!endAppearance.Transform.SequenceEqual(_appearance.Transform)) {
                InterpolateTransform(_appearance.Transform, endAppearance.Transform, factor,
                    (animation.Flags & AnimationFlags.AnimationLinearTransform) != 0, _animatedAppearance.Transform);
            }

            if (timeFactor >= 1f) {
                if (animation.Command != null)
                    animation.CommandRunner?.Invoke(animation.Command);

                toRemove ??= new();
                toRemove.Add(animation);
                if (_appearanceAnimationsLoops != 0) { //add it back to the list with the times updated
                    if(_appearanceAnimationsLoops != -1 && animation.LastInSequence)
                        _appearanceAnimationsLoops -= 1;
                    toReAdd ??= new();
                    // One pass later. From the end of the list instead, a sequence's first step with ANIMATION_PARALLEL
                    // (TGMC's SpinAnimation) ran beside its own last step, and the spin went back and forth.
                    var start = animation.Start + (_sequenceEnd - _sequenceStart);
                    AppearanceAnimation repeatAnimation = new AppearanceAnimation(start, animation.Duration, animation.EndAppearance, animation.Easing, animation.Flags, animation.Delay, animation.LastInSequence, animation.Tag, animation.Command, animation.CommandRunner);
                    toReAdd.Add(repeatAnimation);
                }
            }
        }

        if(toRemove != null)
            foreach (AppearanceAnimation animation in toRemove) {
                EndAppearanceAnimation(animation);
            }

        if(toReAdd != null)
            foreach (AppearanceAnimation animation in toReAdd) {
                _appearanceAnimations.Add(animation);
            }

        return new(_animatedAppearance, null); //one of the very few times it's okay to do this.
    }

    private void UpdateIcon() {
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
        if (icon == null) {
            DMI = null;
        } else {
            IoCManager.Resolve<IDreamResourceManager>().LoadResourceAsync<DMIResource>(icon.Value, dmi => {
                if (dmi.Id != _effectiveIcon) return; //Icon changed while resource was loading
                dmi.OnUpdateCallbacks.Add(DirtyTexture);
                DMI = dmi;
                _animationFrame = 0;
                _animationComplete = false;
                _animationStartTime = gameTiming.CurTime;
            });
        }

        Overlays.Clear();
        foreach (var overlayAppearance in Appearance.Overlays) {
            DreamIcon overlay = new DreamIcon(renderTargetPool, interfaceManager, gameTiming, clyde, appearanceSystem, overlayAppearance.MustGetId(), _direction, _iconState, _effectiveIcon);
            overlay.SizeChanged += CheckSizeChange;

            Overlays.Add(overlay);
        }

        Underlays.Clear();
        foreach (var underlayAppearance in Appearance.Underlays) {
            DreamIcon underlay = new DreamIcon(renderTargetPool, interfaceManager, gameTiming, clyde, appearanceSystem, underlayAppearance.MustGetId(), _direction, _iconState, _effectiveIcon);
            underlay.SizeChanged += CheckSizeChange;

            Underlays.Add(underlay);
        }
    }

    /// <summary>
    /// Perform a full (slower) render of this icon's texture, including filters and color
    /// </summary>
    /// <remarks>In a separate method to avoid closure allocations when not executed</remarks>
    /// <returns>The final texture</returns>
    [SuppressMessage("ReSharper", "AccessToModifiedClosure")] // RenderInRenderTarget executes immediately, shouldn't be an issue
    private IRenderTexture FullRenderTexture(DreamViewOverlay viewOverlay, DrawingHandleWorld handle, RendererMetaData iconMetaData, Texture frame) {
        Vector2 requiredRenderSpace = frame.Size;
        foreach (var filter in iconMetaData.MainIcon!.Appearance!.Filters) {
            var requiredSpace = filter.CalculateRequiredRenderSpace(frame.Size,
                renderSource => viewOverlay.RenderSourceLookup.GetValueOrDefault(renderSource)?.Size ?? new(0, 0));

            requiredRenderSpace = Vector2.Max(requiredRenderSpace, requiredSpace);
        }

        var ping = renderTargetPool.Rent((Vector2i)requiredRenderSpace);
        var pong = renderTargetPool.Rent(ping.Size);

        handle.RenderInRenderTarget(pong, () => {
            //we can use the color matrix shader here, since we don't need to blend
            //also because blend mode is none, we don't need to clear
            var colorMatrix = iconMetaData.ColorMatrixToApply;

            ShaderInstance colorShader = DreamViewOverlay.ColorInstance.Duplicate();
            colorShader.SetParameter("colorMatrix", colorMatrix.GetMatrix4());
            colorShader.SetParameter("offsetVector", colorMatrix.GetOffsetVector());
            // Doubles as "source is premultiplied": plane masters and render-source
            // relays bake their color matrix from render-target content.
            colorShader.SetParameter("isPlaneMaster", iconMetaData.IsPlaneMaster || iconMetaData.HasRenderSource);
            handle.UseShader(colorShader);

            handle.SetTransform(DreamViewOverlay.CreateRenderTargetFlipMatrix(pong.Size, (pong.Size/2 - frame.Size/2)));
            handle.DrawTextureRect(frame, new Box2(Vector2.Zero, frame.Size));
        }, Color.Black.WithAlpha(0));

        foreach (DreamFilter filterId in iconMetaData.MainIcon!.Appearance!.Filters) {
            ShaderInstance s = appearanceSystem.GetFilterShader(filterId, viewOverlay.RenderSourceLookup);
            if (!appearanceSystem.IsFilterReady(filterId))
                _textureDirty = true; // Draw again once the filter's mask has loaded

            handle.RenderInRenderTarget(ping, () => {
                handle.UseShader(s);

                // Technically this should be ping.Size, but they are the same size so avoid the extra closure alloc
                handle.SetTransform(DreamViewOverlay.CreateRenderTargetFlipMatrix(pong.Size, Vector2.Zero));
                handle.DrawTextureRect(pong.Texture, new Box2(Vector2.Zero, pong.Size));
            }, Color.Black.WithAlpha(0));

            // The blur filter runs a more performant two passes
            if (filterId.FilterType == "blur") {
                s = appearanceSystem.GetFilterShader(filterId with {FilterType = "blur_vertical"}, viewOverlay.RenderSourceLookup);
                (ping, pong) = (pong, ping);

                handle.RenderInRenderTarget(ping, () => {
                    handle.UseShader(s);

                    // Technically this should be ping.Size, but they are the same size so avoid the extra closure alloc
                    handle.SetTransform(DreamViewOverlay.CreateRenderTargetFlipMatrix(pong.Size, Vector2.Zero));
                    handle.DrawTextureRect(pong.Texture, new Box2(Vector2.Zero, pong.Size));
                }, Color.Black.WithAlpha(0));
            }

            (ping, pong) = (pong, ping);
        }

        renderTargetPool.Return(ping);
        TextureRenderOffset = -(pong.Texture.Size / 2 - frame.Size / 2);
        return pong;
    }

    private void CheckSizeChange() {
        Box2? aabb = null;
        GetWorldAABB(Vector2.Zero, ref aabb);

        if (aabb != _cachedAABB) {
            _cachedAABB = aabb;
            SizeChanged?.Invoke();
        }
    }

    private void DirtyTexture() {
        _textureDirty = true;
        CachedTexture = null;
    }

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

    private struct AppearanceAnimation(TimeSpan start, TimeSpan duration, ImmutableAppearance endAppearance, AnimationEasing easing, AnimationFlags flags, int delay, bool lastInSequence, string? tag, string? command, Action<string>? commandRunner) : IEquatable<AppearanceAnimation> {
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

        public bool Equals(AppearanceAnimation other) {
            return Start == other.Start &&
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
