using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using OpenDreamClient.Interface;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Map;
using OpenDreamShared.Dream;
using Robust.Shared.Console;
using Robust.Shared.Prototypes;
using OpenDreamShared.Rendering;
using OpenDreamClient.Rendering.Particles;
using OpenDreamClient.Interface.Controls.UI;
using Robust.Client.GameObjects;
using Robust.Shared.Map.Components;
using Robust.Shared.Profiling;
using Matrix3x2 = System.Numerics.Matrix3x2;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface.RichText;
using Robust.Shared.Enums;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Overlay for rendering world atoms
/// </summary>
internal sealed partial class DreamViewOverlay : Overlay {
    public static ShaderInstance ColorInstance = default!;
    private ShaderInstance _edgeBleedInstance = default!;
    private ShaderInstance _clearBlackInstance = default!;
    private ShaderInstance _srgbDecodeInstance = default!;
    /// <summary>Draws a world texture (raw sRGB bytes) into the sRGB screen unchanged</summary>
    public ShaderInstance SrgbDecodeShader => _srgbDecodeInstance;
    private ShaderInstance _blendOverlayPremultInstance = default!;
    private ShaderInstance _debugBlitInstance = default!;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowWorld;

    public bool ScreenOverlayEnabled = true;
    public bool MouseMapRenderEnabled;

    public int IconSize => _interfaceManager.IconSize;

    /// <summary>
    /// Size of a plane's image: the view plus one tile on each side, as BYOND. A plane master scaled down (TGMC lower
    /// z-levels) shows that margin at the view edge; without it the edge was black.
    /// </summary>
    private Vector2i PlaneSize(Vector2i viewportSize) => viewportSize + new Vector2i(2 * IconSize, 2 * IconSize);

    /// <summary>Where a plane's image goes on the view: the margin falls outside</summary>
    private Box2 PlaneBox(DreamPlane plane, Vector2i viewportSize) => plane.HasMargin
        ? Box2.FromTwoPoints(new Vector2(-IconSize), viewportSize + new Vector2(IconSize))
        : Box2.FromTwoPoints(Vector2.Zero, viewportSize);

    public Texture? MouseMap {
        get {
            UseMouseMap();
            return _mouseMapRenderTarget?.Texture;
        }
    }

    public readonly Dictionary<int, DreamPlane> Planes = new();
    public readonly ShaderInstance BlockColorInstance;
    private readonly Dictionary<Color, RendererMetaData> _mouseMapLookup = new();

    public Dictionary<Color, RendererMetaData> MouseMapLookup {
        get {
            UseMouseMap();
            return _mouseMapLookup;
        }
    }

    public Color AddToMouseMap(RendererMetaData sprite) {
        var color = MouseMapColor.Of(_mouseMapLookup.Count + 1);
        _mouseMapLookup[color] = sprite;
        return color;
    }

    public void AddMouseMapBox(MouseMapBox box) => _mouseMapBoxes.Add(box);

    /// <summary>A box drawn into the last mouse map: the atom, and the matrix from the box to mouse map pixels.
    /// Frame is the main icon's part, used for icon-x/icon-y. Menu is where the right-click menu lists the atom.</summary>
    public readonly record struct MouseMapBox(EntityUid ClickUid, bool IsScreen, Matrix3x2 ToMouseMap, Box2 Area,
        RendererMetaData? Sprite, Box2 Frame, Box2 Menu) {
        // Inverted on demand, since only clicks and the context menu need it
        public Matrix3x2 FromMouseMap => Matrix3x2.Invert(ToMouseMap, out var inverse) ? inverse : default;
    }

    /// <summary>Each box drawn into the last mouse map, also those under others (the right-click menu lists them all)</summary>
    public List<MouseMapBox> MouseMapBoxes {
        get {
            UseMouseMap();
            return _mouseMapBoxes;
        }
    }

    private readonly List<MouseMapBox> _mouseMapBoxes = new();

    public readonly Dictionary<string, IRenderTexture> RenderSourceLookup = new();
    public readonly HashSet<EntityUid> EntitiesInView = new();

    private const LookupFlags MapLookupFlags = LookupFlags.Approximate | LookupFlags.Uncontained;
    private static readonly ProtoId<ShaderPrototype> BlockColorShader = "blockcolor";
    private static readonly ProtoId<ShaderPrototype> ColorShader = "color";
    private static readonly ProtoId<ShaderPrototype> BlendOverlayShader = "blend_overlay";
    private static readonly ProtoId<ShaderPrototype> BlendAddShader = "blend_add";
    private static readonly ProtoId<ShaderPrototype> BlendSubtractShader = "blend_subtract";
    private static readonly ProtoId<ShaderPrototype> BlendMultiplyShader = "blend_multiply";
    private static readonly ProtoId<ShaderPrototype> BlendInsetOverlayShader = "blend_inset_overlay";

    [Dependency] private IDreamInterfaceManager _interfaceManager = default!;
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private ParticlesManager _particlesManager = default!;
    [Dependency] private IEntitySystemManager _entitySystemManager = default!;
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IPrototypeManager _protoManager = default!;
    [Dependency] private ProfManager _prof = default!;
    [Dependency] private IResourceCache _resourceCache = default!;
    [Dependency] private MarkupTagManager _tagManager = default!;
    [Dependency] private OpenDreamClient.Resources.IDreamResourceManager _dreamResourceManager = default!;
    [Dependency] private Robust.Shared.Configuration.IConfigurationManager _configManager = default!;
    [Dependency] private Robust.Shared.Timing.IGameTiming _gameTiming = default!;

    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.view");

    private readonly TransformSystem _transformSystem;
    private readonly MapSystem _mapSystem;
    private readonly EntityLookupSystem _lookupSystem;
    private readonly ClientAppearanceSystem _appearanceSystem;
    private readonly ClientScreenOverlaySystem _screenOverlaySystem;
    private readonly ClientImagesSystem _imagesSystem;
    private readonly ClientAreaSystem _areaSystem;
    private readonly DMISpriteSystem _spriteSystem;
    private readonly AtomGlideSystem _atomGlideSystem;
    private readonly DreamLevelSystem _levelSystem;
    private readonly EntityQuery<DMISpriteComponent> _spriteQuery;
    private readonly EntityQuery<TransformComponent> _xformQuery;
    private readonly EntityQuery<DreamMobSightComponent> _mobSightQuery;

    private readonly List<RendererMetaData> _spriteContainer = new();

    private readonly Dictionary<BlendMode, ShaderInstance> _blendModeInstances;
    // The free ones are for turned grids, see freevertex.swsl
    private readonly ShaderInstance _gridEraseInstance, _gridEraseFreeInstance;
    private readonly ShaderInstance _gridEraseShapeInstance, _gridEraseShapeFreeInstance;

    /// <summary>Keep-together groups being drawn into their texture now (they can nest)</summary>
    private int _keepTogetherDepth;

    private IRenderTexture? _mouseMapRenderTarget;
    private IRenderTexture? _baseRenderTarget;
    /// <summary>The base image of the other map scale (smooth rotations), kept while the option is on</summary>
    private IRenderTexture? _spareBaseRenderTarget;
    private readonly Dictionary<string, MapControlRenderState> _mapControlRenderStates = new();
    private readonly RenderTargetPool _renderTargetPool;
    private readonly Stack<RendererMetaData> _rendererMetaDataRental = new();
    private readonly Stack<RendererMetaData> _rendererMetaDataToReturn = new();
    private int _sortIndex;

    /// <summary>
    /// Sort id of the turf being collected (atoms with no entity). It is below 0, so turfs stay under movables
    /// on the same layer. BYOND draws turfs of one layer from the north-east corner: a turf's overlay or filter
    /// that spills onto the west or south turf is under that turf. A turf's overlays stay with their turf.
    /// </summary>
    private int _turfSortId;
    private readonly Dictionary<VisVariantKey, VisVariant> _visVariants = new();
    private uint _drawFrame;
    [Dependency] private MapTextRenderer _mapTextRenderer = default!;


    //Used for supressing the "No Literals" warning on shader index lookups
    private static class OdShaderId {
        public const string
            BlockColor = "blockcolor",
            Color = "color",
            EdgeBleed = "edge_bleed",
            ClearBlack = "clear_black",
            SrgbDecode = "srgb_decode",
            BlendOverlay = "blend_overlay",
            BlendOverlayPremult = "blend_overlay_premult",
            DebugBlit = "debug_blit",
            BlendAdd = "blend_add",
            BlendSubtract = "blend_subtract",
            BlendMultiply = "blend_multiply",
            BlendInsetOverlay = "blend_inset_overlay",
            GridErase = "grid_erase",
            GridEraseShape = "grid_erase_shape",
            ShipFade = "ship_fade",
            ShipShadow = "ship_shadow",
            ShipShadowShape = "ship_shadow_shape",
            Unshaded = "unshaded",
            BloomBright = "bloom_bright",
            BloomGrow = "bloom_grow",
            EngineLight = "engine_light",
            EngineLightFade = "engine_light_fade",
            EngineFov = "engine_fov",
            EngineFovFade = "engine_fov_fade",
            EngineFillDown = "engine_fill_down",
            EngineFillBlur = "engine_fill_blur",
            EngineFillCombine = "engine_fill_combine",
            EngineLightKept = "engine_light_kept";
    }

    /// <summary>Map overlays made since start: one a connection (test probe)</summary>
    public static long OverlaysMade;

    public DreamViewOverlay(RenderTargetPool renderTargetPool) {
        OverlaysMade++;
        IoCManager.InjectDependencies(this);
        _renderTargetPool = renderTargetPool;
        _transformSystem = _entitySystemManager.GetEntitySystem<TransformSystem>();
        _mapSystem = _entitySystemManager.GetEntitySystem<MapSystem>();
        _lookupSystem = _entitySystemManager.GetEntitySystem<EntityLookupSystem>();
        _appearanceSystem = _entitySystemManager.GetEntitySystem<ClientAppearanceSystem>();
        _screenOverlaySystem = _entitySystemManager.GetEntitySystem<ClientScreenOverlaySystem>();
        _imagesSystem = _entitySystemManager.GetEntitySystem<ClientImagesSystem>();
        _areaSystem = _entitySystemManager.GetEntitySystem<ClientAreaSystem>();
        _spriteSystem = _entitySystemManager.GetEntitySystem<DMISpriteSystem>();
        _atomGlideSystem = _entitySystemManager.GetEntitySystem<AtomGlideSystem>();
        _levelSystem = _entitySystemManager.GetEntitySystem<DreamLevelSystem>();
        _gridGlideSystem = _entitySystemManager.GetEntitySystem<GridGlideSystem>();
        _spriteQuery = _entityManager.GetEntityQuery<DMISpriteComponent>();
        _xformQuery = _entityManager.GetEntityQuery<TransformComponent>();
        _mobSightQuery = _entityManager.GetEntityQuery<DreamMobSightComponent>();

        _sawmill.Debug("Loading shaders...");
        BlockColorInstance = _protoManager.Index<ShaderPrototype>(OdShaderId.BlockColor).InstanceUnique();
        _srgbDecodeInstance = _protoManager.Index<ShaderPrototype>(OdShaderId.SrgbDecode).InstanceUnique();
        ColorInstance = _protoManager.Index<ShaderPrototype>(OdShaderId.Color).InstanceUnique();
        // A uniform an instance does not set keeps the program's last value: an HSL colour filter (TG-50, /tg/
        // spraycan) left colorSpace 2 for every colour-matrix pass after it
        ColorInstance.SetParameter("colorSpace", 0);
        _edgeBleedInstance = _protoManager.Index<ShaderPrototype>(OdShaderId.EdgeBleed).InstanceUnique();
        _clearBlackInstance = _protoManager.Index<ShaderPrototype>(OdShaderId.ClearBlack).InstanceUnique();
        _gridEraseInstance = _protoManager.Index<ShaderPrototype>(OdShaderId.GridErase).InstanceUnique();
        _gridEraseShapeInstance = _protoManager.Index<ShaderPrototype>(OdShaderId.GridEraseShape).InstanceUnique();
        _gridEraseFreeInstance = _gridEraseInstance.Duplicate();
        _gridEraseShapeFreeInstance = _gridEraseShapeInstance.Duplicate();
        _gridEraseInstance.SetParameter("freeVertex", false);
        _gridEraseShapeInstance.SetParameter("freeVertex", false);
        _gridEraseFreeInstance.SetParameter("freeVertex", true);
        _gridEraseShapeFreeInstance.SetParameter("freeVertex", true);
        _blendModeInstances = new(6) {
            {BlendMode.Default, _protoManager.Index<ShaderPrototype>(OdShaderId.BlendOverlay).InstanceUnique()}, //BLEND_DEFAULT (Same as BLEND_OVERLAY when there's no parent)
            {BlendMode.Overlay, _protoManager.Index<ShaderPrototype>(OdShaderId.BlendOverlay).InstanceUnique()}, //BLEND_OVERLAY
            {BlendMode.Add, _protoManager.Index<ShaderPrototype>(OdShaderId.BlendAdd).InstanceUnique()}, //BLEND_ADD
            {BlendMode.Subtract, _protoManager.Index<ShaderPrototype>(OdShaderId.BlendSubtract).InstanceUnique()}, //BLEND_SUBTRACT
            {BlendMode.Multiply, _protoManager.Index<ShaderPrototype>(OdShaderId.BlendMultiply).InstanceUnique()}, //BLEND_MULTIPLY
            {BlendMode.InsertOverlay, _protoManager.Index<ShaderPrototype>(OdShaderId.BlendInsetOverlay).InstanceUnique()} //BLEND_INSET_OVERLAY //TODO
        };

        // Set the default parameters for each blend mode
        foreach (var shader in _blendModeInstances.Values) {
            shader.SetParameter("colorMatrix", ColorMatrix.Identity.GetMatrix4());
            shader.SetParameter("offsetVector", ColorMatrix.Identity.GetOffsetVector());
            shader.SetParameter("isPlaneMaster", false);
            shader.SetParameter("premultAlpha", 1f);
        }

        _blendOverlayPremultInstance = _protoManager.Index<ShaderPrototype>(OdShaderId.BlendOverlayPremult).InstanceUnique();
        _blendOverlayPremultInstance.SetParameter("colorMatrix", ColorMatrix.Identity.GetMatrix4());
        _blendOverlayPremultInstance.SetParameter("offsetVector", ColorMatrix.Identity.GetOffsetVector());
        _blendOverlayPremultInstance.SetParameter("premultAlpha", 1f);

        _debugBlitInstance = _protoManager.Index<ShaderPrototype>(OdShaderId.DebugBlit).InstanceUnique();
        _debugBlitInstance.SetParameter("showAlpha", false);
        InitPixelArtShaders();
    }

    // TEMP perf diagnostic for the input-lag investigation.
    private readonly System.Diagnostics.Stopwatch _perfWatch = new();
    private int _perfFrames;
    private int _mouseMapLogFrame;
    private double _perfTotalMs;
    private double _perfWorstMs;
    private int _perfSprites;
    private int _perfScreenSprites;

    /// <summary>Engine GPU stats are on (cvar display.gpu_stats): mark the parts of the map drawing</summary>
    internal static bool GpuTags;
    partial void ReadGpuTags();
    /// <summary>Since start, for the test probe: sprites of drawn map frames, bilinear copies made, full renders</summary>
    public static long SpritesDrawn, SmoothPasses, FullRenders, FloatOrderLists;
    /// <summary>Since start, for the test probe: keep-together group textures drawn, maptext texts laid out and drawn</summary>
    public static long KeepTogetherDraws, MaptextDraws, KeepTogetherGroups, KeepTogetherMembers;
    /// <summary>Test probe "hiddenlights": entities of the view worked on, hidden light objects left out at once</summary>
    public static long EntitiesWorked, HiddenLightsSkipped;
    public static bool SkipHiddenLights = true;
    /// <summary>Since start, for the test probe: turfs in vis_contents looked at (multi-z holes show the level below)</summary>
    public static long VisTurfsDrawn;
    /// <summary>Since start, for the test probe: planes made (each a full size render target)</summary>
    public static long PlanesMade;
    internal static IClyde? GpuClyde;
    /// <summary>Counts for RENDERPERF, summed over its frames</summary>
    internal static long PerfFilterPasses, PerfParticleSystems, PerfParticles, PerfKeepTogether, PerfPlanesDrawn, PerfMouseMapSprites, PerfMaptext, PerfFullRenders, PerfEmptyPlanes, PerfEmptyPlanesFx, PerfParticleDrawTicks, PerfDirectPlanes;

    internal static void GpuTag(string? tag) {
        if (GpuTags)
            GpuClyde?.GpuSection(tag);
    }

    /// <summary>A sprite of the last frame, copied out for the test probe. Pixel positions are in the map's render target, origin bottom left.</summary>
    /// <summary>A drawn sprite for the test probe. Transform is BYOND's (a, b, c, d, e, f); Color and Alpha as drawn.</summary>
    public readonly record struct ProbeSprite(EntityUid Uid, EntityUid ClickUid, string? Name, string? IconState, bool IsScreen,
        bool IsMaptext, float X, float Y, float Width, float Height, int Plane, float Layer, int Dir, MouseOpacity MouseOpacity) {
        public float[] Transform { get; init; } = [];
        public float[] Color { get; init; } = [];
        public float Alpha { get; init; }
        /// <summary>The maptext as drawn, or null</summary>
        public string? MaptextText { get; init; }
        /// <summary>The filters as drawn (animated vars at this frame), or null</summary>
        public string? FiltersText { get; init; }
        /// <summary>Side-map sort row</summary>
        public int SortRow { get; init; }
        /// <summary>Side-map place of more than one row (pixel_y or bounds): the spanning-sprite pass looks at it</summary>
        public bool Spans { get; init; }
    }

    /// <summary>Set by the test probe; the next Draw fills <see cref="ProbeSnapshot"/>.</summary>
    public bool ProbeSnapshotRequested;
    public List<ProbeSprite>? ProbeSnapshot;
    /// <summary>Set by the test probe ("mapscreen ID"); the next draw of that map control fills <see cref="ProbeMapSnapshot"/>.</summary>
    public string? ProbeMapControlRequest;
    public List<ProbeSprite>? ProbeMapSnapshot;
    public Vector2i ProbeMapViewportSize;
    public List<string>? ProbeMapGroups;

    /// <summary>Probe "framewatch": frames still to record, and per frame (map drawn, plane masters drawn)</summary>
    public int ProbeWatchFramesLeft;
    public readonly List<(bool Drawn, int PlaneMasters)> ProbeWatch = new();
    /// <summary>Per watched frame, the planes that had a plane master (sorted, comma separated)</summary>
    public readonly List<string> ProbeWatchPlanes = new();
    /// <summary>Per watched frame: eye entity and place, sprites, screen sprites</summary>
    public readonly List<string> ProbeWatchInfo = new();
    /// <summary>Per watched frame: ms, eye, its drawn place, eye sprites drawn/all, screen sprites drawn/all, changes</summary>
    public readonly List<string> ProbeWatchDetail = new();
    public readonly System.Diagnostics.Stopwatch ProbeWatchClock = new();
    private Dictionary<EntityUid, string>? _probeLastScreen;
    private HashSet<EntityUid>? _probeLastDrawn;
    private string ProbeMs() => ProbeWatchClock.Elapsed.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture);
    public Vector2i ProbeViewportSize => _probeViewportSize;
    private Vector2 _probeOrigin;
    private Vector2i _probeViewportSize;

    /// <summary>Rows covered by bounds of this size in pixels (at least one)</summary>
    private int BoundRows(Vector2i boundSize) {
        return Math.Max(1, (int)MathF.Ceiling(boundSize.Y / (float)IconSize));
    }

    /// <summary>Test probe: the names of the turfs (and areas) drawn in the last frame</summary>
    public void ProbeDrawnTurfs(HashSet<string> names) {
        names.Clear();
        foreach (var sprite in _spriteContainer) {
            if (!sprite.IsScreen && sprite.Uid == EntityUid.Invalid && sprite.MainIcon?.Appearance?.Name is { } name)
                names.Add(name);
        }
    }

    private List<ProbeSprite> TakeProbeSnapshot() {
        var result = new List<ProbeSprite>(_spriteContainer.Count);
        foreach (var sprite in _spriteContainer) {
            var appearance = sprite.MainIcon?.Appearance;
            var texture = sprite.RenderedTexture;
            // Same position the mouse map draws at
            var pos = (sprite.Position - _probeOrigin) * IconSize - sprite.KeepTogetherPixelOffset;
            if (sprite.MainIcon != null)
                pos += sprite.MainIcon.TextureRenderOffset;
            if (sprite.GridToView is { } toView && texture != null) {
                var half = new Vector2(texture.Width, texture.Height) / 2;
                pos = Vector2.Transform(pos + half, GridPixelMatrix(toView, -_probeOrigin, IconSize)) - half;
            }

            result.Add(new ProbeSprite(sprite.Uid, sprite.ClickUid, appearance?.Name, appearance?.IconState, sprite.IsScreen,
                sprite.Maptext != null, pos.X, pos.Y, texture?.Width ?? 0, texture?.Height ?? 0, sprite.Plane,
                sprite.Layer, (int)(appearance?.Direction ?? 0), sprite.MouseOpacity) {
                Transform = [sprite.TransformToApply.M11, sprite.TransformToApply.M21, sprite.TransformToApply.M31,
                    sprite.TransformToApply.M12, sprite.TransformToApply.M22, sprite.TransformToApply.M32],
                Color = [sprite.ColorToApply.R, sprite.ColorToApply.G, sprite.ColorToApply.B, sprite.ColorToApply.A],
                Alpha = sprite.AlphaToApply,
                MaptextText = sprite.Maptext,
                FiltersText = appearance is { Filters.Length: > 0 } ? string.Join(";", appearance.Filters.Select(f => f.ToString())) : null,
                SortRow = sprite.SortRow,
                Spans = sprite.SpansRows && sprite.MapFormat == MapFormat.Side && InPlaceRun(sprite, sprite)
            });
        }

        return result;
    }

    protected override void Draw(in OverlayDrawArgs args) {
        if (args.Viewport == _mouseMapViewport && _mouseMapViewport != null) {
            DrawLateMouseMap(args.WorldHandle);
            return;
        }

        using var _ = _prof.Group("Dream View Overlay");
        if (StencilProbeRequested)
            RunStencilProbe(args.WorldHandle);

        EntityUid? eye = _playerManager.LocalSession?.AttachedEntity;
        // Another player is attached to the eye's atom, so we're attached to a marker on it
        if (eye != null && !_spriteQuery.HasComponent(eye) && _xformQuery.TryGetComponent(eye, out var marker) &&
            _spriteQuery.HasComponent(marker.ParentUid))
            eye = marker.ParentUid;
        if (eye == null) {
            if (ProbeWatchFramesLeft > 0) {
                ProbeWatchFramesLeft--;
                ProbeWatch.Add((false, 0));
                ProbeWatchPlanes.Add("not drawn");
                ProbeWatchInfo.Add("no eye");
                ProbeWatchDetail.Add(ProbeMs() + " no eye");
            }

            return;
        }

        _perfWatch.Restart();
        GpuClyde = _clyde;
        ReadGpuTags();
        ReadSmoothRotate();

        // The map's style each frame, not only at the first maptext: its fonts are fetched before a maptext needs them
        if (_interfaceManager.DefaultMap is {} styleMap) {
            _mapTextRenderer.SetMapStyle(styleMap.MapDescriptor.Style.Value,
                styleMap.MapDescriptor.FontFamily.Value, (int)styleMap.MapDescriptor.FontSize.Value);
        }

        //Main drawing of sprites happens here
        _heldThisFrame = false;
        try {
            var viewportSize = (Vector2i)(args.Viewport.Size / args.Viewport.RenderScale);

            DrawAll(args, eye.Value, viewportSize);
        } catch (Exception e) {
            _heldThisFrame = false;
            _drawnView = null;
            StopChanges();
            _sawmill.Error($"Error occurred while rendering frame. Error details:\n{e.Message}\n{e.StackTrace}");
        }

        DipFrameEnd();
        if (ProbeSnapshotRequested) {
            ProbeSnapshotRequested = false;
            ProbeSnapshot = TakeProbeSnapshot();
        }

        if (ProbeWatchFramesLeft > 0) {
            ProbeWatchFramesLeft--;
            var planeMasters = 0;
            foreach (var sprite in _spriteContainer) {
                if (sprite.IsPlaneMaster)
                    planeMasters++;
            }

            ProbeWatch.Add((true, planeMasters));
            // Plane masters by plane, and screen relays ("r" and their render_source)
            var planes = new List<string>();
            foreach (var sprite in _spriteContainer) {
                if (sprite.IsPlaneMaster)
                    planes.Add(sprite.Plane.ToString(CultureInfo.InvariantCulture));
                else if (sprite.IsScreen && sprite.RenderSource != null)
                    planes.Add($"r{sprite.RenderSource}|{sprite.Plane}");
            }

            planes.Sort(StringComparer.Ordinal);
            ProbeWatchPlanes.Add(string.Join(",", planes));
            var screenSprites = 0;
            int screenDrawn = 0, selfAll = 0, selfDrawn = 0;
            var screenNow = new Dictionary<EntityUid, string>();
            var drawnNow = new HashSet<EntityUid>();
            foreach (var sprite in _spriteContainer) {
                var hasTexture = sprite.RenderedTexture is { Width: > 0 };
                if (!sprite.IsScreen) {
                    if (sprite.ClickUid == eye.Value) {
                        selfAll++;
                        if (hasTexture)
                            selfDrawn++;
                    }

                    continue;
                }

                screenSprites++;
                if (hasTexture) {
                    screenDrawn++;
                    drawnNow.Add(sprite.Uid);
                }

                screenNow.TryAdd(sprite.Uid,
                    $"{sprite.MainIcon?.Appearance?.Name}|p{sprite.Plane}|{(sprite.RenderSource != null ? "src" : "")}{(sprite.RenderTarget != null ? "tgt" : "")}");
            }

            // Screen objects that came or went since the last watched frame, grouped
            if (ProbeWatchInfo.Count == 0)
                _probeLastScreen = null;
            if (_probeLastScreen != null) {
                var changes = new SortedDictionary<string, int>();
                foreach (var (uid, what) in screenNow) {
                    if (!_probeLastScreen.ContainsKey(uid))
                        changes["+" + what] = changes.GetValueOrDefault("+" + what) + 1;
                }

                foreach (var (uid, what) in _probeLastScreen) {
                    if (!screenNow.ContainsKey(uid))
                        changes["-" + what] = changes.GetValueOrDefault("-" + what) + 1;
                }

                if (changes.Count > 0)
                    ProbeWatchInfo.Add("screen " + string.Join(" ", changes.Take(12).Select(c => $"{c.Key}x{c.Value}")));
            }

            _probeLastScreen = screenNow;

            var eyePlace = _xformQuery.TryGetComponent(eye.Value, out var eyeXform)
                ? GetLogicalMapCoordinates(eye.Value, eyeXform).ToString()
                : "no transform";
            ProbeWatchInfo.Add($"eye {eye.Value} {eyePlace} sprites {_spriteContainer.Count} screen {screenSprites}");
            if (ProbeWatchDetail.Count == 0)
                _probeLastDrawn = null;
            int drawnGone = 0, drawnCame = 0;
            if (_probeLastDrawn != null) {
                foreach (var uid in _probeLastDrawn)
                    if (!drawnNow.Contains(uid))
                        drawnGone++;
                foreach (var uid in drawnNow)
                    if (!_probeLastDrawn.Contains(uid))
                        drawnCame++;
            }

            _probeLastDrawn = drawnNow;
            // Why the eye is not drawn, and screen objects not ready (no entity or sprite, no look, no icon file)
            string eyeWhy;
            if (!_spriteQuery.TryGetComponent(eye.Value, out var eyeSprite))
                eyeWhy = "nosprite";
            else if (eyeSprite.Icon.Appearance == null)
                eyeWhy = "nolook";
            else if (eyeSprite.Icon.DMI == null)
                eyeWhy = "nodmi";
            else if (eyeXform != null && eyeXform.ParentUid != eyeXform.GridUid)
                eyeWhy = "notongrid";
            else
                eyeWhy = EntitiesInView.Contains(eye.Value) ? "ok" : "notinview";
            int scrNoEnt = 0, scrNoLook = 0, scrNoDmi = 0;
            foreach (var net in _screenOverlaySystem.ScreenObjects) {
                if (!_entityManager.TryGetEntity(net, out var uid) || !_spriteQuery.TryGetComponent(uid, out var scr))
                    scrNoEnt++;
                else if (scr.Icon.Appearance == null)
                    scrNoLook++;
                else if (scr.Icon.DMI == null && scr.Icon.Appearance.Icon != null)
                    scrNoDmi++;
            }

            var drawnAt = eyeXform != null ? eyeXform.LocalPosition : Vector2.Zero;
            ProbeWatchDetail.Add(ProbeMs() + $" eye {eye.Value} at {drawnAt.X.ToString("F2", CultureInfo.InvariantCulture)},{drawnAt.Y.ToString("F2", CultureInfo.InvariantCulture)} self {selfDrawn}/{selfAll} screen {screenDrawn}/{screenSprites} +{drawnCame} -{drawnGone} held {ProbeHeldEye} why {eyeWhy} objs {_screenOverlaySystem.ScreenObjects.Count} noent {scrNoEnt} nolook {scrNoLook} nodmi {scrNoDmi} waitlooks {_appearanceSystem.WaitingAppearances} tick {_gameTiming.CurTick.Value} looksev {_appearanceSystem.LastNewAppearances}");
            var frameMs = _gameTiming.RealFrameTime.TotalMilliseconds;
            if (frameMs > 40)
                ProbeWatchInfo.Add($"long frame {frameMs:F0} ms");
        }

        // A held frame uses no filter: it must not drop them
        if (!_heldThisFrame) {
            _appearanceSystem.CleanUpUnusedFilters();
            _appearanceSystem.ResetFilterUsageFlags();
            DreamIcon.SharedColorFrames.EndFrame();
            DreamIcon.SharedSmoothFrames.EndFrame();
            EndFrameCaches();
        }

        CleanUpVisVariants();

        // The mouse map reads these too
        if (!_mouseMapWaits) {
            RenderSourceLookup.Clear();
            _drawnTargetOrigins.Clear();
            _drawnTargetContents.Clear();
        }

        _filledRenderTargets.Clear();
        _clearRenderTargets.Clear();
        _smoothSources.Clear();
        _foreignSourceThisFrame = false;

        _renderTargetPool.HandleEndOfFrame(_gameTiming.RealTime);

        //RendererMetaData objects get reused instead of garbage collected
        ReturnMetaData();

        _perfWatch.Stop();
        var ms = _perfWatch.Elapsed.TotalMilliseconds;
        _perfTotalMs += ms;
        _perfWorstMs = Math.Max(_perfWorstMs, ms);
        TestProbeHook.FramesDrawn++;
        if (_appearanceSystem.WaitingAppearances > 0)
            TestProbeHook.FramesWaitingAppearance++;
        if (++_perfFrames >= 120 && _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.DebugRenderPerf)) {
            _sawmill.Info(
                $"RENDERPERF avg={_perfTotalMs / _perfFrames:F2}ms worst={_perfWorstMs:F2}ms " +
                $"sprites={_perfSprites} screenSprites={_perfScreenSprites} " +
                $"fps={_gameTiming.FramesPerSecondAvg:F0} frame={_gameTiming.RealFrameTimeAvg.TotalMilliseconds:F2}ms " +
                $"planes={PerfPlanesDrawn / (double)_perfFrames:F1} emptyPlanes={PerfEmptyPlanes / (double)_perfFrames:F1} " +
                $"emptyPlanesFx={PerfEmptyPlanesFx / (double)_perfFrames:F1} filterPasses={PerfFilterPasses / (double)_perfFrames:F1} " +
                $"kt={PerfKeepTogether / (double)_perfFrames:F1} psys={PerfParticleSystems / (double)_perfFrames:F1} " +
                $"particles={PerfParticles / (double)_perfFrames:F0} mousemapSprites={PerfMouseMapSprites / (double)_perfFrames:F0} " +
                $"maptext={PerfMaptext / (double)_perfFrames:F1} fullRenders={PerfFullRenders / (double)_perfFrames:F1} " +
                $"psysAll={Particles.ParticlesManager.PerfSystems} emitters={Particles.ParticlesManager.PerfEmitters} pupdate={Particles.ParticlesManager.PerfUpdateTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _perfFrames:F2}ms pdraw={PerfParticleDrawTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _perfFrames:F2}ms " +
                $"directPlanes={PerfDirectPlanes / (double)_perfFrames:F1} held={FramesHeld} rendered={FramesRendered}");
        }

        if (_perfFrames >= 120) {
            _perfFrames = 0;
            _perfTotalMs = 0;
            _perfWorstMs = 0;
            PerfFilterPasses = PerfParticleSystems = PerfParticles = PerfKeepTogether = PerfPlanesDrawn = PerfMouseMapSprites = PerfMaptext = PerfFullRenders = PerfEmptyPlanes = PerfEmptyPlanesFx = PerfDirectPlanes = 0;
            Particles.ParticlesManager.PerfUpdateTicks = 0;
            PerfParticleDrawTicks = 0;
        }
    }

    private void DrawAll(OverlayDrawArgs args, EntityUid eye, Vector2i viewportSize) {
        _currentEye = eye;
        ClearEngineLight();
        UpdateEngineLightHidden();
        if (!_xformQuery.TryGetComponent(eye, out var eyeTransform))
            return;

        var mobSight = GetMobSight(eye, out _sightMob);
        var seeVis = SeeInvisible(mobSight);
        _lightSeeVis = seeVis;
        var sight = mobSight?.Sight ?? 0;
        _viewSight = sight;

        var worldHandle = args.WorldHandle;
        SplitStart();
        // The map is drawn from a corner on whole pixels, as BYOND scrolls it. During a glide the eye is at a part of a
        // pixel. A sprite with a transform is sampled bilinear, so at each new part its edges changed (TGMC's turned
        // blood and oil decals flickered). The image still goes to the eye's own corner, so screen objects stay put.
        var worldAABB = args.WorldAABB;
        var corner = worldAABB.BottomLeft;
        worldAABB = worldAABB.Translated(new Vector2(MathF.Round(corner.X * IconSize), MathF.Round(corner.Y * IconSize)) / IconSize - corner);
        _probeOrigin = worldAABB.BottomLeft;
        _probeViewportSize = viewportSize;
        if (args.Viewport.Eye is { } viewEye)
            _mouseMapEye = viewEye.Position;
        var mapControlId = (args.ViewportControl as ScalingViewport)?.MapControlId;
        MapScale = MapScaleFor(args, mapControlId);
        _mapScaledTextures.Clear();

        var eyeCoords = GetLogicalMapCoordinates(eye, eyeTransform);
        if (!TryGetEyeGrid(eyeTransform, eyeCoords, out var gridUid, out var grid)) {
            ResetViewFrame(mapControlId);
            _drawnView = null; // Not held: the next frame on a grid is drawn in full
            FramesRendered++;
            RefreshRenderTargets(args.WorldHandle, viewportSize);

            DropLateMouseMap();
            _changesOn = _screenKept = _holdReady = false; // Nothing reads the changes in these frames
            _spriteContainer.Clear();
            _sortIndex = 0;
            ClearDrawnTargetOwners();
            CollectScreenObjects(seeVis, worldAABB.BottomLeft, mapControlId);
            if (mapControlId == null)
                NoteTurnedSprites();
            _spriteContainer.Sort();
        _perfSprites = _spriteContainer.Count;
            _perfSprites = _spriteContainer.Count;

            NoPlaneKeys();
            ClearPlanes();
            ProcessSprites(worldHandle, viewportSize, worldAABB);
            DrawPlanes(worldHandle, worldAABB);

            DrawMapImage(worldHandle, args.WorldAABB.BottomLeft);
            return;
        }

        SetViewFrame(gridUid, eyeCoords.MapId, worldAABB, args.WorldAABB, mapControlId, out var viewAABB, out var lookupBox);
        var drawBox = DrawBox(viewAABB);
        _probeOrigin = drawBox.BottomLeft;

        using (_prof.Group("lookup")) {
            //TODO use a sprite tree.
            //the scaling is to attempt to prevent pop-in, by getting sprites that are *just* offscreen
            // The lookup adds to the set. Not cleared, it kept all entities seen before, also those of other levels:
            // after a z change they blocked sight and were drawn. The eye's level, as the tiles: for a frame after a
            // z change the viewport's map is still the old one.
            if (!StartChanges(gridUid, eyeCoords.MapId, lookupBox, mapControlId)) {
                EntitiesInView.Clear();
                _lookupSystem.GetEntitiesIntersecting(eyeCoords.MapId, lookupBox.Scale(1.2f), EntitiesInView, MapLookupFlags);
            }

            ClearVisTurfContents();
            _visTurfAdded.Clear();
            _visTurfChunks.Clear();
            _visTurfArea = lookupBox.Scale(1.2f);

            // The atoms of a grid on another level's map are its children. The client's lookup did not find them
            // after the grid came to this map.
            var near = lookupBox.Scale(1.2f);
            if (_viewGridRank > 0)
                AddGridChildren(gridUid, near);
            foreach (var other in _otherGrids) {
                if (_otherGridFrames[other.Owner].Rank > 0)
                    AddGridChildren(other.Owner, near);
            }
        }

        LogSpriteCensus(args.MapId, worldAABB, seeVis);
        SplitMark(0);

        var eyeTile = _mapSystem.GetTileRef(gridUid, grid, ViewTile(gridUid, grid, eyeCoords.Position));
        var eyeBox = EyeViewBox(viewAABB, mapControlId);
        _drawnEyePoint = DrawnEyePoint(eyeTransform, gridUid, eyeTile);
        var tiles = CalculateTileVisibility(gridUid, grid, eyeTile, seeVis, eyeBox, fillEmpty: _otherGrids.Count > 0);
        CountEdgeGap(eyeTile, eyeBox);
        SplitMark(1);

        CollectVisibleSprites(tiles, gridUid, grid, eyeTile, seeVis, sight, viewAABB, lookupBox, mapControlId);
        if (mapControlId == null) {
            NoteTurnedSprites();
            SplitMark(6);
            UpdateEngineLight(gridUid, grid, eyeTile, eyeCoords.MapId, lookupBox);
            SplitMark(SplitLight);
        }
        if (mapControlId == null)
            PlaneHoldFrameStart();
        if (HoldWhyOn)
            WhyBeforeHold();
        _heldThisFrame = CanHoldFrame(viewportSize, drawBox, mapControlId);
        if (HoldWhyOn && mapControlId == null)
            NoteHoldWhy(drawBox);
        SplitMark(6);
        var holdCheck = _heldThisFrame && HoldVerifyOn ? StartHoldCheck() : null;
        if (_heldThisFrame) {
            FramesHeld++;
        } else {
            FramesRendered++;
            SpritesDrawn += _spriteContainer.Count;
            DropLateMouseMap();
            RefreshRenderTargets(args.WorldHandle, viewportSize);
            ClearPlanes();
            SplitMark(7);
            ProcessSprites(worldHandle, viewportSize, drawBox);
            var culled = mapControlId == null ? MarkCovered(drawBox, viewportSize) : 0;
            SplitMark(8);
            _planeHoldViewport = viewportSize;
            _planeHoldBox = drawBox;
            PlanesHeldThisFrame = 0;
            _planeHoldMain = mapControlId == null;
            try {
                if (culled > 0 && CoverVerifyOn)
                    DrawPlanesVerified(worldHandle, drawBox);
                else if (_planeHoldMain && PlaneHoldVerifyOn)
                    DrawPlanesHoldVerified(worldHandle, drawBox);
                else
                    DrawPlanes(worldHandle, drawBox);
            } finally {
                _planeHoldMain = false;
            }
            if (ProbeSnapshotRequested || ProbeWatchFramesLeft > 0) {
                foreach (var plane in Planes.Values) {
                    if (plane.Held)
                        PrepareHeldSprites(worldHandle, plane);
                }
            }

            ReadKeptLightCheck();
            if (holdCheck != null)
                EndHoldCheck(holdCheck);
            UnmarkCovered();
            SplitMark(11);
        }

        //At this point all the sprites have been rendered to the base target, now we just draw it to the viewport!
        DrawMapImage(worldHandle, args.WorldAABB.BottomLeft);
        SplitMark(10);
    }

    /// <summary>
    /// sight and see_invisible always come from client.mob, even when client.eye is another atom
    /// </summary>
    private DreamMobSightComponent? GetMobSight(EntityUid eye, out EntityUid sightMob) {
        sightMob = eye;
        if (_interfaceManager.Mob.IsValid() && _entityManager.TryGetEntity(_interfaceManager.Mob, out var mob) &&
            _mobSightQuery.TryGetComponent(mob.Value, out var mobSight)) {
            sightMob = mob.Value;
            return mobSight;
        }

        return _mobSightQuery.CompOrNull(eye);
    }

    // BYOND's default see_invisible is 0. Falling back to 127 meant "see
    // everything invisible" whenever the eye had no sight component - which is
    // what happens while inside a closet or other container - and gave the player
    // free t-ray vision through floors plus a view of abstract landmarks.
    // Invisibility 101 is never visible, not even with see_invisible 101
    private static sbyte SeeInvisible(DreamMobSightComponent? mobSight) =>
        Math.Min(mobSight?.SeeInvisibility ?? 0, (sbyte)100);

    /// <summary>
    /// The base target holds raw sRGB bytes; decode so the viewport's sRGB encode reproduces them exactly on screen.
    /// </summary>
    private void DrawMapImage(DrawingHandleWorld worldHandle, Vector2 bottomLeft) {
        worldHandle.UseShader(_srgbDecodeInstance);
        if (MouseMapRenderEnabled)
            worldHandle.DrawTexture(_mouseMapRenderTarget!.Texture, bottomLeft);
        else if (MapScale == 1)
            worldHandle.DrawTexture(_baseRenderTarget!.Texture, bottomLeft);
        else // Smooth rotations: MapScale pixels a map pixel
            worldHandle.DrawTextureRect(_baseRenderTarget!.Texture,
                Box2.FromDimensions(bottomLeft, (Vector2)_baseRenderTarget.Size / (EyeManager.PixelsPerMeter * MapScale)));
        worldHandle.UseShader(null);
    }

    private int _censusFrames;

    /// <summary>
    /// Periodic one-line census of the sprite pipeline, to pinpoint which stage loses
    /// entities when objects exist server-side but nothing renders. Each count is a
    /// stage: entities with a sprite component at all (replication), entities the
    /// spatial lookup found (lookup trees), entities passing the visibility gate, and
    /// how many of those are still waiting on their appearance (nothing to draw).
    /// </summary>
    private void LogSpriteCensus(MapId mapId, Box2 worldAABB, int seeVis) {
        // Walking every sprite entity costs real frame time at station scale, so this
        // stays off unless explicitly asked for.
        if (!_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.DebugCensus))
            return;

        if (++_censusFrames % 300 != 1)
            return;

        var total = 0;
        var onMap = 0;
        var inBox = 0;
        var samples = 0;
        var offMapSamples = 0;
        var sampleText = "";
        var mapHistogram = new Dictionary<MapId, int>();

        var detached = 0;
        var offMapRoots = 0;
        var metaQuery = _entityManager.GetEntityQuery<MetaDataComponent>();
        var all = _entityManager.AllEntityQueryEnumerator<DMISpriteComponent, TransformComponent>();
        while (all.MoveNext(out var uid, out _, out var xform)) {
            total++;
            if ((metaQuery.GetComponent(uid).Flags & MetaDataFlags.Detached) != 0)
                detached++;
            mapHistogram[xform.MapID] = mapHistogram.GetValueOrDefault(xform.MapID) + 1;

            if (xform.MapID != mapId) {
                if (xform.ParentUid == EntityUid.Invalid)
                    offMapRoots++;

                if (offMapSamples < 3 && xform.ParentUid != EntityUid.Invalid && xform.LocalPosition != System.Numerics.Vector2.Zero) {
                    // The interesting ones: real local coordinates, wrong map - their chain
                    // is rooted somewhere it shouldn't be. Walk to the root.
                    offMapSamples++;
                    var root = uid;
                    var depth = 0;
                    while (depth < 20 && _xformQuery.GetComponent(root).ParentUid != EntityUid.Invalid) {
                        root = _xformQuery.GetComponent(root).ParentUid;
                        depth++;
                    }

                    var rootHasSprite = _spriteQuery.HasComponent(root);
                    sampleText += $" [CHAIN {_entityManager.GetNetEntity(uid)} local={xform.LocalPosition} depth={depth} root={_entityManager.GetNetEntity(root)} rootSprite={rootHasSprite}]";
                }

                continue;
            }

            onMap++;
            var worldPos = _transformSystem.GetWorldPosition(uid);
            if (!worldAABB.Contains(worldPos)) {
                // These are the mystery: on the right map, but not where the view is.
                if (offMapSamples < 6) {
                    offMapSamples++;
                    sampleText += $" [MAP2-ELSEWHERE {uid} pos={worldPos} parent={xform.ParentUid}]";
                }

                continue;
            }

            inBox++;
            if (samples < 3) {
                samples++;
                sampleText += $" [IN {uid} pos={worldPos} parent={xform.ParentUid}]";
            }
        }

        var histogramText = string.Join(",", mapHistogram.OrderBy(pair => pair.Key.GetHashCode()).Select(pair => $"{pair.Key}:{pair.Value}"));

        // The chains above rooted at net entity 1 - inspect what that root actually is here.
        var rootText = "";
        if (_entityManager.TryGetEntity(new NetEntity(1), out var rootUid)) {
            var rootXform = _xformQuery.GetComponent(rootUid.Value);
            var compNames = string.Join("+", _entityManager.GetComponents(rootUid.Value).Select(c => c.GetType().Name).Take(8));
            rootText = $" net1: uid={rootUid} map={rootXform.MapID} parent={rootXform.ParentUid} comps={compNames}";
        }

        var inView = EntitiesInView.Count;
        var visible = 0;
        var noAppearance = 0;

        foreach (var entity in EntitiesInView) {
            if (!_spriteQuery.TryGetComponent(entity, out var sprite))
                continue;

            if (!_spriteSystem.IsVisible(sprite, _xformQuery.GetComponent(entity), seeVis, worldAABB))
                continue;

            visible++;
            if (sprite.Icon.Appearance == null)
                noAppearance++;
        }

        _sawmill.Debug(
            $"sprite census: map={mapId} aabb={worldAABB} dmiSprites={total} onMap={onMap} inBox={inBox} inView={inView} visible={visible} noAppearance={noAppearance} detached={detached} offMapRoots={offMapRoots} maps=({histogramText}){rootText}{sampleText}");
    }

    /// <summary>
    /// The screen objects of a secondary map control, drawn at 1x into a texture the size of their tile bounds.
    /// The control scales that texture to fit, as BYOND zooms such a map to show all its screen objects.
    /// </summary>
    public Texture? RenderScreenObjectsForMapControl(DrawingHandleWorld handle, Vector2i controlSize, string mapControlId) {
        // Each map has its own render targets. TGMC's camera tablet and console give their map a copy of each plane
        // master, with the same render_target names as the main map's: with one table the main map drew its planes
        // into this map's small targets (the screen went black) and this map read the main map's.
        // It can also reuse the textures that the main map's mouse map still needs.
        DrawLateMouseMap(handle);
        ClearRenderTargetNames();
        try {
            return RenderMapControl(handle, controlSize, mapControlId);
        } finally {
            ClearRenderTargetNames();
        }
    }

    // Drawn render targets (no "*") of this frame's sprites: name -> the atom that keeps the name
    private Dictionary<string, (int NetId, RendererMetaData Sprite, RendererMetaData Placeholder)> _drawnTargetOwners = new();
    private int _drawnTargetCopies;

    private void ClearDrawnTargetOwners() {
        _drawnTargetOwners.Clear();
        _drawnTargetCopies = 0;
    }

    /// <summary>
    /// Many atoms can have the same drawn render_target: TGMC's Mirage illusions copy the Hunter's appearance, so
    /// they get its render_target (ref of the Hunter). BYOND draws each atom as itself, and a render_source gets the
    /// first atom (the oldest). Before, all were drawn into one texture and each atom showed all of them (T50).
    /// Now the oldest atom keeps the name; each other one gets its own target.
    /// </summary>
    private void ShareDrawnTarget(RendererMetaData sprite, RendererMetaData placeholder) {
        var name = sprite.RenderTarget!;
        if (!_drawnTargetOwners.TryGetValue(name, out var owner)) {
            _drawnTargetOwners[name] = (sprite.NetId, sprite, placeholder);
            return;
        }

        var moved = (sprite, placeholder);
        if (sprite.NetId < owner.NetId) {
            _drawnTargetOwners[name] = (sprite.NetId, sprite, placeholder);
            moved = (owner.Sprite, owner.Placeholder);
        }

        var own = string.Concat(name, "\u0001", (++_drawnTargetCopies).ToString(CultureInfo.InvariantCulture));
        moved.Item1.RenderTarget = own;
        moved.Item2.RenderSource = own;
    }

    /// <summary>Drawn render targets of KEEP_TOGETHER groups: the main icon's corner in the target is at -origin (px)</summary>
    private readonly Dictionary<string, Vector2> _drawnTargetOrigins = new();

    /// <summary>The parts of those targets that hold the group and that the right-click menu lists it for</summary>
    private readonly Dictionary<string, (Box2 Content, Box2 Menu)> _drawnTargetContents = new();

    public bool TryDrawnTargetContent(RendererMetaData sprite, out (Box2 Content, Box2 Menu) content) {
        content = default;
        return sprite.HasRenderSource && _drawnTargetContents.TryGetValue(sprite.RenderSource!, out content);
    }

    /// <summary>Where a drawn render target's texture goes from its atom's place (px), as DrawIcon puts it</summary>
    public bool TryDrawnTargetOrigin(RendererMetaData sprite, out Vector2 origin) {
        origin = default;
        return sprite.HasRenderSource && _drawnTargetOrigins.TryGetValue(sprite.RenderSource!, out origin);
    }

    private void ClearRenderTargetNames() {
        RenderSourceLookup.Clear();
        _drawnTargetOrigins.Clear();
        _drawnTargetContents.Clear();
        _renderTargetPlanes.Clear();
        _filledRenderTargets.Clear();
        _clearRenderTargets.Clear();
        _smoothSources.Clear();
        _foreignSourceThisFrame = false;
    }

    private Texture? RenderMapControl(DrawingHandleWorld handle, Vector2i controlSize, string mapControlId) {
        var renderState = GetMapControlRenderState(mapControlId);
        // A second map control is drawn in map pixels
        MapScale = 1;
        _mapScaledTextures.Clear();

        _spriteContainer.Clear();
        _sortIndex = 0;
        ClearDrawnTargetOwners();

        CollectScreenObjects(SeeInvisible(GetMobSight(_currentEye, out _)), Vector2.Zero, mapControlId);
        var viewportSize = MoveMapControlSpritesToBounds() ?? controlSize;
        var sameSize = renderState.BaseRenderTarget?.Size == viewportSize;
        RefreshRenderTargets(handle, viewportSize, renderState.Planes, ref renderState.BaseRenderTarget);
        _spriteContainer.Sort();
        _perfSprites = _spriteContainer.Count;
        if (CanHoldMapControl(renderState, viewportSize, mapControlId, sameSize)) {
            MapControlFramesHeld++;
            return renderState.BaseRenderTarget?.Texture;
        }

        MapControlFramesRendered++;

        // Probe: keep-together members and where they sit from their group's main icon, before drawing empties the groups
        if (string.Equals(ProbeMapControlRequest, mapControlId, StringComparison.OrdinalIgnoreCase)) {
            ProbeMapGroups = new();
            foreach (var s in _spriteContainer) {
                if (s.KeepTogetherGroup == null)
                    continue;
                foreach (var m in s.KeepTogetherGroup) {
                    var rel = (m.Position - s.Position) * IconSize;
                    ProbeMapGroups.Add(s.MainIcon?.Appearance?.IconState + "\t" + m.MainIcon?.Appearance?.IconState + "\t" +
                                       rel.X.ToString("0.#", CultureInfo.InvariantCulture) + "\t" + rel.Y.ToString("0.#", CultureInfo.InvariantCulture));
                }
            }
        }

        var worldAABB = Box2.FromDimensions(Vector2.Zero, viewportSize / (float)IconSize);
        ClearPlanes(renderState.Planes);
        ProcessSprites(handle, viewportSize, worldAABB, renderState.Planes);
        DrawPlanes(handle, worldAABB, renderState.Planes, renderState.BaseRenderTarget, null, drawMouseMap: false);

        if (string.Equals(ProbeMapControlRequest, mapControlId, StringComparison.OrdinalIgnoreCase)) {
            var origin = _probeOrigin;
            _probeOrigin = Vector2.Zero;
            ProbeMapSnapshot = TakeProbeSnapshot();
            _probeOrigin = origin;
            ProbeMapViewportSize = viewportSize;
            ProbeMapControlRequest = null;
        }

        return renderState.BaseRenderTarget?.Texture;
    }

    private MapControlRenderState GetMapControlRenderState(string mapControlId) {
        if (_mapControlRenderStates.TryGetValue(mapControlId, out var state))
            return state;

        state = new();
        _mapControlRenderStates.Add(mapControlId, state);
        return state;
    }

    /// <summary>Moves the screen objects so their bounds, in whole tiles, start at 0,0. Returns the bounds' pixel size.</summary>
    private Vector2i? MoveMapControlSpritesToBounds() {
        Box2? contentBounds = null;

        foreach (RendererMetaData sprite in _spriteContainer) {
            if (sprite.IsPlaneMaster)
                continue;

            if (!TryGetMapControlSpriteBounds(sprite, out var spriteBounds))
                continue;

            contentBounds = contentBounds?.Union(spriteBounds) ?? spriteBounds;
        }

        if (contentBounds is not { } b)
            return null;

        // Bounds snap out to whole tiles; a tiny epsilon keeps float noise from adding a tile
        var left = MathF.Floor(b.Left + 0.001f);
        var bottom = MathF.Floor(b.Bottom + 0.001f);
        var right = MathF.Max(MathF.Ceiling(b.Right - 0.001f), left + 1);
        var top = MathF.Max(MathF.Ceiling(b.Top - 0.001f), bottom + 1);
        var offset = new Vector2(-left, -bottom);

        if (offset != Vector2.Zero) {
            foreach (RendererMetaData sprite in _spriteContainer) {
                if (!TryGetMapControlSpriteBounds(sprite, out _))
                    continue;

                sprite.Position += offset;
                sprite.SortPosition += offset;

                // A keep-together group moves with its main icon
                if (sprite.KeepTogetherGroup != null) {
                    foreach (var member in sprite.KeepTogetherGroup) {
                        member.Position += offset;
                        member.SortPosition += offset;
                    }
                }
            }
        }

        return new Vector2i((int)(right - left) * IconSize, (int)(top - bottom) * IconSize);
    }

    private bool TryGetMapControlSpriteBounds(RendererMetaData sprite, out Box2 bounds) {
        bounds = default;

        // Render target declarations and render relays are plumbing for the plane
        // system; using them for bounds makes one-tile map widgets look like the
        // whole default viewport.
        if (!string.IsNullOrEmpty(sprite.RenderTarget) || sprite.HasRenderSource)
            return false;

        var iconSize = sprite.MainIcon?.DMI?.IconSize;
        if (iconSize == null)
            return false;

        var size = iconSize.Value / (float)IconSize * new Vector2(sprite.RepeatX, sprite.RepeatY);
        bounds = Box2.FromDimensions(sprite.Position, size);
        return true;
    }

    //handles underlays, overlays, appearance flags, images. Adds them to the result list, so they can be sorted and drawn with DrawIcon()
    /// <param name="keepApartTarget">
    /// Where a KEEP_APART child should go. Inside a keep-together group <paramref name="result"/>
    /// is the group's own buffer, so a child that escapes the group cannot be added there - it
    /// has to reach the sprite list the group itself will be drawn into. Null outside a group,
    /// where <paramref name="result"/> is already that list.
    /// </param>
    /// <summary>
    /// An overlay with a render_target draws only into that target, never where it sits, so it must leave a
    /// keep-together group like a KEEP_APART one does. Drawn into the group, TGMC's hair mask (a white shape that
    /// only feeds an alpha mask filter) showed up as a white silhouette on everyone wearing a helmet.
    /// </summary>
    private static bool RendersElsewhere(DreamIcon icon) =>
        !string.IsNullOrEmpty(icon.Appearance?.RenderTarget);

    private void ProcessIconComponents(DreamIcon icon, Vector2 position, EntityUid uid, bool isScreen, ref int tieBreaker, List<RendererMetaData> result, sbyte seeVis, RendererMetaData? parentIcon = null, bool keepTogether = false, Vector3? turfCoords = null, ClientAppearanceSystem.Flick? flick = null, Vector2i boundOffset = default, Vector2? sortPosition = null, List<RendererMetaData>? keepApartTarget = null, bool isVisContent = false, int footprintRows = 1, bool groupRenderTarget = false, bool imagesOnly = false) {
        if (icon.Appearance is null) //in the event that appearance hasn't loaded yet
            return;
        // PERF-11: the game's own light objects, when this client draws the engine's light in their place
        if (_engineLightHiding && EngineLightHides(icon.Appearance))
            return;

        // Anything that leaves a keep-together group must land in the list the group is
        // drawn into, not in the group's buffer.
        var apartTarget = keepApartTarget ?? result;

        RendererMetaData current = RentRendererMetaData();
        current.SortIndex = _sortIndex++;
        current.Position = position + LookOffset(icon, boundOffset, parentIcon == null && !isScreen);

        // An override client image takes the place of the whole appearance: its overlays, underlays, colour,
        // alpha, transform, layer, plane and filters. The atom's pixel offset stays and the image's is added.
        // Before, only the icon was swapped: the colour of TGMC's order flash did not show.
        // A vis_contents item takes its client images too (TGMC's xeno seethrough: an override image of the item
        // that draws the mob's render target, at alpha 170, for the owner only: T53).
        List<NetEntity>? attachedClientImages = null;
        var overridden = false;
        var ownAppearance = icon.Appearance;
        if ((parentIcon == null || isVisContent) && _imagesSystem.TryGetClientImages(uid, turfCoords, out attachedClientImages)) {
            foreach (NetEntity ciNetEntity in attachedClientImages) {
                if (!_spriteQuery.TryGetComponent(_entityManager.GetEntity(ciNetEntity), out var imageSprite))
                    continue;
                if (imageSprite.Icon.Appearance is not { Override: true } imageAppearance)
                    continue;
                icon = imageSprite.Icon;
                overridden = true;
                current.Position += imageAppearance.GetTotalPixelOffset(_interfaceManager.MapFormat) / (float)IconSize;
            }
        }

        result.EnsureCapacity(result.Count + icon.Underlays.Count + icon.Overlays.Count + 1);
        SetLookValues(current, icon, parentIcon, position, sortPosition, boundOffset, footprintRows, uid, isScreen,
            keepTogether, isVisContent, overridden, ownAppearance, tieBreaker);
        current.Flick = flick;
        if (_spriteRecording)
            _recordedSprites.Add((current, parentIcon, icon, uid, position, footprintRows, keepTogether, isVisContent, overridden));

        // An atom over the client's see_invisible: BYOND draws its client images only (TG-29: tg's camera eye marker)
        if (imagesOnly && !overridden) {
            ProcessClientImages(attachedClientImages, current, uid, isScreen, ref tieBreaker, result, seeVis);
            return;
        }

        var inGroup = keepTogether;

        // BYOND 516: an override client image in the atom's vis_contents that draws the atom's own "*" render target
        // (TGMC seethrough) ends KEEP_TOGETHER: the target holds the icon only, overlays and vis_contents are drawn
        // on the map (T81, scenes/seethrough tgmc.dme)
        if ((current.AppearanceFlags & AppearanceFlags.KeepTogether) != 0) {
            if (current.RenderTarget is { Length: > 0 } ownTarget && ownTarget[0] == '*' && SelfTargetImageInVis(icon, ownTarget))
                current.AppearanceFlags &= ~AppearanceFlags.KeepTogether;
            else
                keepTogether = true;
        }

        // If the render-target starts with *, we don't render it to the base render target.
        // If it doesn't we create a placeholder RenderMetaData to position it correctly.
        // Ignore plane masters here, they're handled in DrawPlanes()
        if (!string.IsNullOrEmpty(current.RenderTarget) && current.RenderTarget[0] != '*' && !current.IsPlaneMaster) {
            RendererMetaData renderTargetPlaceholder = RentRendererMetaData();
            renderTargetPlaceholder.SortIndex = _sortIndex++;

            //transform, color, alpha, filters - they should all already have been applied, so we leave them null in the placeholder
            renderTargetPlaceholder.MainIcon = current.MainIcon;
            renderTargetPlaceholder.AppearanceLayer = current.AppearanceLayer;
            renderTargetPlaceholder.Position = current.Position;
            renderTargetPlaceholder.Uid = current.Uid;
            renderTargetPlaceholder.NetId = current.NetId;
            renderTargetPlaceholder.ClickUid = uid;
            renderTargetPlaceholder.IsScreen = current.IsScreen;
            renderTargetPlaceholder.TieBreaker = current.TieBreaker;
            // An under/overlay of a KEEP_TOGETHER atom is drawn there as if it had no parent: FLOAT_PLANE is plane 0, not
            // the parent's plane (scenes/rtshadow, BYOND). On the parent's plane TGMC's light shadows (black triangles
            // that only feed the light's mask filter) painted black over the lighting plane.
            renderTargetPlaceholder.Plane = groupRenderTarget
                ? (icon.Appearance.Plane < -10000 ? icon.Appearance.Plane + 32767 : icon.Appearance.Plane)
                : current.Plane;
            renderTargetPlaceholder.Layer = current.Layer;
            renderTargetPlaceholder.SortPosition = current.SortPosition;
            renderTargetPlaceholder.FootprintRows = current.FootprintRows;
            renderTargetPlaceholder.SortPixelY = current.SortPixelY;
            renderTargetPlaceholder.MapFormat = current.MapFormat;
            renderTargetPlaceholder.RenderSource = current.RenderTarget;
            // The target holds the atom with its filters: not again (T78: TGMC xenos' outlines were doubled)
            renderTargetPlaceholder.NoFilters = true;
            renderTargetPlaceholder.MouseOpacity = current.MouseOpacity;
            renderTargetPlaceholder.AppearanceFlags = current.AppearanceFlags;
            ShareDrawnTarget(current, renderTargetPlaceholder);
            result.Add(renderTargetPlaceholder);
        }

        // An overlay on another plane leaves the group, but an overlay of an overlay doesn't (BYOND, scenes/emisturn)
        var planeLeaves = !inGroup || (current.AppearanceFlags & AppearanceFlags.KeepTogether) != 0;

        //underlays - colour, alpha, and transform are inherited, but filters aren't
        //underlays are sorted in reverse order to overlays
        var underlayOrder = FloatLayerOrder(icon.Underlays, reverse: true);
        var underlayCount = underlayOrder?.Count ?? icon.Underlays.Count;
        for (var n = 0; n < underlayCount; n++) {
            var underlay = underlayOrder != null ? underlayOrder[n] : icon.Underlays.ElementAtOrDefault(underlayCount - 1 - n);
            if (underlay?.Appearance == null)
                continue;

            tieBreaker++;

            // KEEP_APART flag or on a different plane than the parent atom (implicitly treated as KEEP_APART).
            // Float planes resolve relative to the parent, so an overlay on FLOAT_PLANE
            // (the default - nearly every overlay) belongs to the parent's plane.
            var underlayPlane = underlay.Appearance.Plane < -10000
                ? current.Plane + (underlay.Appearance.Plane + 32767)
                : underlay.Appearance.Plane;
            var keepApart = (planeLeaves && underlayPlane != current.Plane) ||
                            (underlay.Appearance.AppearanceFlags & AppearanceFlags.KeepApart) != 0 ||
                            RendersElsewhere(underlay);

            if (!keepTogether || keepApart) { //KEEP_TOGETHER wasn't set on our parent, or KEEP_APART
                ProcessIconComponents(underlay, current.Position, uid, isScreen, ref tieBreaker, apartTarget, seeVis, current, groupRenderTarget: keepTogether && RendersElsewhere(underlay));
            } else {
                current.KeepTogetherGroup ??= RendererMetaData.RentGroup();
                ProcessIconComponents(underlay, current.Position, uid, isScreen, ref tieBreaker, current.KeepTogetherGroup, seeVis, current, keepTogether, keepApartTarget: apartTarget);
            }
        }

        FloatLayerOrderDone(underlayOrder);
        ProcessVisContents(icon, current, isScreen, ref tieBreaker, result, apartTarget, seeVis, keepTogether, true);

        tieBreaker++;
        current.TieBreaker = tieBreaker;

        //overlays - colour, alpha, and transform are inherited, but filters aren't
        var overlayOrder = FloatLayerOrder(icon.Overlays, reverse: false);
        var overlayCount = overlayOrder?.Count ?? icon.Overlays.Count;
        for (var n = 0; n < overlayCount; n++) {
            var overlay = overlayOrder != null ? overlayOrder[n] : icon.Overlays.ElementAtOrDefault(n);
            if (overlay?.Appearance == null)
                continue;

            tieBreaker++;

            // See the underlay loop: float planes resolve to the parent's plane.
            var overlayPlane = overlay.Appearance.Plane < -10000
                ? current.Plane + (overlay.Appearance.Plane + 32767)
                : overlay.Appearance.Plane;
            var keepApart = (planeLeaves && overlayPlane != current.Plane) ||
                            (overlay.Appearance.AppearanceFlags & AppearanceFlags.KeepApart) != 0 ||
                            RendersElsewhere(overlay);

            if (!keepTogether || keepApart) { //KEEP_TOGETHER wasn't set on our parent, or KEEP_APART
                ProcessIconComponents(overlay, current.Position, uid, isScreen, ref tieBreaker, apartTarget, seeVis, current, groupRenderTarget: keepTogether && RendersElsewhere(overlay));
            } else {
                current.KeepTogetherGroup ??= RendererMetaData.RentGroup();
                ProcessIconComponents(overlay, current.Position, uid, isScreen, ref tieBreaker, current.KeepTogetherGroup, seeVis, current, keepTogether, keepApartTarget: apartTarget);
            }
        }

        FloatLayerOrderDone(overlayOrder);
        //client images act as either an overlay or replace the main icon
        //notably they cannot be applied to overlays, so don't check for them if this is an under/overlay
        //note also that we use turfCoords and not current.Position because we want world-coordinates, not screen coordinates. This is only used for turfs.
        ProcessClientImages(attachedClientImages, current, uid, isScreen, ref tieBreaker, result, seeVis);

        ProcessVisContents(icon, current, isScreen, ref tieBreaker, result, apartTarget, seeVis, keepTogether, false);

        //maptext is basically just an image of rendered text added as an overlay
        if(icon.Appearance.Maptext != null){ //if has maptext
            RendererMetaData maptext = RentRendererMetaData();
            maptext.MainIcon = icon;
            maptext.SortIndex = _sortIndex++;
            maptext.AppearanceLayer = current.AppearanceLayer;
            maptext.Position = current.Position;
            maptext.Uid = current.Uid;
            maptext.NetId = current.NetId;
            maptext.ClickUid = uid;
            maptext.IsScreen = current.IsScreen;
            tieBreaker++;
            maptext.TieBreaker = tieBreaker;
            maptext.Plane = current.Plane;
            maptext.Layer = current.Layer;
            maptext.SortPosition = current.SortPosition;
            maptext.FootprintRows = current.FootprintRows;
            maptext.SortPixelY = current.SortPixelY;
            maptext.MapFormat = current.MapFormat;
            maptext.RenderSource = null;
            maptext.RenderTarget = null;
            maptext.MouseOpacity = current.MouseOpacity;
            maptext.TransformToApply = current.TransformToApply;
            maptext.ColorToApply = current.ColorToApply;
            maptext.ColorMatrixToApply = current.ColorMatrixToApply;
            maptext.AlphaToApply = current.AlphaToApply;
            maptext.BlendMode = current.BlendMode;

            maptext.AppearanceFlags = current.AppearanceFlags;
            maptext.AppearanceFlags &= ~AppearanceFlags.PlaneMaster; //doesn't make sense for maptext

            maptext.Maptext = icon.Appearance.Maptext;
            maptext.MaptextSize = icon.Appearance.MaptextSize;
            maptext.Position += icon.Appearance.MaptextOffset/(float)IconSize;
            result.Add(maptext);
        }

        // The particles of an entity: on its own top-level icon, or on it as a vis_contents item (TGMC puts particle
        // holders in the vis_contents of what they belong to). Not again on its overlays, which share the uid.
        if((parentIcon is null || isVisContent) && _particlesManager.TryGetParticleSystem(uid, out var particlesSystem)){
            current.Particles = particlesSystem;
        }

        //flatten KeepTogetherGroup. Done here so we get implicit recursive iteration down the tree.
        if (current.KeepTogetherGroup?.Count > 0) {
            var nested = false;
            foreach (var ktItem in current.KeepTogetherGroup)
                nested |= ktItem.KeepTogetherGroup != null;

            // Flat already (most groups): the list stays as it is
            if (nested) {
                var flatKeepTogetherGroup = RendererMetaData.RentGroup();
                foreach (RendererMetaData ktItem in current.KeepTogetherGroup) {
                    if (ktItem.KeepTogetherGroup != null) {
                        flatKeepTogetherGroup.AddRange(ktItem.KeepTogetherGroup);
                        RendererMetaData.ReturnGroup(ktItem.KeepTogetherGroup);
                    }

                    flatKeepTogetherGroup.Add(ktItem);
                    ktItem.KeepTogetherGroup = null;
                }

                RendererMetaData.ReturnGroup(current.KeepTogetherGroup);
                current.KeepTogetherGroup = flatKeepTogetherGroup;
            }

            // SplitNestedGroups() moves its members out of the outer group's list later
            if (inGroup && (current.AppearanceFlags & AppearanceFlags.KeepTogether) != 0) {
                current.IsNestedGroup = true;
                foreach (var member in current.KeepTogetherGroup) {
                    if (member.NestedIn == 0)
                        member.NestedIn = current.TieBreaker;
                }
            }
        }

        result.Add(current);
    }

    /// <summary>The place of an icon's sprite: its pixel offset from the given place (PERF-16: also for kept sprites)</summary>
    private Vector2 LookOffset(DreamIcon icon, Vector2i boundOffset, bool root) {
        Vector2i iconSize = icon.DMI?.IconSize ?? new Vector2i(IconSize, IconSize);
        Vector2i pixelOffset = AppearancePositioning.GetPixelOffset(icon.Appearance!, _interfaceManager.MapFormat,
            iconSize, boundOffset, root);
        return pixelOffset / (float)IconSize;
    }

    /// <summary>
    /// The sprite's values from its icon's look now and its parent sprite: sort place, ids, colour, alpha, transform,
    /// plane, layer, blend. ProcessIconComponents uses it, and the sprite cache (PERF-16) for kept sprites whose
    /// looks animate.
    /// </summary>
    private void SetLookValues(RendererMetaData current, DreamIcon icon, RendererMetaData? parentIcon, Vector2 position,
        Vector2? sortPosition, Vector2i boundOffset, int footprintRows, EntityUid uid, bool isScreen, bool keepTogether,
        bool isVisContent, bool overridden, ImmutableAppearance ownAppearance, int tieBreaker) {
        current.IsBackgroundLayer = false;
        current.MainIcon = icon;
        current.AppearanceLayer = icon.Appearance!.Layer;
        current.MapFormat = _interfaceManager.MapFormat;
        current.SortPosition = parentIcon?.SortPosition ?? sortPosition ?? position;
        // A big movable in a turf's vis_contents keeps its own rows (TGMC tram seen through open space)
        current.FootprintRows = Math.Max(parentIcon?.FootprintRows ?? 1, footprintRows);

        current.SortPixelY = parentIcon?.SortPixelY ?? 0;
        if (parentIcon == null && !isScreen && _interfaceManager.MapFormat != MapFormat.TopDown) {
            current.SortPosition += boundOffset / (float)IconSize;
            if (uid.IsValid())
                current.SortPixelY = ownAppearance.PixelOffset.Y / (float)IconSize;
        }

        // Children sort with their root atom, vis_contents too. The order their entities were made in does not matter.
        current.Uid = parentIcon?.Uid ?? uid;
        current.NetId = parentIcon?.NetId ?? (uid.IsValid() ? _entityManager.GetNetEntity(uid).Id : _turfSortId);
        current.ClickUid = uid;
        current.IsScreen = isScreen;
        current.TieBreaker = tieBreaker;
        current.RenderSource = icon.Appearance.RenderSource;
        current.RenderTarget = icon.Appearance.RenderTarget;
        current.AppearanceFlags = icon.Appearance.AppearanceFlags;
        // blend_mode can hold any byte, as in BYOND; one with no meaning draws as the default
        current.BlendMode = icon.Appearance.BlendMode <= BlendMode.InsertOverlay ? icon.Appearance.BlendMode : BlendMode.Default;

        // Transform is [a, d, b, e, c, f]. The draw space is y-up, the same as BYOND.
        Matrix3x2 iconAppearanceTransformMatrix = new Matrix3x2(
            icon.Appearance.Transform[0], icon.Appearance.Transform[1],
            icon.Appearance.Transform[2], icon.Appearance.Transform[3],
            icon.Appearance.Transform[4], icon.Appearance.Transform[5]
        );
        current.ShortTurnEnd = icon.ShortTurnEnd;

        if (parentIcon != null) {
            current.ClickUid = parentIcon.ClickUid;
            current.MouseOpacity = parentIcon.MouseOpacity;
            // The group's color and alpha are applied to its texture. Overlays of overlays still inherit from their
            // parent. Children drawn to a "*" render target don't, what displays the target does (tg's eyelids).
            var groupPart = (keepTogether || current.RenderTarget is { Length: > 0 } target && target[0] == '*') &&
                            (parentIcon.AppearanceFlags & AppearanceFlags.KeepTogether) != 0;
            if ((icon.Appearance.AppearanceFlags & AppearanceFlags.ResetColor) != 0 || groupPart) { //RESET_COLOR
                current.ColorToApply = icon.Appearance.Color;
                current.ColorMatrixToApply = icon.Appearance.ColorMatrix;
            } else {
                current.ColorToApply = parentIcon.ColorToApply * icon.Appearance.Color;
                ColorMatrix.Multiply(in parentIcon.ColorMatrixToApply, in icon.Appearance.ColorMatrix, out current.ColorMatrixToApply);
            }

            if ((icon.Appearance.AppearanceFlags & AppearanceFlags.ResetAlpha) != 0 || groupPart) //RESET_ALPHA
                current.AlphaToApply = icon.Appearance.Alpha / 255.0f;
            else
                current.AlphaToApply = parentIcon.AlphaToApply * (icon.Appearance.Alpha / 255.0f);

            if ((icon.Appearance.AppearanceFlags & AppearanceFlags.ResetTransform) != 0 || groupPart) //RESET_TRANSFORM
                current.TransformToApply = iconAppearanceTransformMatrix;
            else
                current.TransformToApply = iconAppearanceTransformMatrix * parentIcon.TransformToApply;
            if (current.ShortTurnEnd < parentIcon.ShortTurnEnd)
                current.ShortTurnEnd = parentIcon.ShortTurnEnd;

            // PLANE_MASTER works only on an object in client.screen. Goonstation copies a plane master's flags to the
            // vis_contents item that shows its image (ambient light). BYOND draws that item as a normal icon on the
            // plane, but at the corner of the view as a plane master (scenes/goonlight).
            if (isVisContent && (current.AppearanceFlags & AppearanceFlags.PlaneMaster) != 0) {
                current.AppearanceFlags &= ~AppearanceFlags.PlaneMaster;
                if (isScreen)
                    current.Position = _screenOrigin;
            }

            var visFlags = isVisContent ? icon.Appearance.VisFlags : VisFlags.None;
            // An override image keeps its own plane: TGMC puts the seethrough image on a mouse-transparent plane
            // (scenes/seethrough -D HIDE_PLANE, BYOND: hidden with plane -2)
            if (overridden)
                visFlags &= ~VisFlags.InheritPlane;
            // A vis_contents object takes its own clicks unless VIS_INHERIT_ID (TGMC radial slices)
            if (isVisContent && uid.IsValid() && (visFlags & VisFlags.InheritId) == 0) {
                current.ClickUid = uid;
                current.MouseOpacity = icon.Appearance.MouseOpacity;
            }

            if ((visFlags & VisFlags.InheritPlane) != 0)
                current.Plane = parentIcon.Plane;
            else if ((icon.Appearance.Plane < -10000)) //FLOAT_PLANE - Note: yes, this really is how it works. Yes it's dumb as shit.
                current.Plane = parentIcon.Plane + (icon.Appearance.Plane + 32767);
            else
                current.Plane = icon.Appearance.Plane;

            //FLOAT_LAYER - if this icon's layer is negative, it's a float layer so set it's layer equal to the parent object and sort through the float_layer shit later
            current.Layer = (icon.Appearance.Layer < 0 || (visFlags & VisFlags.InheritLayer) != 0) ? parentIcon.Layer : icon.Appearance.Layer;

            // In a KEEP_TOGETHER group the parent's blend mode applies to the whole group, not to each part
            if (current.BlendMode == BlendMode.Default && !groupPart)
                current.BlendMode = parentIcon.BlendMode;
        } else {
            current.ColorToApply = icon.Appearance.Color;
            // client.color applies after the icon's own color. A plane master draws icons that have it already.
            var clientColor = _interfaceManager.ClientColor;
            if ((icon.Appearance.AppearanceFlags & (AppearanceFlags.NoClientColor | AppearanceFlags.PlaneMaster)) == 0 && !clientColor.Equals(ColorMatrix.Identity))
                ColorMatrix.Multiply(in icon.Appearance.ColorMatrix, in clientColor, out current.ColorMatrixToApply);
            else
                current.ColorMatrixToApply = icon.Appearance.ColorMatrix;
            current.AlphaToApply = icon.Appearance.Alpha / 255.0f;
            current.TransformToApply = iconAppearanceTransformMatrix;
            // FLOAT_PLANE with no parent floats on plane 0
            current.Plane = icon.Appearance.Plane < -10000 ? icon.Appearance.Plane + 32767 : icon.Appearance.Plane;
            current.Layer = Math.Max(0, icon.Appearance.Layer); //float layers are invalid for icons with no parent
            // An override image floats on the atom's plane and layer (TG-8: tg's "static" humans went to plane 0)
            if (overridden) {
                var ownPlane = ownAppearance.Plane < -10000 ? ownAppearance.Plane + 32767 : ownAppearance.Plane;
                if (icon.Appearance.Plane < -10000)
                    current.Plane = ownPlane + (icon.Appearance.Plane + 32767);
                if (icon.Appearance.Layer < 0)
                    current.Layer = Math.Max(0, ownAppearance.Layer);
            }
            current.MouseOpacity = icon.Appearance.MouseOpacity;
        }

        //special handling for EFFECTS_LAYER and BACKGROUND_LAYER
        //SO IT TURNS OUT EFFECTS_LAYER IS JUST A LIE *scream
        //and BACKGROUND_LAYER is basically the same behaviour as FLOAT_PLANE
        if (current.Layer >= 20000) {
            current.Layer -= 40000;
            current.IsScreen = false; //BACKGROUND_LAYER renders behind everything on that plane
            current.IsBackgroundLayer = true;
        }
    }

    private void ProcessClientImages(List<NetEntity>? images, RendererMetaData parent, EntityUid uid, bool isScreen, ref int tieBreaker, List<RendererMetaData> result, sbyte seeVis) {
        if (images == null)
            return;

        foreach (NetEntity ciNetEntity in images) {
            if (!_spriteQuery.TryGetComponent(_entityManager.GetEntity(ciNetEntity), out var sprite))
                continue;
            if (sprite.Icon.Appearance == null || sprite.Icon.Appearance.Override)
                continue;
            ProcessIconComponents(sprite.Icon, parent.Position, uid, isScreen, ref tieBreaker, result, seeVis, parent);
        }
    }

    /// <summary>Adds the vis_contents of <paramref name="icon"/>: the VIS_UNDERLAY ones, or all the others</summary>
    /// <summary>
    /// The overlays (or underlays, reversed) in draw order. Those on a float layer (below 0) are in layer order among
    /// the places they hold, -28 before -21 before -1, as BYOND; the others keep their places. Their tie-breakers come
    /// in this order. TGMC dresses a mob before it adds the body at -28: in list order the body hid gloves and boots.
    /// </summary>
    private static List<DreamIcon>? FloatLayerOrder(List<DreamIcon> icons, bool reverse) {
        // Null: list order (reversed). Most icons have no two float layers: no list is made for them.
        var floats = 0;
        foreach (var icon in icons) {
            if (icon.Appearance is { Layer: < 0 } && ++floats == 2)
                return InFloatLayerOrder(icons, reverse);
        }

        return null;
    }

    // Order lists are lent for one overlay loop (FloatLayerOrderDone gives them back): a /tg/ human made 4 lists a
    // frame, and their garbage took the GC to about half of the main thread (TG-17)
    private static readonly Stack<List<DreamIcon>> FloatOrderPool = new();
    private static readonly List<int> FloatSlots = new();
    private static readonly List<DreamIcon> FloatSorted = new();
    private static readonly List<float> FloatLayers = new();

    private static void FloatLayerOrderDone(List<DreamIcon>? ordered) {
        if (ordered == null)
            return;

        ordered.Clear();
        FloatOrderPool.Push(ordered);
    }

    private static List<DreamIcon> InFloatLayerOrder(List<DreamIcon> icons, bool reverse) {
        List<DreamIcon> ordered;
        if (FloatOrderPool.Count > 0) {
            ordered = FloatOrderPool.Pop();
        } else {
            FloatOrderLists++;
            ordered = new List<DreamIcon>(icons.Count);
        }

        for (var i = 0; i < icons.Count; i++)
            ordered.Add(icons[reverse ? icons.Count - 1 - i : i]);

        FloatSlots.Clear();
        FloatSorted.Clear();
        FloatLayers.Clear();
        for (var i = 0; i < ordered.Count; i++) {
            if (ordered[i].Appearance is { Layer: < 0 } look) {
                FloatSlots.Add(i);
                FloatSorted.Add(ordered[i]);
                FloatLayers.Add(look.Layer);
            }
        }

        if (FloatSlots.Count < 2)
            return ordered;

        // Insertion sort by layer: stable, equal layers keep list order. Each layer is read once: a look read works
        // out the animated look (PERF-16: the sort read it about 300 times for a 25 overlay human)
        for (var i = 1; i < FloatSorted.Count; i++) {
            var icon = FloatSorted[i];
            var layer = FloatLayers[i];
            var j = i - 1;
            while (j >= 0 && FloatLayers[j] > layer) {
                FloatSorted[j + 1] = FloatSorted[j];
                FloatLayers[j + 1] = FloatLayers[j];
                j--;
            }

            FloatSorted[j + 1] = icon;
            FloatLayers[j + 1] = layer;
        }

        for (var i = 0; i < FloatSlots.Count; i++)
            ordered[FloatSlots[i]] = FloatSorted[i];
        return ordered;
    }

    /// <summary>True when an item in the icon's vis_contents has an override client image that draws the target</summary>
    private bool SelfTargetImageInVis(DreamIcon icon, string target) {
        foreach (var visContent in icon.Appearance!.VisContents) {
            if (VisTurfRef.TryDecode(visContent, out _, out _, out _))
                continue;
            if (!_imagesSystem.TryGetClientImages(_entityManager.GetEntity(visContent), null, out var images))
                continue;
            foreach (var image in images) {
                if (_spriteQuery.TryGetComponent(_entityManager.GetEntity(image), out var imageSprite) &&
                    imageSprite.Icon.Appearance is { Override: true } imageAppearance &&
                    imageAppearance.RenderSource == target)
                    return true;
            }
        }

        return false;
    }

    private void ProcessVisContents(DreamIcon icon, RendererMetaData current, bool isScreen, ref int tieBreaker, List<RendererMetaData> result, List<RendererMetaData> apartTarget, sbyte seeVis, bool keepTogether, bool underlays) {
        // Turfs keep their places relative to each other, from the south-west corner of all of them (TGMC's camera
        // console and tablet put the turfs the camera sees in one screen object's vis_contents)
        var turfOrigin = new Vector2i(int.MaxValue, int.MaxValue);
        foreach (var visContent in icon.Appearance!.VisContents) {
            if (VisTurfRef.TryDecode(visContent, out var x, out var y, out _))
                turfOrigin = new Vector2i(Math.Min(turfOrigin.X, x), Math.Min(turfOrigin.Y, y));
        }

        foreach (var visContent in icon.Appearance!.VisContents) {
            if (VisTurfRef.TryDecode(visContent, out var turfX, out var turfY, out var turfZ)) {
                ProcessVisTurf(new Vector2i(turfX, turfY), turfZ, new Vector2i(turfX, turfY) - turfOrigin, icon,current, isScreen, ref tieBreaker, result, seeVis, keepTogether, underlays);
                continue;
            }

            if (HidesContents)
                continue;
            EntityUid visContentEntity = _entityManager.GetEntity(visContent);
            if (!_spriteQuery.TryGetComponent(visContentEntity, out var sprite))
                continue;

            var visFlags = sprite.Icon.Appearance?.VisFlags ?? VisFlags.None;
            if ((visFlags & VisFlags.Hide) != 0 || ((visFlags & VisFlags.Underlay) != 0) != underlays)
                continue;
            if (!ShowsInVis(visContentEntity, sprite, seeVis, out var imagesOnly))
                continue;

            tieBreaker++;
            var visIcon = GetVisIcon(sprite.Icon, icon, visFlags);
            if (!keepTogether) {
                ProcessIconComponents(visIcon, current.Position, visContentEntity, isScreen, ref tieBreaker, result, seeVis, current, isVisContent: true, imagesOnly: imagesOnly);
                continue;
            }

            // In a KEEP_TOGETHER group as overlays are, unless KEEP_APART or on another plane (scenes/ktvis: BYOND
            // gives the item the holder's colour, alpha and blend even with RESET_COLOR and RESET_ALPHA)
            var visPlane = (visFlags & VisFlags.InheritPlane) != 0 ? current.Plane
                : sprite.Icon.Appearance!.Plane < -10000 ? current.Plane + (sprite.Icon.Appearance.Plane + 32767)
                : sprite.Icon.Appearance.Plane;
            var keepApart = visPlane != current.Plane ||
                            (sprite.Icon.Appearance!.AppearanceFlags & AppearanceFlags.KeepApart) != 0 ||
                            RendersElsewhere(sprite.Icon);
            if (keepApart) {
                ProcessIconComponents(visIcon, current.Position, visContentEntity, isScreen, ref tieBreaker, apartTarget, seeVis, current, isVisContent: true, imagesOnly: imagesOnly);
            } else {
                current.KeepTogetherGroup ??= RendererMetaData.RentGroup();
                ProcessIconComponents(visIcon, current.Position, visContentEntity, isScreen, ref tieBreaker, current.KeepTogetherGroup, seeVis, current, keepTogether, keepApartTarget: apartTarget, isVisContent: true, imagesOnly: imagesOnly);
            }
        }
    }

    /// <summary>Whether to draw an atom in vis_contents. If see_invisible is too low, only its client images are drawn.</summary>
    private bool ShowsInVis(EntityUid uid, DMISpriteComponent sprite, sbyte seeVis, out bool imagesOnly) {
        imagesOnly = !_spriteSystem.IsVisible(sprite, null, seeVis, null);
        return !imagesOnly || _imagesSystem.TryGetClientImages(uid, null, out _);
    }

    /// <summary>
    /// A turf in vis_contents, as BYOND: the turf and what is on it, at the holder's place plus its place among
    /// the holder's turfs. Each keeps its own plane
    /// (TGMC's open space shows the level below on that level's planes). The client has the turf's level from the
    /// server's extra view point there (VisTurfViewSystem).
    /// </summary>
    private void ProcessVisTurf(Vector2i tile, int z, Vector2i place, DreamIcon icon, RendererMetaData current, bool isScreen, ref int tieBreaker, List<RendererMetaData> result, sbyte seeVis, bool keepTogether, bool underlays) {
        // opendream.multiz_ring off: a turf shown by a movable (tg's z_holder under the solid neighbours of a hole) is
        // not drawn; a turf shown by a turf (the open turf over it) is
        if (!_multizRing && current.Uid.IsValid())
            return;
        if (!_levelSystem.TryGetTurfGrid(tile.X, tile.Y, z, out var gridUid, out var grid))
            return;

        // A shuttle's hull over that place: its turf and what is on it, as on the level itself
        if (ShipTileAt(gridUid, tile, out var shipUid, out var shipGrid, out var shipTile)) {
            gridUid = shipUid;
            grid = shipGrid;
            tile = shipTile;
            z = _levelSystem.GetZ(shipUid);
        }

        var tileRef = _mapSystem.GetTileRef(gridUid, grid, tile);
        if (tileRef.Tile.IsEmpty)
            return;

        var turfIcon = TurfIconToDraw(tile, z, (uint)tileRef.Tile.TypeId);
        var visFlags = turfIcon.Appearance?.VisFlags ?? VisFlags.None;
        if ((visFlags & VisFlags.Hide) != 0 || ((visFlags & VisFlags.Underlay) != 0) != underlays)
            return;

        VisTurfsDrawn++;
        NoteLightVisLevel(z);
        tieBreaker++;
        ProcessIconComponents(GetVisIcon(turfIcon, icon, visFlags), current.Position + place, EntityUid.Invalid, isScreen, ref tieBreaker, result, seeVis, current, keepTogether, isVisContent: true);

        // What is on the turf, at the same place relative to it
        if (HidesContents)
            return;
        foreach (var entity in VisTurfContents(gridUid, tile)) {
            if (!_spriteQuery.TryGetComponent(entity, out var sprite) || !ShowsInVis(entity, sprite, seeVis, out var imagesOnly))
                continue;

            var offset = _xformQuery.GetComponent(entity).LocalPosition - (Vector2)tile; // In the grid's tiles (a ship may be turned)
            tieBreaker++;
            ProcessIconComponents(sprite.Icon, current.Position + place + offset, entity, isScreen, ref tieBreaker, result, seeVis, current, keepTogether, isVisContent: true, footprintRows: BoundRows(sprite.BoundSize), imagesOnly: imagesOnly);
        }
    }

    /// <summary>The tile of a shuttle on a host level's map over the host's tile, if a hull tile is there</summary>
    private bool ShipTileAt(EntityUid hostGrid, Vector2i tile, out EntityUid shipUid, [NotNullWhen(true)] out MapGridComponent? shipGrid, out Vector2i shipTile) {
        shipUid = EntityUid.Invalid;
        shipGrid = null;
        shipTile = default;
        var hostXform = _xformQuery.GetComponent(hostGrid);
        var world = Vector2.Transform(new Vector2(tile.X, tile.Y), _transformSystem.GetWorldMatrix(hostXform));
        _visShipGrids.Clear();
        _mapSystem.FindGridsIntersecting(hostXform.MapID, Box2.CenteredAround(world, new Vector2(0.25f)), ref _visShipGrids, approx: true, includeMap: false);
        foreach (var (uid, comp) in _visShipGrids) {
            // The engine's lookup still has a ship on the level it flew off from
            if (uid == hostGrid || !_levelSystem.IsHosted(uid) || _xformQuery.GetComponent(uid).MapID != hostXform.MapID)
                continue;

            var local = Vector2.Transform(world, _transformSystem.GetInvWorldMatrix(uid));
            var at = new Vector2i((int)MathF.Round(local.X), (int)MathF.Round(local.Y));
            if (_mapSystem.GetTileRef(uid, comp, at).Tile.IsEmpty)
                continue;

            shipUid = uid;
            shipGrid = comp;
            shipTile = at;
            return true;
        }

        return false;
    }

    private List<Entity<MapGridComponent>> _visShipGrids = new();

    /// <summary>The movables on a tile of another level (on the level's grid itself, not screen objects); one lookup per level and frame</summary>
    private List<EntityUid> VisTurfContents(EntityUid gridUid, Vector2i tile) {
        var map = _xformQuery.GetComponent(gridUid).MapID;
        if (!_levelSystem.IsHosted(gridUid) && TryIndexedContents(gridUid, map, tile, out var indexed))
            return indexed;
        if (!_visTurfContents.TryGetValue(gridUid, out var byTile) || !_visTurfGridsLooked.Contains(gridUid)) {
            if (byTile == null) {
                byTile = new();
                _visTurfContents[gridUid] = byTile;
            }

            _visTurfGridsLooked.Add(gridUid);
            // A shuttle's: all its children by their places (the map's lookup misses them, see AddGridChildren)
            if (_levelSystem.IsHosted(gridUid))
                AddGridChildrenByTile(gridUid, byTile);
            else
                AddVisTurfContents(map, gridUid, _visTurfArea, byTile);
        }

        if (_levelSystem.IsHosted(gridUid))
            return byTile.TryGetValue(tile, out var onShip) ? onShip : NoEntities;

        // A turf far from the eye (/tg/'s camera console, TG-5): look in its chunk too, once a frame.
        // The chunk is in the grid's tiles; a ship's grid may be moved or turned on its map.
        var gridToWorld = _transformSystem.GetWorldMatrix(gridUid);
        if (!_visTurfArea.Contains(Vector2.Transform(new Vector2(tile.X, tile.Y), gridToWorld))) {
            var chunk = new Vector2i((int)MathF.Floor(tile.X / (float)VisTurfChunk), (int)MathF.Floor(tile.Y / (float)VisTurfChunk));
            if (_visTurfChunks.Add((gridUid, chunk))) {
                var corner = chunk * VisTurfChunk;
                var box = new Box2(corner.X - 1, corner.Y - 1, corner.X + VisTurfChunk + 1, corner.Y + VisTurfChunk + 1);
                AddVisTurfContents(map, gridUid, gridToWorld.TransformBox(box), byTile);
            }
        }

        return byTile.TryGetValue(tile, out var found) ? found : NoEntities;
    }

    private void AddGridChildrenByTile(EntityUid gridUid, Dictionary<Vector2i, List<EntityUid>> byTile) {
        using var children = _xformQuery.GetComponent(gridUid).ChildEnumerator;
        while (children.MoveNext(out var entity)) {
            if (!_spriteQuery.TryGetComponent(entity, out var sprite) || sprite.ScreenLocation != null)
                continue;
            if (!_visTurfAdded.Add(entity))
                continue;

            var pos = _xformQuery.GetComponent(entity).LocalPosition;
            var on = new Vector2i((int)MathF.Floor(pos.X + 0.5f), (int)MathF.Floor(pos.Y + 0.5f));
            if (!byTile.TryGetValue(on, out var list)) {
                if (!_visTurfListPool.TryPop(out list)) {
                    list = new();
                    VisTurfListsMade++;
                }

                byTile[on] = list;
            }

            AddInOrder(list, entity);
        }
    }

    // The lookups give them in any order, but the same atoms should always make the same sprites
    private static void AddInOrder(List<EntityUid> list, EntityUid entity) {
        var at = list.Count;
        while (at > 0 && list[at - 1].Id > entity.Id)
            at--;
        list.Insert(at, entity);
    }

    private void AddVisTurfContents(MapId map, EntityUid gridUid, Box2 area, Dictionary<Vector2i, List<EntityUid>> byTile) {
        _visTurfLookup.Clear();
        _lookupSystem.GetEntitiesIntersecting(map, area, _visTurfLookup, MapLookupFlags);
        foreach (var entity in _visTurfLookup) {
            if (!_spriteQuery.TryGetComponent(entity, out var sprite) || sprite.ScreenLocation != null)
                continue;
            if (!_xformQuery.TryGetComponent(entity, out var xform) || xform.ParentUid != gridUid)
                continue;
            if (!_visTurfAdded.Add(entity)) // Already found by another lookup of this frame
                continue;

            var pos = xform.LocalPosition; // In the grid's tiles
            var on = new Vector2i((int)MathF.Floor(pos.X + 0.5f), (int)MathF.Floor(pos.Y + 0.5f));
            if (!byTile.TryGetValue(on, out var list)) {
                if (!_visTurfListPool.TryPop(out list)) {
                    list = new();
                    VisTurfListsMade++;
                }

                byTile[on] = list;
            }

            AddInOrder(list, entity);
        }
    }

    /// <summary>
    /// A new frame: the lists of entities by tile go back to a pool. Each frame made them new, one for each tile of
    /// the level below in view (TG-43: a /tg/ hole, 300 lists and their arrays a frame).
    /// </summary>
    private void ClearVisTurfContents() {
        _visTurfGridsLooked.Clear();
        _visTurfGridsGone.Clear();
        foreach (var (grid, byTile) in _visTurfContents) {
            if (byTile.Count == 0)
                _visTurfGridsGone.Add(grid);
            foreach (var list in byTile.Values) {
                list.Clear();
                _visTurfListPool.Push(list);
            }

            byTile.Clear();
        }

        // A grid with nothing for a whole frame (gone, or no turf of it shown): its table goes
        foreach (var grid in _visTurfGridsGone)
            _visTurfContents.Remove(grid);
    }

    /// <summary>Since start, for the test probe: lists of vis_contents turf contents made (not from the pool)</summary>
    public static long VisTurfListsMade;
    private readonly Stack<List<EntityUid>> _visTurfListPool = new();
    private readonly HashSet<EntityUid> _visTurfGridsLooked = new();
    private readonly List<EntityUid> _visTurfGridsGone = new();

    private static readonly List<EntityUid> NoEntities = new();
    private const int VisTurfChunk = 16;
    // Per frame: the entities on each tile of the levels that turfs in vis_contents came from, and the area to look in
    private readonly Dictionary<EntityUid, Dictionary<Vector2i, List<EntityUid>>> _visTurfContents = new();
    private readonly HashSet<EntityUid> _visTurfLookup = new();
    private readonly HashSet<EntityUid> _visTurfAdded = new();
    private readonly HashSet<(EntityUid, Vector2i)> _visTurfChunks = new();
    private Box2 _visTurfArea;

    /// <summary>The icon to draw for a vis_contents member. VIS_INHERIT_ICON, _ICON_STATE and _DIR need a copy that uses the parent's values.</summary>
    private DreamIcon GetVisIcon(DreamIcon visIcon, DreamIcon parent, VisFlags visFlags) {
        var inherit = visFlags & (VisFlags.InheritIcon | VisFlags.InheritIconState | VisFlags.InheritDir);
        if (inherit == VisFlags.None || visIcon.Appearance is not { } appearance)
            return visIcon;

        // An animated look (and the look an animation ended at) has no id. The variant is then made from the server's
        // look and follows this item. Drawn as itself, a /tg/ pipe's gas showed its file's "" state (TG-25).
        DreamIcon? source = null;
        uint id;
        if (appearance.TryGetId(out var appearanceId)) {
            id = appearanceId.Value;
        } else if (visIcon.ServerAppearanceId is { } serverId) {
            id = serverId;
            source = visIcon;
        } else {
            return visIcon;
        }

        var key = new VisVariantKey(id, inherit,
            (inherit & VisFlags.InheritIcon) != 0 ? parent.EffectiveIcon : null,
            (inherit & VisFlags.InheritIconState) != 0 ? parent.IconState : null,
            (inherit & VisFlags.InheritDir) != 0 ? parent.Direction : default, source);
        if (!_visVariants.TryGetValue(key, out var variant)) {
            variant = new VisVariant(visIcon.CreateVisVariant(key.AppearanceId, inherit, key.Icon, key.IconState, key.Dir, source));
            _visVariants.Add(key, variant);
        }

        variant.LastUsedFrame = _drawFrame;
        WatchVariant(variant);
        return variant.Icon;
    }

    /// <summary>Disposes of the vis_contents icon copies that no frame used for a time</summary>
    private void CleanUpVisVariants() {
        if (++_drawFrame % 60 != 0 || _visVariants.Count == 0)
            return;

        List<VisVariantKey>? unused = null;
        foreach (var (key, variant) in _visVariants) {
            if (variant.Holders == 0 && _drawFrame - variant.LastUsedFrame > 60)
                (unused ??= new()).Add(key);
        }

        if (unused == null)
            return;

        foreach (var key in unused) {
            _visVariants[key].Icon.Dispose();
            _visVariants.Remove(key);
        }
    }

    private readonly record struct VisVariantKey(uint AppearanceId, VisFlags Inherit, int? Icon, string? IconState, AtomDirection Dir, DreamIcon? Source);

    private sealed class VisVariant(DreamIcon icon) {
        public readonly DreamIcon Icon = icon;
        public uint LastUsedFrame;
        /// <summary>How many things in the kept list draw it</summary>
        public int Holders;
    }

    public ShaderInstance GetBlendAndColorShader(RendererMetaData iconMetaData, bool ignoreColor = false, bool useOverlayMode = false,
        PixelArt pixelArt = default) {
        BlendMode blendMode = useOverlayMode ? BlendMode.Overlay : iconMetaData.BlendMode;
        // BLEND_INSET_OVERLAY works in a keep-together group; elsewhere it is BLEND_OVERLAY
        if (blendMode == BlendMode.InsertOverlay && _keepTogetherDepth == 0)
            blendMode = BlendMode.Overlay;
        // blend_mode keeps any value 0 to 255, as in BYOND; one with no meaning draws as the default
        if (blendMode > BlendMode.InsertOverlay)
            blendMode = BlendMode.Default;

        ColorMatrix colorMatrix;
        if (ignoreColor)
            colorMatrix = ColorMatrix.Identity;
        else
            colorMatrix = iconMetaData.ColorMatrixToApply;

        // Plane masters, render-source relays and keep-together groups draw
        // render-target textures, whose content is already premultiplied (drawing a
        // straight source into a transparent target leaves Cs*a behind); compositing
        // those with the default SrcAlpha blend would apply alpha a second time and
        // darken every translucent RT hop, so Overlay/Default composites route
        // through the premultiplied variant, which blends (One, 1-SrcAlpha) and
        // applies a group's own alpha as a uniform scale of all four channels,
        // keeping the content premultiplied (an alpha-only modulate would not).
        var premultipliedSource = iconMetaData.IsPlaneMaster || iconMetaData.HasRenderSource ||
                                  iconMetaData.TextureOverridePremultiplied;
        var premultAlpha = premultipliedSource ? iconMetaData.AlphaToApply : 1f;

        if (premultipliedSource && blendMode is BlendMode.Default or BlendMode.Overlay) {
            if (colorMatrix.Equals(ColorMatrix.Identity) && premultAlpha == 1f)
                return PremultInstance(pixelArt);

            // RT's batching is a little broken: a shader with other parameters is a copy (kept for its values)
            return ParamShader(PremultInstance(pixelArt), ParamShaderKind.Premult, colorMatrix, premultAlpha, false);
        }

        var blendAndColor = BlendInstance(blendMode, pixelArt);
        if (!premultipliedSource && colorMatrix.Equals(ColorMatrix.Identity)) // We can get away with no duplication
            return blendAndColor;

        // RT's batching is a little broken: a shader with other parameters is a copy (kept for its values)
        return ParamShader(blendAndColor, ParamShaderKind.Blend, colorMatrix, premultAlpha, premultipliedSource,
            pixelArt.On);
    }

    public void DrawIcon(DrawingHandleWorld handle, Vector2i renderTargetSize, RendererMetaData iconMetaData, Vector2 positionOffset) {
        DreamIcon? icon = iconMetaData.MainIcon;
        if (icon == null)
            return;
        if (iconMetaData.InList && DrawStill(handle, renderTargetSize, iconMetaData, positionOffset))
            return;

        // Before the keep-together shift below: the matrix is for the render target's own pixels
        Matrix3x2? gridPixels = iconMetaData.GridToView is { } toView ? GridPixelMatrix(toView, positionOffset, IconSize) : null;

        //KEEP_TOGETHER groups
        bool keepTogether = iconMetaData.KeepTogetherGroup?.Count > 0; // Building the group texture empties the group
        if (keepTogether) {
            var (ktMin, ktSize) = GetKeepTogetherBounds(iconMetaData, renderTargetSize, positionOffset, out var contentMin, out var contentMax);
            var ktOffset = -ktMin / IconSize;
            iconMetaData.KeepTogetherContent = new Box2(Vector2.Max(contentMin - ktMin, Vector2.Zero),
                Vector2.Min(contentMax - ktMin, new Vector2(ktSize.X, ktSize.Y)));
            iconMetaData.TextureOverride = ProcessKeepTogether(handle, iconMetaData, ktSize, ktOffset, out var drawnPart);
            iconMetaData.KeepTogetherMenu = MenuPart(iconMetaData, drawnPart).Translated(-ktMin);
            iconMetaData.TextureOverridePremultiplied = true;
            positionOffset -= ktOffset; //correct for KT group texture offset
            // The mouse map draws from the same texture and must shift identically.
            iconMetaData.KeepTogetherPixelOffset = ktOffset * IconSize;
            iconMetaData.KeepTogetherDrawn = true;

            // A menu asked for this atom's picture: copy the main icon's tile out of the group texture, which goes
            // back to the pool at the end of the frame
            if (iconMetaData.MainIcon is { MenuSnapshotRequested: true } menuIcon)
                TakeMenuSnapshot(handle, iconMetaData, menuIcon);
        }

        //Maptext
        if (!string.IsNullOrWhiteSpace(iconMetaData.Maptext)) {
            var maptextSize = iconMetaData.MaptextSize!.Value;
            if (maptextSize.X == 0)
                maptextSize.X = 32;
            if (maptextSize.Y == 0)
                maptextSize.Y = 32;

            // Maptext inherits its face, size and class styling from the map control the
            // way BYOND resolves it. Re-stating it here rather than at interface load
            // keeps it correct across a winset that swaps the skin's style out.
            if (_interfaceManager.DefaultMap is {} map) {
                _mapTextRenderer.SetMapStyle(map.MapDescriptor.Style.Value,
                    map.MapDescriptor.FontFamily.Value, (int)map.MapDescriptor.FontSize.Value);
            }

            iconMetaData.TextureOverride = GetMaptextTexture(handle, iconMetaData.Maptext, maptextSize);
            // Text drawn into a transparent target comes out premultiplied. Without
            // this the composite applied alpha a second time, so a fading balloon
            // alert followed alpha-squared instead of alpha and did not match the
            // animation BYOND plays.
            iconMetaData.TextureOverridePremultiplied = true;
        }

        // A drawn render target's copy shares the atom's icon: keep the icon's offset for the atom's own draw
        var sharedOffset = iconMetaData.MainIcon?.TextureRenderOffset;
        // A plane image (plane master, relay) of a map drawn at screen resolution: more texels a map pixel
        iconMetaData.TexelScale = TexelScaleOf(iconMetaData.TextureOverride);
        var frame = keepTogether && iconMetaData.IsNestedGroup
            ? GetNestedTexture(handle, iconMetaData)
            : iconMetaData.GetTexture(this, handle);
        if (iconMetaData.HasRenderSource && sharedOffset != null && _drawnTargetOrigins.ContainsKey(iconMetaData.RenderSource!))
            iconMetaData.MainIcon!.TextureRenderOffset = sharedOffset.Value;
        var pixelPosition = (iconMetaData.Position + positionOffset) * IconSize;

        //if frame is null, this doesn't require a draw, so return NOP
        if (frame == null) {
            // An atom with no icon still draws its particles: TGMC particle holders have none
            DrawParticles(handle, iconMetaData, pixelPosition, renderTargetSize, gridPixels);
            return;
        }

        // A drawn render target holds the icon at its place already, filters' margin included
        var frameOffset = Vector2.Zero;
        if (iconMetaData.HasRenderSource && _drawnTargetOrigins.TryGetValue(iconMetaData.RenderSource!, out var sourceOrigin))
            frameOffset = sourceOrigin;
        else if (iconMetaData.MainIcon != null)
            frameOffset = iconMetaData.MainIcon.TextureRenderOffset / iconMetaData.TexelScale;
        pixelPosition += frameOffset;

        // BYOND draws atoms that have a scaling/rotating transform with bilinear
        // filtering, which keeps scaled gradients (e.g. lighting overlays) smooth.
        // DMI atlas textures must stay nearest-sampled, so blit the frame into a
        // bilinear render target at native size and draw that through the transform.
        // PIXEL_SCALE keeps the nearest sampling, so pixels stay sharp.
        // Smooth rotations (option): the pixel-art filter reads the bilinear copy too.
        var pixelArt = PixelArtFor(iconMetaData, gridPixels);
        var unsmoothed = frame;
        var shared = iconMetaData.FrameIsShared && !keepTogether && iconMetaData.Maptext == null;
        if (pixelArt.On && shared && DreamIcon.SharedSmoothFrames.GetInAtlas(this, handle, frame) is { } onPage) {
            frame = onPage;
            pixelArt = pixelArt with { Size = frame.Size };
        } else if (pixelArt.On ||
            ((IsScalingOrRotating(iconMetaData.TransformToApply) || HasSubPixelTranslation(iconMetaData.TransformToApply)) &&
            (iconMetaData.AppearanceFlags & AppearanceFlags.PixelScale) == 0 && !SharpAtScale(iconMetaData.TransformToApply))) {
            if (shared)
                frame = DreamIcon.SharedSmoothFrames.Get(this, _renderTargetPool, handle, frame);
            else if (ShipCuts && !keepTogether && iconMetaData.HasRenderSource && !_renderTargetPlanes.ContainsKey(iconMetaData.RenderSource!))
                frame = SmoothSource(handle, frame);
            else
                frame = SmoothForTransform(handle, frame, iconMetaData.IsPlaneMaster || iconMetaData.HasRenderSource ||
                    iconMetaData.TextureOverridePremultiplied);
        }

        if (TexKindWanted)
            CountTexKind(iconMetaData, frame, unsmoothed, keepTogether);

        Color colorToApply = iconMetaData.ColorToApply;
        // Premultiplied sources get their alpha in-shader (the premultAlpha uniform
        // scales all four channels); a modulate would only scale the alpha channel.
        if (!(iconMetaData.IsPlaneMaster || iconMetaData.HasRenderSource || iconMetaData.TextureOverridePremultiplied))
            colorToApply.A *= iconMetaData.AlphaToApply;

        var turnedGrid = gridPixels != null && pixelArt is { On: false, Free: true };
        // Sprites that blend would show the overlap
        var opaque = iconMetaData.BlendMode is BlendMode.Default or BlendMode.Overlay && colorToApply.A >= 1;
        var overlap = gridPixels != null && pixelArt.Free && opaque ? TurnedOverlap : 0;
        if (pixelArt.Size != Vector2i.Zero && pixelArt.Sides != PixelArt.All)
            pixelArt = pixelArt with { Overlap = overlap };
        handle.UseShader(GetBlendAndColorShader(iconMetaData, ignoreColor: true, pixelArt: pixelArt));

        // The engine linearizes modulate colors (Color.FromSrgb in DrawingHandleBase);
        // pre-encode so the round trip delivers the raw bytes - the world pipeline
        // does BYOND-style byte-space math.
        var srgbColor = Color.ToSrgb(colorToApply);

        // A stretched "a to b" screen_loc tiles from one sprite: only the draw repeats,
        // so the metadata, sorting and shader setup are paid once instead of per tile.
        // Map pixels: a plane image can hold more texels for each
        var frameSize = (Vector2)frame.Size / iconMetaData.TexelScale;
        var tileStep = frameSize;

        // A KEEP_TOGETHER group turns around its main icon, not the center of its texture.
        // The filter margin has to be added to the offset.
        Vector2? pivot = null;
        if (keepTogether) {
            Vector2 mainSize = iconMetaData.MainIcon?.DMI?.IconSize ?? new Vector2i(IconSize, IconSize);
            pivot = iconMetaData.KeepTogetherPixelOffset - frameOffset + mainSize / 2;
        } else if (iconMetaData.TexelScale != 1) {
            pivot = frameSize / 2;
        }

        // The corners aren't snapped, so snap the position to keep gliding sprites on whole pixels
        var framePosition = pixelPosition;
        if (pixelArt.Free && gridPixels == null) {
            framePosition = new Vector2(MathF.Floor(pixelPosition.X * _drawScale + 0.5f),
                MathF.Ceiling(pixelPosition.Y * _drawScale - 0.5f)) / _drawScale;
        }

        for (int tileX = 0; tileX < iconMetaData.RepeatX; tileX++) {
            for (int tileY = 0; tileY < iconMetaData.RepeatY; tileY++) {
                var tilePosition = framePosition + new Vector2(tileStep.X * tileX, tileStep.Y * tileY);

                handle.SetTransform(ToTarget(CalculateDrawingMatrix(iconMetaData.TransformToApply, tilePosition, frame.Size, renderTargetSize, pivot, gridPixels)));
                if (turnedGrid)
                    DrawFrameInside(handle, frame, frameSize, srgbColor, overlap);
                else
                    DrawFrame(handle, frame, frameSize, srgbColor, pixelArt, overlap);
            }
        }

        DrawParticles(handle, iconMetaData, pixelPosition, renderTargetSize, gridPixels);
    }

    // Apart from DrawIcon: a closure there was made for each sprite drawn
    private void TakeMenuSnapshot(DrawingHandleWorld handle, RendererMetaData iconMetaData, DreamIcon menuIcon) {
        menuIcon.MenuSnapshotRequested = false;
        var tile = menuIcon.DMI?.IconSize ?? new Vector2i(IconSize, IconSize);
        if (menuIcon.MenuSnapshot == null || menuIcon.MenuSnapshot.Size != tile) {
            menuIcon.MenuSnapshot?.Dispose();
            menuIcon.MenuSnapshot = _clyde.CreateRenderTarget(tile, new(RenderTargetColorFormat.Rgba8), name: "Menu icon");
        }

        var groupTexture = iconMetaData.TextureOverride!;
        handle.RenderInRenderTarget(menuIcon.MenuSnapshot, () => {
            handle.UseShader(null);
            handle.SetTransform(CreateRenderTargetFlipMatrix(tile, -iconMetaData.KeepTogetherPixelOffset));
            handle.DrawTextureRect(groupTexture, Box2.FromDimensions(Vector2.Zero, groupTexture.Size));
        }, Color.Transparent);
    }

    private void DrawParticles(DrawingHandleWorld handle, RendererMetaData iconMetaData, Vector2 pixelPosition, Vector2i renderTargetSize, Matrix3x2? gridPixels) {
        if (iconMetaData.Particles is null)
            return;

        DrawParticleSystem(handle, iconMetaData, pixelPosition, renderTargetSize, gridPixels);
    }

    // Apart from DrawParticles: its closure is made at the start of the method, also for a sprite with no particles
    private void DrawParticleSystem(DrawingHandleWorld handle, RendererMetaData iconMetaData, Vector2 pixelPosition, Vector2i renderTargetSize, Matrix3x2? gridPixels) {
        // The atom's colour, colour matrix and alpha apply to its particles: a TGMC particle holder in a sentinel's
        // vis_contents takes the sentinel's green (T75)
        var particleShader = GetBlendAndColorShader(iconMetaData);
        handle.UseShader(particleShader);
        var tint = iconMetaData.ColorToApply;
        tint.A *= iconMetaData.AlphaToApply;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        // A scaled or turned particle is drawn from a bilinear copy of its frame (MISC-31)
        Texture Smooth(Texture frame) {
            var smoothed = SmoothParticleFrame(handle, frame);
            handle.UseShader(particleShader);
            return smoothed;
        }

        // Particle positions count from the centre of the atom (BYOND), and a transform turns them about it: about
        // the middle of the particle area the particles of a lying TGMC human went tiles away (T74)
        PerfParticles += iconMetaData.Particles!.Draw(handle, ToTarget(CalculateDrawingMatrix(iconMetaData.TransformToApply,
            pixelPosition + new Vector2(IconSize / 2f), iconMetaData.Particles.RenderSize, renderTargetSize, Vector2.Zero, gridPixels)), tint, Smooth);
        PerfParticleDrawTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
        PerfParticleSystems++;
    }

    /// <summary>
    /// True if the matrix's linear part does anything besides translate, i.e. drawing
    /// with it will resample the texture off its pixel grid.
    /// </summary>
    /// <summary>A bilinear-sampled copy of the texture, for drawing through a scaling or rotating transform</summary>
    /// <param name="premultiplied">Whether the texture is from a render target (a group, a plane, maptext)</param>
    public Texture SmoothForTransform(DrawingHandleWorld handle, Texture frame, bool premultiplied) {
        var smoothed = _renderTargetPool.RentFiltered(frame.Size);
        DrawSmoothed(handle, frame, smoothed, premultiplied);
        _renderTargetPool.ReturnAtEndOfFrame(smoothed);
        return smoothed.Texture;
    }

    // Many sprites can show one atom's render target: /tg/'s starlight is one on every space turf
    private readonly Dictionary<Texture, Texture> _smoothSources = new(ReferenceEqualityComparer.Instance);

    /// <summary>The same for an atom's render target, which stays as it is once the planes are being drawn</summary>
    private Texture SmoothSource(DrawingHandleWorld handle, Texture source) {
        if (!_smoothSources.TryGetValue(source, out var smoothed)) {
            smoothed = SmoothForTransform(handle, source, true);
            _smoothSources.Add(source, smoothed);
        }

        return smoothed;
    }

    /// <summary>Draws the bilinear copy of <paramref name="frame"/> into <paramref name="smoothed"/> (same size, filtered)</summary>
    public void DrawSmoothed(DrawingHandleWorld handle, Texture frame, IRenderTexture smoothed, bool premultiplied = false) {
        SmoothPasses++;
        GpuTag("smooth");
        // A blend_mode none copy: alpha-blending here would multiply RGB by
        // alpha a second time and darken the result. The shader also bleeds
        // edge colors into transparent texels so the bilinear sampling below
        // doesn't interpolate soft edges toward black and outline the icon.
        // Premultiplied content has to fade to transparent black or it gets a bright outline
        var shader = premultiplied ? _clearBlackInstance : _edgeBleedInstance;
        BlitInto(handle, smoothed, shader, CreateRenderTargetFlipMatrix(smoothed.Size, Vector2.Zero), frame,
            new Box2(Vector2.Zero, frame.Size), Color.Black.WithAlpha(0));
        GpuTag(null);
    }

    /// <summary>As above, into a slot of an atlas page</summary>
    public void DrawSmoothed(DrawingHandleWorld handle, Texture frame, FrameAtlas.Slot slot) {
        SmoothPasses++;
        GpuTag("smooth");
        var page = slot.Page;
        var clear = page.Cleared ? (Color?)null : Color.Black.WithAlpha(0);
        page.Cleared = true;
        // The matrix's position counts from the bottom of the target (to the frame's bottom)
        var bottomLeft = new Vector2(slot.Position.X, page.Target.Size.Y - slot.Position.Y - frame.Size.Y);
        BlitInto(handle, page.Target, _edgeBleedInstance, CreateRenderTargetFlipMatrix(page.Target.Size, bottomLeft), frame,
            new Box2(Vector2.Zero, frame.Size), clear);
        GpuTag(null);
    }

    /// <summary>
    /// A bilinear copy of a frame for particles, its clear texels clear black. Drawn with the straight blend, a texel
    /// between a shape and its clear border fades to black as it fades out: BYOND's scaled and turned particles are
    /// as faint as that (scenes/partcal, TGMC's 3x3 "x" shape: ink at scale 0.6 BYOND 2551, this 3780, nearest
    /// sampling 14539; MISC-31). Soft texels keep their colour and alpha: TGMC's impact smoke (alpha about 0.33) is
    /// as bright as on BYOND (scenes/debris -D SMOKETEST; a premultiplied copy squared its alpha, T79).
    /// </summary>
    public Texture SmoothParticleFrame(DrawingHandleWorld handle, Texture frame) {
        var smoothed = _renderTargetPool.RentFiltered(frame.Size);
        BlitInto(handle, smoothed, _clearBlackInstance, CreateRenderTargetFlipMatrix(smoothed.Size, Vector2.Zero), frame,
            new Box2(Vector2.Zero, frame.Size), Color.Black.WithAlpha(0));
        _renderTargetPool.ReturnAtEndOfFrame(smoothed);
        return smoothed.Texture;
    }

    /// <summary>Whether a plane master's transform changes its plane's image (TGMC scales lower z-levels)</summary>
    public static bool TransformsPlane(RendererMetaData master) =>
        IsScalingOrRotating(master.TransformToApply) || master.TransformToApply.M31 != 0 || master.TransformToApply.M32 != 0;

    private static bool IsScalingOrRotating(in Matrix3x2 transform) {
        const float epsilon = 0.001f;

        return MathF.Abs(transform.M11 - 1) > epsilon || MathF.Abs(transform.M22 - 1) > epsilon ||
               MathF.Abs(transform.M12) > epsilon || MathF.Abs(transform.M21) > epsilon;
    }

    /// <summary>
    /// True if the matrix translation is not a whole number of pixels. BYOND samples such sprites with bilinear filtering.
    /// </summary>
    private static bool HasSubPixelTranslation(in Matrix3x2 transform) {
        const float epsilon = 0.001f;

        return MathF.Abs(transform.M31 - MathF.Round(transform.M31)) > epsilon ||
               MathF.Abs(transform.M32 - MathF.Round(transform.M32)) > epsilon;
    }

    /// <summary>
    /// Recreate all our render targets if our viewport size has changed.
    /// Also clears the mouse map and base render target.
    /// </summary>
    private void RefreshRenderTargets(DrawingHandleWorld handle, Vector2i size) {
        RefreshRenderTargets(handle, size, Planes, ref _baseRenderTarget, ref _mouseMapRenderTarget);
    }

    private void RefreshRenderTargets(DrawingHandleWorld handle, Vector2i size, Dictionary<int, DreamPlane> planes, ref IRenderTexture? baseRenderTarget) {
        if (baseRenderTarget == null || baseRenderTarget.Size != size) {
            baseRenderTarget?.Dispose();
            baseRenderTarget = _clyde.CreateRenderTarget(size, new(RenderTargetColorFormat.Rgba8), name: "Base Render Target");

            foreach (var (planeId, plane) in planes) {
                plane.SetMainRenderTarget(_clyde.CreateRenderTarget(PlaneSize(size), new(RenderTargetColorFormat.Rgba8), name: $"Plane {planeId}"));
            }
        }
    }

    private void RefreshRenderTargets(DrawingHandleWorld handle, Vector2i size, Dictionary<int, DreamPlane> planes, ref IRenderTexture? baseRenderTarget, ref IRenderTexture? mouseMapRenderTarget) {
        // Smooth rotations: the images MapScale times larger; the mouse map stays in map pixels
        if (baseRenderTarget == null || baseRenderTarget.Size != size * MapScale) {
            // A switch of the map scale and back keeps the images of the other scale (PERF-44)
            var want = size * MapScale;
            if (_spareBaseRenderTarget?.Size == want) {
                (baseRenderTarget, _spareBaseRenderTarget) = (_spareBaseRenderTarget, baseRenderTarget);
            } else {
                _spareBaseRenderTarget?.Dispose();
                _spareBaseRenderTarget = baseRenderTarget;
                baseRenderTarget = _clyde.CreateRenderTarget(want, new(RenderTargetColorFormat.Rgba8), name: "Base Render Target");
            }

            if (mouseMapRenderTarget == null || mouseMapRenderTarget.Size != size) {
                mouseMapRenderTarget?.Dispose();
                mouseMapRenderTarget = _clyde.CreateRenderTarget(size, new(RenderTargetColorFormat.Rgba8), name: "MouseMap");
            } else {
                _mouseMapLookup.Clear();
            }

            foreach (var (planeId, plane) in planes) {
                plane.SwitchMainRenderTarget(PlaneSize(size) * MapScale,
                    s => _clyde.CreateRenderTarget(s, new(RenderTargetColorFormat.Rgba8), name: $"Plane {planeId}"));
            }
        } else {
            // Clear the mouse map lookup dictionary
            _mouseMapLookup.Clear();
        }
    }

    private void ClearPlanes() {
        ClearPlanes(Planes);
    }

    private void ClearPlanes(Dictionary<int, DreamPlane> planes) {
        List<int>? removePlanes = null;
        foreach (var (planeIndex, plane) in planes) {

            // We can remove the plane if there was nothing on it last frame
            if (plane.Sprites.Count == 0 && plane.Master == null) {
                plane.Dispose();
                removePlanes ??= new();
                removePlanes.Add(planeIndex);
                continue;
            }

            plane.Clear();
        }

        if (removePlanes == null)
            return;

        foreach (var planeIndex in removePlanes) {
            planes.Remove(planeIndex);
        }
    }

    private DreamPlane GetPlane(int planeIndex, Vector2i viewportSize) {
        return GetPlane(Planes, planeIndex, viewportSize);
    }

    private DreamPlane GetPlane(Dictionary<int, DreamPlane> planes, int planeIndex, Vector2i viewportSize) {
        if (planes.TryGetValue(planeIndex, out var plane))
            return plane;

        var renderTarget = _clyde.CreateRenderTarget(PlaneSize(viewportSize) * MapScale, new(RenderTargetColorFormat.Rgba8), name: $"Plane {planeIndex}");
        PlanesMade++;

        plane = new(renderTarget);
        plane.Index = planeIndex;
        planes.Add(planeIndex, plane);
        _sawmill.Verbose($"Created plane {planeIndex}");
        return plane;
    }

    private void ProcessSprites(DrawingHandleWorld handle, Vector2i viewportSize, Box2 worldAABB) {
        RenderBakedChunks(handle);
        ProcessSprites(handle, viewportSize, worldAABB, Planes);
        AddEngineLightSprite(Planes, viewportSize);
        AddLight14Sprite(Planes, viewportSize);
        AddFovSprite(Planes, viewportSize);
    }

    private void ProcessSprites(DrawingHandleWorld handle, Vector2i viewportSize, Box2 worldAABB, Dictionary<int, DreamPlane> planes) {
        using var _ = _prof.Group("process sprites / draw render targets");
        // A kept set (PERF-16 part 4); a stack: a render target's draw can process the sprites of another view
        HashSet<string>? clearedRenderTargets = null;
        _renderTargetPlanes.Clear();

        // Sprites are sorted by plane, so skip the lookup while it stays the same
        DreamPlane? lastPlane = null;
        var lastIndex = 0;

        //all sprites with render targets get handled first - these are ordered by sprites.Sort(), so we can just iterate normally
        foreach (var sprite in _spriteContainer) {
            if (sprite.InList)
                sprite.ClearDrawn();
            // Not for a sprite that only fills a render target: an empty plane is freed in the next frame and made
            // again, a full size render target each frame (TG-43)
            DreamPlane plane = null!;
            if (sprite.IsPlaneMaster || string.IsNullOrEmpty(sprite.RenderTarget)) {
                if (lastPlane == null || lastIndex != sprite.Plane)
                    lastPlane = GetPlane(planes, sprite.Plane, viewportSize);
                lastIndex = sprite.Plane;
                plane = lastPlane;
            }

            if (!string.IsNullOrEmpty(sprite.RenderTarget)) {
                //if this sprite has a render target, draw it to a slate instead. If it needs to be drawn on the map, a second sprite instance will already have been created for that purpose
                if (!RenderSourceLookup.TryGetValue(sprite.RenderTarget, out var tmpRenderTarget)) {
                    // Only a "*" target: a drawn one (no "*") is drawn at the sprite's place from its corner
                    var size = sprite.IsPlaneMaster ? viewportSize * MapScale
                        : (sprite.RenderTarget[0] == '*' ? RenderTargetSize(sprite) : sprite.MainIcon?.DMI?.IconSize) ?? viewportSize;
                    // A drawn KEEP_TOGETHER group: the whole group (T78: TGMC's xenos have a render_target for their
                    // emissive blocker; the map shows them from it, and the Obliteration warning in the Conqueror's
                    // vis_contents was cut to its 64x64 icon)
                    if (!sprite.IsPlaneMaster && sprite.RenderTarget[0] != '*') {
                        if (sprite.KeepTogetherGroup?.Count > 0) {
                            var (ktMin, ktSize) = GetKeepTogetherBounds(sprite, viewportSize, -sprite.Position, out var contentMin, out var contentMax, clampToTarget: false);
                            size = ktSize;
                            _drawnTargetOrigins[sprite.RenderTarget] = ktMin;
                            // The target already includes the group's transform
                            Vector2 center = (sprite.MainIcon?.DMI?.IconSize ?? new Vector2i(IconSize, IconSize)) / 2f;
                            var menuPart = MenuPart(sprite, GroupDrawnPart(sprite, sprite.KeepTogetherGroup));
                            _drawnTargetContents[sprite.RenderTarget] = (
                                sprite.TransformToApply.TransformBox(new Box2(contentMin - center, contentMax - center)).Translated(center - ktMin),
                                sprite.TransformToApply.TransformBox(menuPart.Translated(-center)).Translated(center - ktMin));
                        } else if (!sprite.NoFilters && sprite.MainIcon?.Appearance?.Filters.Length > 0) {
                            // Room for the filters (an outline, a drop shadow) around the icon
                            const int filterMargin = 128;
                            size += new Vector2i(2 * filterMargin, 2 * filterMargin);
                            _drawnTargetOrigins[sprite.RenderTarget] = new Vector2(-filterMargin, -filterMargin);
                        }
                    }

                    // A plane image lasts from frame to frame when planes may be held (main map only)
                    if (sprite.IsPlaneMaster && sprite.RenderTarget[0] == '*' && ReferenceEquals(planes, Planes)) {
                        tmpRenderTarget = PlaneTarget(plane, size);
                    } else if (ReferenceEquals(planes, Planes) && AtomTargetOf(sprite, size) is { } keptTarget) {
                        tmpRenderTarget = keptTarget;
                    } else {
                        tmpRenderTarget = _renderTargetPool.Rent(size);
                        _renderTargetPool.ReturnAtEndOfFrame(tmpRenderTarget);
                    }

                    if (sprite.IsPlaneMaster && MapScale != 1)
                        _mapScaledTextures.Add(tmpRenderTarget.Texture);
                    RenderSourceLookup.Add(sprite.RenderTarget, tmpRenderTarget);
                }

                if (sprite.IsPlaneMaster) { //if this is also a plane master
                    sprite.Position = Vector2.Zero; //plane masters should not have a position offset
                    plane.Master = sprite;
                    plane.SetTemporaryRenderTarget(tmpRenderTarget);
                    _renderTargetPlanes[sprite.RenderTarget] = plane;
                } else { //if not a plane master, draw the sprite to the render target
                    //note we don't draw this to the mouse-map because that's handled when the RenderTarget is used as a source later
                    clearedRenderTargets ??= _clearedTargetSets.Count > 0 ? _clearedTargetSets.Pop() : new();
                    NoteTargetContent(sprite);
                    DrawAtomTarget(handle, tmpRenderTarget, sprite, clearedRenderTargets.Add(sprite.RenderTarget));
                }
            } else { //We are no longer dealing with RenderTargets, just regular old planes, so we collect the draw actions for batching
                //if this is a plane master then we don't render it, we just set it as the plane's master
                if (sprite.IsPlaneMaster) {
                    sprite.Position = Vector2.Zero; //plane masters should not have a position offset
                    plane.Master = sprite;

                    continue;
                }

                //add this sprite for rendering
                plane.Sprites.Add(sprite);
            }
        }

        if (clearedRenderTargets != null) {
            clearedRenderTargets.Clear();
            _clearedTargetSets.Push(clearedRenderTargets);
        }
    }

    private readonly Stack<HashSet<string>> _clearedTargetSets = new();

    /// <summary>
    /// The size of a sprite's render target: its icon, made bigger to hold the icon under its transform. TGMC's
    /// hologram scanline is scaled to the height of a 32x42 barricade; in a 32x32 target its mask cut the top and
    /// the bottom of the hologram off (T57).
    /// </summary>
    private static Vector2i? RenderTargetSize(RendererMetaData sprite) {
        if (sprite.MainIcon?.DMI?.IconSize is not { } iconSize)
            return null;

        var m = sprite.TransformToApply;
        var half = (Vector2)iconSize / 2f;
        var width = (int)MathF.Ceiling(2 * (MathF.Abs(m.M11) * half.X + MathF.Abs(m.M21) * half.Y) - 0.001f);
        var height = (int)MathF.Ceiling(2 * (MathF.Abs(m.M12) * half.X + MathF.Abs(m.M22) * half.Y) - 0.001f);
        // Even growth on each side keeps the icon on whole pixels in the middle
        width = Math.Min(iconSize.X + Math.Max(0, (width - iconSize.X + 1) / 2 * 2), 4096);
        height = Math.Min(iconSize.Y + Math.Max(0, (height - iconSize.Y + 1) / 2 * 2), 4096);
        return new Vector2i(width, height);
    }

    /// <summary>
    /// Used by <see cref="ProcessSprites"/> to render an icon onto its render_target.
    /// In a separate method to prevent unused closure allocations.
    /// </summary>
    private void DrawOnRenderTarget(DrawingHandleWorld handle, IRenderTexture renderTarget, RendererMetaData sprite, bool clearTarget) {
        // The icon in the middle of the target: a target made bigger for a transform has room on each side
        var iconSize = sprite.MainIcon?.DMI?.IconSize ?? renderTarget.Size;
        var margin = _drawnTargetOrigins.TryGetValue(sprite.RenderTarget!, out var origin)
            ? -origin / IconSize
            : Vector2.Max((Vector2)(renderTarget.Size - iconSize) / 2f / IconSize, Vector2.Zero);
        // In its own render target the sprite is upright: its grid's turn is not applied there
        var toView = sprite.GridToView;
        sprite.GridToView = null;
        var scale = BeginNative();
        _onTargetHandle = handle;
        _onTargetTarget = renderTarget;
        _onTargetSprite = sprite;
        _onTargetOffset = -sprite.Position + margin;
        handle.RenderInRenderTarget(renderTarget, _onTargetAction ??= DrawOnTarget, clearTarget ? new Color() : null);
        _drawScale = scale;
        sprite.GridToView = toView;
        NoteRenderTargetFilled(sprite.RenderTarget!, renderTarget);
    }

    private void DrawPlanes(DrawingHandleWorld handle, Box2 worldAABB) {
        if (MapScale != 1) {
            foreach (var plane in Planes.Values) {
                _mapScaledTextures.Add(plane.MainTexture);
                _mapScaledTextures.Add(plane.RenderTarget.Texture);
            }
        }

        ProbeMapScale = MapScale;
        if (MapScale != 1)
            ProbeScaledFrames++;
        ProbeScaledPlanes = MapScale != 1 ? Planes.Count : 0;
        _drawScale = MapScale;
        try {
            DrawPlanes(handle, worldAABB, Planes, _baseRenderTarget, _mouseMapRenderTarget, drawMouseMap: true);
        } finally {
            _drawScale = 1;
        }
    }

    // The planes in order, in kept lists (a ring: the draw, the mouse map and a ship's mouse map each take one). Keys
    // .Order() made an array each time (PERF-47).
    private readonly List<int>[] _planeOrders = {
        new List<int>(), new List<int>(), new List<int>(), new List<int>(), new List<int>(), new List<int>(),
        new List<int>(), new List<int>()
    };
    private int _planeOrderNext;

    private List<int> PlaneOrder(Dictionary<int, DreamPlane> planes) {
        var list = _planeOrders[_planeOrderNext++ & 7];
        list.Clear();
        foreach (var key in planes.Keys)
            list.Add(key);
        list.Sort();
        return list;
    }

    private void DrawPlanes(DrawingHandleWorld handle, Box2 worldAABB, Dictionary<int, DreamPlane> planes, IRenderTexture? baseRenderTarget, IRenderTexture? mouseMapRenderTarget, bool drawMouseMap) {
        if (baseRenderTarget == null)
            return;

        using (var _ = _prof.Group("draw planes map")) {
            handle.RenderInRenderTarget(baseRenderTarget, () => {
                var baseSize = NativeSize(baseRenderTarget.Size);
                foreach (int planeIndex in PlaneOrder(planes)) {
                    var plane = planes[planeIndex];

                    var drawStart = PlaneReuseWanted ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    plane.Draw(this, handle, worldAABB);
                    if (PlaneStatsWanted && drawMouseMap)
                        NotePlaneStats(planeIndex, plane);
                    if (PlaneReuseWanted && drawMouseMap)
                        NotePlaneReuse(planeIndex, plane, System.Diagnostics.Stopwatch.GetTimestamp() - drawStart, 0);
                    if (plane.SkippedEmpty)
                        continue;

                    if (plane.Master != null) {
                        // Don't draw this to the base render target if it has a RenderTarget starting with '*'
                        if (plane.Master.RenderTarget?.StartsWith('*') is true)
                            continue;

                        DreamPlane.Passes[4]++;
                        plane.Master.TextureOverride = plane.RenderTarget.Texture;
                        // The plane's own image has the margin: it starts one tile left of and below the view
                        DrawIcon(handle, baseSize, plane.Master, plane.HasMargin ? -Vector2.One : Vector2.Zero);
                    } else {
                        // Plane content is premultiplied; the default shader's SrcAlpha
                        // blend would apply the plane's alpha a second time.
                        DreamPlane.Passes[4]++;
                        handle.UseShader(_blendOverlayPremultInstance);
                        handle.SetTransform(ToTarget(CreateRenderTargetFlipMatrix(baseSize, Vector2.Zero)));
                        handle.DrawTextureRect(plane.RenderTarget.Texture, PlaneBox(plane, baseSize));
                    }
                }

                // opendream.debug_plane: replace the composited world with a single
                // plane's render target, so a capture shows that plane's raw content.
                var debugPlane = _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.DebugPlane);
                if (debugPlane != int.MinValue && planes.TryGetValue(debugPlane, out var dbg)) {
                    _debugBlitInstance.SetParameter("showAlpha",
                        _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.DebugPlaneAlpha));
                    handle.UseShader(_debugBlitInstance);
                    handle.SetTransform(ToTarget(CreateRenderTargetFlipMatrix(baseSize, Vector2.Zero)));
                    handle.DrawTextureRect(dbg.RenderTarget.Texture, PlaneBox(dbg, baseSize));
                }
            }, new Color());
        }

        if (drawMouseMap)
            SplitMark(9);
        _drawScale = 1; // The mouse map is in map pixels
        if (drawMouseMap && mouseMapRenderTarget != null) {
            if (!_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.DebugMouseMap)) {
                using (_prof.Group("draw planes mouse map"))
                    DrawOrLeaveMouseMap(handle, worldAABB, mouseMapRenderTarget);
                return;
            }

            using (_prof.Group("draw planes mouse map")) {
                var mouseStats = new MouseMapStats();
                _mouseMapWaits = false;
                _mouseMapBoxes.Clear();
                handle.RenderInRenderTarget(mouseMapRenderTarget, () => {
                    foreach (int planeIndex in PlaneOrder(planes))
                        planes[planeIndex].DrawMouseMap(handle, this, mouseMapRenderTarget.Size, worldAABB, mouseStats, planeIndex);
                }, new Color());
                DrawShipMouseMap(handle, worldAABB, planes, mouseMapRenderTarget.Size);

                if (++_mouseMapLogFrame % 120 == 0) {
                    _sawmill.Info(
                        $"MOUSEMAP registered={mouseStats.Registered} " +
                        $"skippedPlanes={mouseStats.SkippedPlanes} skippedSprites={mouseStats.SkippedSprites} " +
                        $"spriteTransparent={mouseStats.SpriteTransparent} passMouse={mouseStats.SpritePassMouse} " +
                        $"spriteNoTexture={mouseStats.SpriteNoTexture} | drawn last-to-first: " +
                        string.Join(",", mouseStats.RegisteredPerPlane.OrderByDescending(kv => kv.Key)
                            .Take(8).Select(kv => $"p{kv.Key}={kv.Value}")) +
                        (mouseStats.Notes.Count > 0 ? " | " + string.Join("; ", mouseStats.Notes) : ""));
                }
            }
        }
    }

    // The last turf icon on each tile whose appearance had arrived. A turf that changes its look gets an
    // appearance id the client may not have yet (it comes in a separate message); until it comes the tile keeps this
    // icon. Before, the tile drew nothing: TGMC lighting changes turf underlays, so shooting flashed black tiles.
    // A turf that changes every tick may never have its newest appearance in time, so the icon asked for last frame
    // is kept too: it becomes the one drawn once its appearance comes.
    private readonly Dictionary<(Vector2i Tile, int Z), (DreamIcon? Loaded, DreamIcon Requested)> _turfIconsOnTile = new();

    /// <summary>
    /// Draw order of turfs on one layer (below 0, lower first), as BYOND 516 (scene turfoutline): TOPDOWN from the
    /// north-east; SIDE_MAP rows from the north, each from the west; SIDE_MAP at TOPDOWN_LAYER (TGMC's floors)
    /// from the south-west.
    /// </summary>
    private int TurfSortId(int x, int y, float layer) {
        int sx = x & 0x3FFF, sy = y & 0xFFFF;
        if (_interfaceManager.MapFormat == MapFormat.Side) {
            sx = 0x3FFF - sx;
            if (layer >= RendererMetaData.TopdownLayer)
                sy = 0xFFFF - sy;
        }

        return -1 - (sy << 14 | sx);
    }

    private DreamIcon TurfIconToDraw(Vector2i tile, int z, uint appearanceId) {
        // A turf in an animate() has its own icon until the animation ends
        if (_appearanceSystem.GetAnimatedTurf(tile.X, tile.Y, z, _plainCollect) is { Appearance: not null } animated)
            return animated;

        var icon = _appearanceSystem.GetTurfIcon(appearanceId);
        var key = (tile, z);
        _turfIconsOnTile.TryGetValue(key, out var known);

        var loaded = known.Loaded;
        if (icon.Appearance != null)
            loaded = icon;
        else if (known.Requested?.Appearance != null)
            loaded = known.Requested;

        _turfIconsOnTile[key] = (loaded, icon);
        return icon.Appearance != null ? icon : loaded ?? icon;
    }

    // The eye drawn last, its look, place and see_invisible. TGMC's spatial agent: the key goes to a new body and the
    // ghost is deleted (qdel: moved to nullspace) in the same tick. The new body's look can come some ticks later (or
    // wait for its icon files): the old mob stays drawn until then, else no mob was drawn for those frames. BYOND shows
    // the new body in the next frame.
    private EntityUid _currentEye;
    private EntityUid _drawnEye;
    private DreamIcon? _drawnEyeIcon;
    private Vector2 _drawnEyePosition;
    private sbyte _drawnEyeSeeVis;
    private bool _drawnEyeDrawnNow;

    /// <summary>The old eye drawn while the new one waits. Owned: its entity is deleted, the icon is ours to dispose.</summary>
    private (EntityUid Uid, DreamIcon Icon, Vector2 Position, sbyte SeeVis, TimeSpan Since, bool Owned)? _heldEye;

    /// <summary>Sprites drawn this frame for the old eye after an eye change: held, or its entity still on the map (test probe)</summary>
    public int ProbeHeldEye;

    /// <summary>
    /// Keeps the sprite of a deleted entity that was the eye drawn last, or is held. False: the caller disposes it.
    /// </summary>
    public bool KeepRemovedEye(EntityUid uid, DMISpriteComponent sprite) {
        if (_heldEye is { } held && held.Uid == uid) {
            _heldEye = held with { Owned = true };
            return true;
        }

        if (uid != _drawnEye)
            return false;
        if (sprite.Icon.Appearance == null) {
            _drawnEye = EntityUid.Invalid; // Disposed by the caller
            _drawnEyeIcon = null;
            return false;
        }

        EndHeldEye();
        _heldEye = (uid, sprite.Icon, _drawnEyePosition, _drawnEyeSeeVis, _gameTiming.RealTime, true);
        _drawnEye = EntityUid.Invalid;
        _drawnEyeIcon = null;
        return true;
    }

    private void EndHeldEye() {
        if (_heldEye is { Owned: true } held)
            held.Icon.Dispose();
        _heldEye = null;
    }

    private void DrawHeldEye() {
        var ready = _spriteQuery.TryGetComponent(_currentEye, out var eyeSprite) && eyeSprite.Icon.Appearance != null;
        // The eye went to another entity and the old one left the map (nullspace, or into a container)
        if (_heldEye == null && !ready && _drawnEye.IsValid() && _drawnEye != _currentEye && !_drawnEyeDrawnNow &&
            _drawnEyeIcon?.Appearance != null &&
            (!_xformQuery.TryGetComponent(_drawnEye, out var oldXform) || oldXform.ParentUid != oldXform.GridUid)) {
            _heldEye = (_drawnEye, _drawnEyeIcon, _drawnEyePosition, _drawnEyeSeeVis, _gameTiming.RealTime, false);
            _drawnEye = EntityUid.Invalid;
            _drawnEyeIcon = null;
        }

        if (_heldEye is not { } held)
            return;

        var wait = TimeSpan.FromSeconds(_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.IconWait));
        if (ready || _gameTiming.RealTime - held.Since > wait || held.Icon.Appearance == null) {
            EndHeldEye();
            return;
        }

        var first = _spriteContainer.Count;
        int tValue = 0;
        ProcessIconComponents(held.Icon, held.Position, EntityUid.Invalid, false, ref tValue, _spriteContainer, held.SeeVis);
        ProbeHeldEye += _spriteContainer.Count - first;
    }

    private void CollectVisibleSprites(ViewAlgorithm.Tile?[,] tiles, EntityUid gridUid, MapGridComponent grid, TileRef eyeTile, sbyte seeVis, SightFlags sight, Box2 worldAABB, Box2 lookupBox, string? mapControlId) {
        var collectStart = System.Diagnostics.Stopwatch.GetTimestamp();
        ProbeAreaSprites = 0;
        _spriteContainer.Clear();
        _sortIndex = 0;
        ClearDrawnTargetOwners();
        SpriteCacheFrameStart();

        var eyeZ = _levelSystem.GetZ(gridUid);
        var bakeProbe = TurfBakeActive && mapControlId == null;
        if (bakeProbe)
            TurfBakeFrameStart();

        // Visible turf sprites. With Line of sight all of them, its shading hides the rest.
        StartShading(gridUid, mapControlId == null, sight);
        PlanTurfBake(tiles, gridUid, grid, eyeTile, eyeZ, seeVis, sight, mapControlId);
        StartList(gridUid, eyeZ, seeVis, mapControlId);
        var viewBox = lookupBox;
        _changesOn &= _listOn;
        if (_changesOn) {
            lookupBox = KeepCollectBox(lookupBox);
            CollectChangedTurfs(tiles, gridUid, grid, eyeTile, eyeZ, seeVis, sight);
        } else {
            StopChanges();
            CollectMapTurfs(tiles, gridUid, grid, eyeTile, eyeZ, seeVis, sight, bakeProbe);
        }

        if (bakeProbe)
            TurfBakeFrameEnd();
        AddBakedChunkSprites(gridUid);

        // Turfs of the other grids on the map, each in its own frame
        _otherTurfBox = worldAABB;
        foreach (var other in _otherGrids)
            CollectOtherGridTurfs(other, tiles, eyeTile, seeVis, sight, worldAABB);
        SetListGrid(gridUid, eyeZ, _viewGridRank);

        _turfSortId = 0;
        SplitMark(2);
        if (mapControlId == null)
            KeepFrameStart();

        // Visible entities
        using (var _ = _prof.Group("process entities")) {
            ProbeHeldEye = 0;
            if (_changesOn)
                CollectChangedEntities(tiles, gridUid, grid, eyeTile, seeVis, sight, lookupBox);
            else
                CollectMapEntities(tiles, gridUid, grid, eyeTile, seeVis, sight, lookupBox, mapControlId == null);
            EndListCollect();
            VerifyList(tiles, gridUid, grid, eyeTile, eyeZ, seeVis, sight, lookupBox, viewBox);
            DrawHeldEye();
            _drawnEyeDrawnNow = false;
        }

        SplitMark(3);
        ApplyCamera();
        CollectScreenObjects(seeVis, DrawBox(worldAABB).BottomLeft, mapControlId);
        SplitMark(4);

        using (_prof.Group("sort sprites")) {
            var sortStart = System.Diagnostics.Stopwatch.GetTimestamp();
            SortSprites(mapControlId == null);
            MergeList();
            var placeStart = System.Diagnostics.Stopwatch.GetTimestamp();
            SortTicks += placeStart - sortStart;
            if (_interfaceManager.MapFormat == MapFormat.Side)
                PlaceSpanningSprites(_spriteContainer);
            PlaceTicks += System.Diagnostics.Stopwatch.GetTimestamp() - placeStart;
            _perfSprites = _spriteContainer.Count;
        }

        SplitMark(5);
        if (mapControlId == null) {
            CollectTicks += System.Diagnostics.Stopwatch.GetTimestamp() - collectStart;
            CollectCalls++;
        }
    }

    /// <summary>Collects the turfs and areas of the eye's grid</summary>
    private void CollectMapTurfs(ViewAlgorithm.Tile?[,] tiles, EntityUid gridUid, MapGridComponent grid, TileRef eyeTile, int eyeZ, sbyte seeVis, SightFlags sight, bool bakeProbe = false) {
        foreach (var tile in tiles) {
            if (tile == null)
                continue;
            if (tile.NoTile)
                continue;
            if (_plainCollect && _changesStarted && !TurfInReach(eyeTile.GridIndices + (tile.DeltaX, tile.DeltaY)))
                continue;
            Vector2i tilePos = eyeTile.GridIndices + (tile.DeltaX, tile.DeltaY);
            var hidden = !tile.IsVisible && (sight & SightFlags.SeeTurfs) == 0;
            if (hidden && _shadeLight == 0)
                continue;
            if (_listOn && ListTileSame(tilePos, hidden))
                continue;

            if (hidden)
                StartHidden(SeenRound(tiles, tile.DeltaX + _tileInfoEyeIndex.X, tile.DeltaY + _tileInfoEyeIndex.Y) != 0);
            CollectMapTurf(tilePos, gridUid, grid, eyeZ, seeVis, bakeProbe);
            EndHidden();
        }
    }

    /// <returns>Whether the kept list has all of the tile's sprites, and nothing on it changes by itself</returns>
    private bool CollectMapTurf(Vector2i tilePos, EntityUid gridUid, MapGridComponent grid, int eyeZ, sbyte seeVis, bool bakeProbe = false) {
        _listTurf = tilePos;
        TileRef tileRef = _mapSystem.GetTileRef(gridUid, grid, tilePos);
        MapCoordinates worldPos = _mapSystem.GridTileToWorld(gridUid, grid, tilePos);
        if (!_hiddenTile && TileBaked(tilePos)) {
            var areaAt = _spriteContainer.Count;
            AddAreaSprites(tilePos, eyeZ, ToView(worldPos.Position) - Vector2.One, seeVis);
            TagGrid(areaAt, gridUid, null, _viewGridRank);
            return false;
        }

        if (_bakeOn)
            BakeTilesLive++;
        var flick = _hiddenTile ? null : _appearanceSystem.GetTurfFlick(tilePos.X, tilePos.Y, eyeZ);

        var tValue = 0;
        //pass the turf coords for client.images lookup
        Vector3 turfCoords = new Vector3(tileRef.X, tileRef.Y, eyeZ);
        var turfKey = (gridUid, tilePos, eyeZ);
        bakeProbe &= !_hiddenTile;
        if (bakeProbe && TurfBakeSkip == 1 && flick == null && TurfBakeSkips(turfKey, (uint)tileRef.Tile.TypeId, turfCoords)) {
            var skippedAt = _spriteContainer.Count;
            AddAreaSprites(tilePos, eyeZ, ToView(worldPos.Position) - Vector2.One, seeVis);
            TagGrid(skippedAt, gridUid, null, _viewGridRank);
            return false;
        }

        var turfIcon = TurfIconToDraw(tilePos, eyeZ, (uint)tileRef.Tile.TypeId);
        _turfSortId = TurfSortId(tileRef.X, tileRef.Y, turfIcon.Appearance?.Layer ?? 0);
        var first = _spriteContainer.Count;
        var turfPosition = _viewIsWorld ? worldPos.Position - Vector2.One : (Vector2)tilePos - new Vector2(0.5f);
        // PERF-16 part 5: the turf's sprites of the last frame while its icon tree is the same
        var firstSortIndex = _sortIndex;
        var turfCacheable = false;
        var turfKept = false;
        if (MissWhyOn && flick != null)
            NoteMiss("turf", "not kept: flick", turfIcon.Appearance);
        if (TurfInvisible(turfIcon, seeVis)) {
            AddInvisibleTurf(turfIcon, turfPosition, turfCoords, seeVis);
            bakeProbe = false;
        } else if (flick != null || !TryKeptTurf(turfIcon, turfKey, turfCoords, turfPosition, seeVis, out turfCacheable)) {
            var visTurfsAt = VisTurfsDrawn;
            ProcessIconComponents(turfIcon, turfPosition, EntityUid.Invalid, false, ref tValue, _spriteContainer, seeVis, turfCoords: _hiddenTile ? null : turfCoords, flick: flick);
            if (_hiddenTile)
                FinishHidden(_spriteContainer, first);
            if (turfCacheable)
                StoreKeptTurf(turfKey, first, firstSortIndex, turfPosition, seeVis, visTurfsAt);
            turfKept = turfCacheable && _listOn && ListNewTurf(turfKey, first, turfPosition, visTurfsAt);
        } else {
            turfKept = _keptTurfs.TryGetValue(turfKey, out var keptTurf) && keptTurf.Entry != null;
            if (SpriteCacheVerify)
                VerifyKeptTurf(turfIcon, first, turfPosition, turfCoords, seeVis);
        }

        if (_hiddenTile && !(turfKept && _changesOn)) // Those are counted with the rest of the list
            HiddenTurfs++;

        if (bakeProbe)
            NoteTurfBake(turfKey, (uint)tileRef.Tile.TypeId, turfIcon, first, turfPosition, turfCoords, flick != null);
        var still = false;
        if (_listOn)
            still = ListTileRest(tilePos, (uint)tileRef.Tile.TypeId, turfIcon, turfKept, turfPosition, seeVis);
        else
            AddAreaSprites(tilePos, eyeZ, turfPosition, seeVis);
        TagGrid(first, gridUid, null, _viewGridRank);
        return still;
    }

    /// <summary>Collects the movables on the eye's grid and the other grids</summary>
    private void CollectMapEntities(ViewAlgorithm.Tile?[,] tiles, EntityUid gridUid, MapGridComponent grid, TileRef eyeTile, sbyte seeVis, SightFlags sight, Box2 lookupBox, bool mainView) {
        // Which entities are drawn and where: on workers with opendream.parallel_collect (PERF-47)
        LookAtEntities(gridUid, grid, eyeTile, seeVis, sight, lookupBox, tiles, mainView);
        for (var preIndex = 0; preIndex < _preCount; preIndex++) {
            if (_pre[preIndex].Kind == PreKind.Serial) {
                LookAtEntity(preIndex, false);
                PreOnMain++;
            } else {
                PreOnWorkers++;
            }

            CollectMapEntity(preIndex, tiles, gridUid, grid, eyeTile, seeVis, sight);
        }
    }

    private void CollectMapEntity(int preIndex, ViewAlgorithm.Tile?[,] tiles, EntityUid gridUid, MapGridComponent grid, TileRef eyeTile, sbyte seeVis, SightFlags sight) {
        ref var pre = ref _pre[preIndex];
        if (pre.Reused)
            LooksReused++;
        else if (pre.Sprite != null)
            LooksFull++;
        var entity = pre.Uid;
        if (pre.Kind == PreKind.Skip && pre.Sprite == null)
            return;
        if (pre.Kind == PreKind.Hidden) {
            HiddenLightsSkipped++;
            return;
        }

        EntitiesWorked++;
        if (pre.Kind == PreKind.Skip)
            return;

        var sprite = pre.Sprite!;
        var transform = pre.Transform!;
        var imagesOnly = pre.ImagesOnly;
        if (pre.Kind == PreKind.OtherGrid) {
            if (!imagesOnly)
                CollectOtherGridEntity(entity, sprite, transform, tiles, eyeTile, seeVis, sight);
            return;
        }

        if (_listGrid != gridUid)
            SetListGrid(gridUid, _levelSystem.GetZ(gridUid), _viewGridRank);

        // Sorting uses the visual (glide-interpolated) position: side-map rows are derived from where the
        // sprite is drawn, so a gliding mob stays in its departure row (and above that row's floor objects)
        // until it has visually arrived.
        var worldPos = pre.WorldPos;
        var flick = pre.Flick;
        // A ship's matrix and back leaves the place a little off, by another bit each frame
        var viewPos = !_viewIsWorld && transform.ParentUid == gridUid ? transform.LocalPosition : ToView(worldPos);
        var sortPos = viewPos;

        var tValue = 0;
        var firstSprite = _spriteContainer.Count;
        // Drawn on whole pixels, as BYOND glides: the map corner is on whole pixels too, so the eye's mob and
        // what moves with it keep their place on the screen. At a part of a pixel each sprite was rounded on
        // its own (a turned one sampled bilinear): T73, the Behemoth's pillar shook 1 px against it.
        // Whole pixels of the view's frame: on board a ship that is the ship's tiles, as for its view corner.
        var drawPos = new Vector2(MathF.Round(viewPos.X * IconSize), MathF.Round(viewPos.Y * IconSize)) / IconSize;
        // PERF-16: the sprites of the last frame, moved, while the icon tree is the same
        var firstSortIndex = _sortIndex;
        var cacheable = false;
        if (MissWhyOn && (imagesOnly || flick != null))
            NoteMiss("entity", imagesOnly ? "not kept: images only" : "not kept: flick", sprite.Icon.Appearance);
        if (pre.Hidden)
            StartHidden(false);
        var keptHit = !imagesOnly && flick == null && (pre.KeptSame
            ? TryKeptSame(entity, sprite, drawPos, sortPos, seeVis, out cacheable)
            : TryKeptSprites(entity, sprite, drawPos, sortPos, seeVis, out cacheable));
        if (!keptHit) {
            if (cacheable)
                StartRecording();
            ProcessIconComponents(sprite.Icon, drawPos - new Vector2(0.5f), entity, false, ref tValue, _spriteContainer, seeVis, flick: flick, boundOffset: sprite.BoundOffset, sortPosition: sortPos - new Vector2(0.5f), footprintRows: BoundRows(sprite.BoundSize), imagesOnly: imagesOnly);
            if (_hiddenTile)
                FinishHidden(_spriteContainer, firstSprite);
            if (cacheable)
                StoreKeptSprites(entity, sprite, firstSprite, firstSortIndex, drawPos, sortPos, seeVis);
        } else if (SpriteCacheVerify) {
            VerifyKept(entity, sprite, firstSprite, drawPos, sortPos, seeVis);
        }

        EndHidden();
        TagGrid(firstSprite, gridUid, null, _viewGridRank);
        if (KeepCountOn && !imagesOnly)
            KeepCount(entity, sprite, transform, firstSprite, worldPos);
        if (imagesOnly)
            return;
        if (entity == _drawnEye) {
            _drawnEyeDrawnNow = true;
            if (entity != _currentEye)
                ProbeHeldEye += _spriteContainer.Count - firstSprite;
        }
        if (entity == _currentEye && sprite.Icon.Appearance != null) {
            _drawnEye = entity;
            _drawnEyeIcon = sprite.Icon;
            _drawnEyePosition = viewPos - new Vector2(0.5f);
            NoteEyeOnScreen(drawPos);
            _drawnEyeSeeVis = seeVis;
            _drawnEyeDrawnNow = true;
        }
    }

    /// <summary>Since start: sprites of more than one row looked at, and orders changed (test probe)</summary>
    public static long PlaceSpans, PlaceReorders, PlaceRows, PlacePairs, PlaceWindows, PlaceBigs, PlaceQueries, PlaceCalls, PlaceSprites;
    /// <summary>Stopwatch ticks since start: the sort, the place pass, keep-together group lists and keys (PERF-47)</summary>
    public static long SortTicks, PlaceTicks, KtPrepTicks;

    private static bool InPlaceRun(RendererMetaData a, RendererMetaData b) =>
        a.Plane == b.Plane && a.GridRank == b.GridRank && !b.IsScreen && !b.IsPlaneMaster &&
        string.IsNullOrEmpty(b.RenderTarget) && !b.IsBackgroundLayer && b.Layer < RendererMetaData.TopdownLayer;

    /// <summary>Two boxes share more than an edge (half a pixel)</summary>
    private bool Overlap(in Box2 a, in Box2 b) {
        var e = 0.5f / IconSize;
        return a.Left < b.Right - e && b.Left < a.Right - e && a.Bottom < b.Top - e && b.Bottom < a.Top - e;
    }

    /// <summary>
    /// SIDE_MAP: where two places overlap, BYOND draws by layer (scenes/sideoverlap). A place of more rows or a part
    /// row (pixel_y) can not be put in the row sort: TG-31, an item at the edge of a /tg/ table went under the table
    /// south of it; TG-35, the firelock on the south tile of a 2-tile door was drawn over the door. For each such sprite,
    /// the sprites that overlap it on the screen are put in place order.
    /// Pairs of two one-row places are in the right order after the sort (ComparePlace is CompareTo for them), so
    /// only a spanning sprite can break the rule, and only with a sprite that overlaps it on the screen. Those are
    /// found in a grid of screen cells, not by a scan of the view (TG-40: the scan and a pair matrix over its columns
    /// were 28% of the main thread in /tg/). Nothing is done for a spanning sprite in order with all of them.
    /// </summary>
    private void PlaceSpanningSprites(List<RendererMetaData> sprites) {
        PlaceCalls++;
        PlaceSprites += sprites.Count;
        _placeSpans.Clear();
        foreach (var s in sprites) {
            if (s.SpansRows && s.MapFormat == MapFormat.Side && InPlaceRun(s, s))
                _placeSpans.Add(s);
        }

        if (_placeSpans.Count == 0)
            return;

        PlaceIndexSprites(sprites);

        foreach (var u in _placeSpans) {
            PlaceSpans++;
            if (InPlace(u, out var before, out var after))
                continue;

            PlaceReorders++;
            // A place of more rows keeps its slot where it can (a 2-row door stays with its north row): a sprite that
            // must come before it moves up to it, one that must come after it moves down, if that breaks no rule of
            // their own. A part-row place moves itself.
            if (u.FootprintRows > 1 && MoveNearToPlace(sprites, u) && InPlace(u, out before, out after))
                continue;

            // Only the sprites that overlap it have an order with it: it can move past all others
            if (before < after) {
                MovePlace(sprites, u.PlaceIndex, before > u.PlaceIndex ? before : after);
                continue;
            }

            if (u.FootprintRows == 1 && MoveNearToPlace(sprites, u)) {
                if (InPlace(u, out before, out after))
                    continue;
                if (before < after) {
                    MovePlace(sprites, u.PlaceIndex, before > u.PlaceIndex ? before : after);
                    continue;
                }
            }

            PlaceByWindow(sprites, u);
        }
    }

    /// <summary>Whether all sprites that overlap <paramref name="u"/> are on their side of it. Also the last that must
    /// come before it and the first that must come after it.</summary>
    private bool InPlace(RendererMetaData u, out int before, out int after) {
        PlaceNear(u, _placeNear);
        before = -1;
        after = int.MaxValue;
        foreach (var m in _placeNear) {
            PlacePairs++;
            if (u.ComparePlace(m) > 0)
                before = Math.Max(before, m.PlaceIndex);
            else
                after = Math.Min(after, m.PlaceIndex);
        }

        return before < u.PlaceIndex && u.PlaceIndex < after;
    }

    private readonly List<RendererMetaData> _placeMove = new();
    private readonly List<RendererMetaData> _placeNearOther = new();

    /// <summary>Moves the sprites that are on the wrong side of <paramref name="u"/> next to it, while each can go
    /// there with no other rule broken. False when none moved.</summary>
    private bool MoveNearToPlace(List<RendererMetaData> sprites, RendererMetaData u) {
        _placeMove.Clear();
        foreach (var m in _placeNear) {
            if ((m.PlaceIndex > u.PlaceIndex) == (u.ComparePlace(m) > 0))
                _placeMove.Add(m);
        }

        // Those after it nearest first, then those before it nearest first (a kept comparer: a closure each call was
        // a tenth of a walking /tg/ client's garbage, PERF-47)
        if (_placeMove.Count > 1) {
            _nearestFirst.At = u.PlaceIndex;
            // A kept delegate: Sort(IComparer) makes a new one from the comparer each call
            _placeMove.Sort(_nearestFirstCompare ??= _nearestFirst.Compare);
        }

        var moved = false;
        foreach (var m in _placeMove) {
            if ((m.PlaceIndex > u.PlaceIndex) != (u.ComparePlace(m) > 0))
                continue; // moved with another
            if (!MoveChain(sprites, m, u))
                return moved;
            moved = true;
        }

        return moved;
    }

    private sealed class NearestFirst : IComparer<RendererMetaData> {
        public int At;

        public int Compare(RendererMetaData? x, RendererMetaData? y) {
            var xAfter = x!.PlaceIndex > At;
            if (xAfter != (y!.PlaceIndex > At))
                return xAfter ? -1 : 1;
            return xAfter ? x.PlaceIndex.CompareTo(y.PlaceIndex) : y.PlaceIndex.CompareTo(x.PlaceIndex);
        }
    }

    private readonly NearestFirst _nearestFirst = new();
    private Comparison<RendererMetaData>? _nearestFirstCompare;
    private readonly List<RendererMetaData> _placeChain = new();
    private int _placeMark;

    /// <summary>Most sprites moved with one (a mob, its overlays that must stay over it, what is on its tile)</summary>
    private const int PlaceChainMax = 48;

    /// <summary>
    /// Moves <paramref name="m"/> to the other side of <paramref name="u"/>, with each sprite it passes that must stay on
    /// its side of it (its own overlays over a mob), and of those. False, and no change, when <paramref name="u"/> would
    /// have to go too or the chain is long.
    /// </summary>
    private bool MoveChain(List<RendererMetaData> sprites, RendererMetaData m, RendererMetaData u) {
        var down = m.PlaceIndex < u.PlaceIndex;
        int lo = Math.Min(m.PlaceIndex, u.PlaceIndex), hi = Math.Max(m.PlaceIndex, u.PlaceIndex);
        var mark = ++_placeMark;
        _placeChain.Clear();
        _placeChain.Add(m);
        m.PlaceMark = mark;
        // Parts of one atom drawn at one place have the same sprites near them: one query for them all
        var lastUid = EntityUid.Invalid;
        var lastBox = default(Box2);
        for (var k = 0; k < _placeChain.Count; k++) {
            var c = _placeChain[k];
            if (k == 0 || c.Uid != lastUid || c.PlaceBox != lastBox) {
                PlaceNear(c, _placeNearOther);
                lastUid = c.Uid;
                lastBox = c.PlaceBox;
            }

            foreach (var s in _placeNearOther) {
                PlacePairs++;
                if (s.PlaceMark == mark || s.PlaceIndex < lo || s.PlaceIndex > hi)
                    continue;
                // Passed by the move and must stay on its side of c
                var cmp = c.ComparePlace(s);
                if (down ? s.PlaceIndex <= c.PlaceIndex || cmp > 0 : s.PlaceIndex >= c.PlaceIndex || cmp < 0)
                    continue;
                if (s == u || _placeChain.Count >= PlaceChainMax)
                    return false;
                // It goes to the other side of u too
                if (Overlap(s.PlaceBox, u.PlaceBox) && (down ? s.ComparePlace(u) < 0 : s.ComparePlace(u) > 0))
                    return false;
                s.PlaceMark = mark;
                _placeChain.Add(s);
            }
        }

        // The chain keeps its order and goes past the others, which keep theirs
        _placeChain.Sort(static (x, y) => x.PlaceIndex.CompareTo(y.PlaceIndex));
        if (down) {
            var w = lo;
            for (var k = lo; k <= hi; k++) {
                var s = sprites[k];
                if (s.PlaceMark == mark)
                    continue;
                sprites[w] = s;
                s.PlaceIndex = w++;
            }

            foreach (var s in _placeChain) {
                sprites[w] = s;
                s.PlaceIndex = w++;
            }
        } else {
            var w = hi;
            for (var k = hi; k >= lo; k--) {
                var s = sprites[k];
                if (s.PlaceMark == mark)
                    continue;
                sprites[w] = s;
                s.PlaceIndex = w--;
            }

            for (var k = _placeChain.Count - 1; k >= 0; k--) {
                sprites[w] = _placeChain[k];
                _placeChain[k].PlaceIndex = w--;
            }
        }

        return true;
    }

    private static void MovePlace(List<RendererMetaData> sprites, int from, int to) {
        var u = sprites[from];
        var step = to > from ? 1 : -1;
        for (var k = from; k != to; k += step) {
            sprites[k] = sprites[k + step];
            sprites[k].PlaceIndex = k;
        }

        sprites[to] = u;
        u.PlaceIndex = to;
    }

    /// <summary>
    /// A spanning sprite that must go after a sprite that is after one that must come after it: the sprites in its
    /// window rows and columns are put in place order among their own slots (TG-31's first form).
    /// </summary>
    private void PlaceByWindow(List<RendererMetaData> sprites, RendererMetaData u) {
        PlaceWindows++;
        var i = u.PlaceIndex;
        var south = u.PlaceSouth;
        var loRow = (int)MathF.Floor(south) - 3;
        var hiRow = (int)MathF.Ceiling(south + u.FootprintRows) + 1;
        var a = i;
        while (a > 0 && InPlaceRun(u, sprites[a - 1]) && sprites[a - 1].SortRow <= hiRow)
            a--;
        var b = i;
        while (b + 1 < sprites.Count && InPlaceRun(u, sprites[b + 1]) && sprites[b + 1].SortRow >= loRow)
            b++;

        PlaceRows += b - a + 1;
        var box = u.PlaceBox;
        var hi = i;
        float left = box.Left, right = box.Right;
        for (var k = a; k <= b; k++) {
            var other = sprites[k].PlaceBox;
            if (k == i || !Overlap(box, other))
                continue;

            hi = Math.Max(hi, k);
            left = Math.Min(left, other.Left);
            right = Math.Max(right, other.Right);
        }

        _placeSlots.Clear();
        _placeBoxes.Clear();
        var self = 0;
        for (var k = a; k <= hi; k++) {
            var other = sprites[k].PlaceBox;
            if (k != i && !(other.Left < right && left < other.Right))
                continue;
            if (k == i)
                self = _placeSlots.Count;
            _placeSlots.Add(k);
            _placeBoxes.Add(other);
        }

        if (!OrderPlaces(sprites, self))
            return;

        for (var m = 0; m < _placeSlots.Count; m++) {
            sprites[_placeSlots[m]] = _placeOrder[m];
            _placeOrder[m].PlaceIndex = _placeSlots[m];
        }
    }

    private readonly List<RendererMetaData> _placeSpans = new();
    private readonly List<RendererMetaData> _placeNear = new();
    private readonly List<RendererMetaData> _placeBig = new();
    private readonly List<RendererMetaData> _placeIndexed = new();
    private readonly List<int> _placePlaneList = new();
    private readonly List<int> _placeUsed = new();
    private List<RendererMetaData>?[] _placeGrid = new List<RendererMetaData>?[256];
    private int _placeX0, _placeY0, _placeW, _placeH, _placeStamp;

    /// <summary>A box over more cells than this is looked at by every query, not put in each cell</summary>
    private const int PlaceBigCells = 16;

    private (int x0, int y0, int x1, int y1) PlaceCellRange(in Box2 box) {
        var e = 0.5f / IconSize;
        return ((int)MathF.Floor(box.Left + e), (int)MathF.Floor(box.Bottom + e),
            (int)MathF.Floor(box.Right - e), (int)MathF.Floor(box.Top - e));
    }

    /// <summary>
    /// Sets each sprite's index; puts the sprites of the planes with a spanning sprite (the others have no pair to
    /// look at) in a grid of screen cells, one grid a plane.
    /// </summary>
    private void PlaceIndexSprites(List<RendererMetaData> sprites) {
        foreach (var k in _placeUsed)
            _placeGrid[k]!.Clear();
        _placeUsed.Clear();
        _placeBig.Clear();
        _placeIndexed.Clear();
        _placePlaneList.Clear();
        foreach (var s in _placeSpans) {
            if (!_placePlaneList.Contains(s.Plane))
                _placePlaneList.Add(s.Plane);
        }

        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        for (var i = 0; i < sprites.Count; i++) {
            var s = sprites[i];
            s.PlaceIndex = i;
            if (!_placePlaneList.Contains(s.Plane) || s.MapFormat != MapFormat.Side || !InPlaceRun(s, s))
                continue;

            s.PlaceBox = SpriteBox(s);
            var (x0, y0, x1, y1) = PlaceCellRange(s.PlaceBox);
            if ((x1 - x0 + 1) * (y1 - y0 + 1) > PlaceBigCells) {
                _placeBig.Add(s);
                PlaceBigs++;
                continue;
            }

            _placeIndexed.Add(s);
            minX = Math.Min(minX, x0);
            minY = Math.Min(minY, y0);
            maxX = Math.Max(maxX, x1);
            maxY = Math.Max(maxY, y1);
        }

        if (_placeIndexed.Count == 0) {
            _placeW = _placeH = 0;
            return;
        }

        _placeX0 = minX;
        _placeY0 = minY;
        _placeW = maxX - minX + 1;
        _placeH = maxY - minY + 1;
        var size = _placeW * _placeH * _placePlaneList.Count;
        if (size > 1 << 18) { // sprites far apart: all looked at by every query
            _placeBig.AddRange(_placeIndexed);
            _placeW = _placeH = 0;
            return;
        }

        if (_placeGrid.Length < size)
            Array.Resize(ref _placeGrid, size);

        foreach (var s in _placeIndexed) {
            var (x0, y0, x1, y1) = PlaceCellRange(s.PlaceBox);
            var plane = _placePlaneList.IndexOf(s.Plane) * _placeH;
            for (var y = y0; y <= y1; y++) {
                var row = (plane + y - _placeY0) * _placeW - _placeX0;
                for (var x = x0; x <= x1; x++) {
                    var list = _placeGrid[row + x];
                    if (list == null) {
                        list = new List<RendererMetaData>();
                        _placeGrid[row + x] = list;
                    }

                    if (list.Count == 0)
                        _placeUsed.Add(row + x);
                    list.Add(s);
                }
            }
        }
    }

    /// <summary>The sprites of <paramref name="u"/>'s run that overlap it on the screen, in no set order</summary>
    private void PlaceNear(RendererMetaData u, List<RendererMetaData> result) {
        result.Clear();
        var stamp = ++_placeStamp;
        u.PlaceStamp = stamp;
        PlaceQueries++;
        var (x0, y0, x1, y1) = PlaceCellRange(u.PlaceBox);
        var plane = _placePlaneList.IndexOf(u.Plane);
        if (plane >= 0 && _placeW > 0) {
            x0 = Math.Max(x0, _placeX0);
            y0 = Math.Max(y0, _placeY0);
            x1 = Math.Min(x1, _placeX0 + _placeW - 1);
            y1 = Math.Min(y1, _placeY0 + _placeH - 1);
            for (var y = y0; y <= y1; y++) {
                var row = (plane * _placeH + y - _placeY0) * _placeW - _placeX0;
                for (var x = x0; x <= x1; x++) {
                    if (_placeGrid[row + x] is { Count: > 0 } list)
                        PlaceNearIn(u, list, stamp, result);
                }
            }
        }

        PlaceNearIn(u, _placeBig, stamp, result);
    }

    private void PlaceNearIn(RendererMetaData u, List<RendererMetaData> list, int stamp, List<RendererMetaData> result) {
        foreach (var s in list) {
            if (s.Plane != u.Plane)
                continue;
            PlaceRows++;
            if (s.PlaceStamp == stamp)
                continue;
            s.PlaceStamp = stamp;
            if (InPlaceRun(u, s) && Overlap(u.PlaceBox, s.PlaceBox))
                result.Add(s);
        }
    }

    private readonly List<int> _placeSlots = new();
    private readonly List<Box2> _placeBoxes = new();
    private readonly List<RendererMetaData> _placeOrder = new();
    private bool[] _placeBefore = new bool[64 * 64];
    private int[] _placeIn = new int[64];
    private bool[] _placeDone = new bool[64];

    /// <summary>
    /// Puts the sprites in <see cref="_placeSlots"/> (slot order) in <see cref="_placeOrder"/>: <paramref name="self"/> as early as
    /// its must-come-first sprites let it (a 2-row door stays with its north row), then the others, each as early in
    /// slot order as the pair rules let it. False when no rule is broken (no order made).
    /// </summary>
    private bool OrderPlaces(List<RendererMetaData> sprites, int self) {
        var c = _placeSlots.Count;
        PlacePairs += c * (c - 1) / 2;
        if (_placeIn.Length < c) {
            _placeBefore = new bool[c * c];
            _placeIn = new int[c];
            _placeDone = new bool[c];
        }

        var broken = false;
        for (var m = 0; m < c; m++) {
            _placeIn[m] = 0;
            _placeDone[m] = false;
        }

        for (var m = 0; m < c; m++) {
            var x = sprites[_placeSlots[m]];
            _placeBefore[m * c + m] = false;
            for (var n = m + 1; n < c; n++) {
                var mFirst = false;
                var nFirst = false;
                if (Overlap(_placeBoxes[m], _placeBoxes[n])) {
                    mFirst = x.ComparePlace(sprites[_placeSlots[n]]) < 0;
                    nFirst = !mFirst;
                    broken |= nFirst;
                }

                _placeBefore[m * c + n] = mFirst;
                _placeBefore[n * c + m] = nFirst;
                if (mFirst)
                    _placeIn[n]++;
                if (nFirst)
                    _placeIn[m]++;
            }
        }

        if (!broken)
            return false;

        // Sprites that must come before self, by way of others too
        _placeOrder.Clear();
        MarkBefore(self, c);
        _placeDone[self] = false;
        for (var m = 0; m < c; m++) {
            if (!_placeDone[m])
                continue;
            _placeDone[m] = false;
            _placeIn[m] += c * c; // marked: in the first group
        }

        PickPlaces(sprites, c, true);
        PlacePick(sprites, self, c);
        PickPlaces(sprites, c, false);

        return true;
    }

    private void MarkBefore(int m, int c) {
        for (var n = 0; n < c; n++) {
            if (_placeBefore[n * c + m] && !_placeDone[n]) {
                _placeDone[n] = true;
                MarkBefore(n, c);
            }
        }
    }

    // Picks in slot order each sprite with no sprite left that must come before it; in a loop, the first left
    private void PickPlaces(List<RendererMetaData> sprites, int c, bool marked) {
        while (true) {
            var pick = -1;
            var any = -1;
            for (var m = 0; m < c; m++) {
                if (_placeDone[m] || (_placeIn[m] >= c * c) != marked)
                    continue;
                if (any < 0)
                    any = m;
                if (_placeIn[m] % (c * c) == 0) {
                    pick = m;
                    break;
                }
            }

            if (any < 0)
                return;
            PlacePick(sprites, pick >= 0 ? pick : any, c);
        }
    }

    private void PlacePick(List<RendererMetaData> sprites, int m, int c) {
        _placeDone[m] = true;
        _placeOrder.Add(sprites[_placeSlots[m]]);
        for (var n = 0; n < c; n++) {
            if (_placeBefore[m * c + n])
                _placeIn[n]--;
        }
    }

    /// <summary>Where the icon is drawn, in tiles, without its transform</summary>
    private Box2 SpriteBox(RendererMetaData s) {
        var size = s.MainIcon?.DMI?.IconSize ?? new Vector2i(IconSize, IconSize);
        return Box2.FromDimensions(s.Position, (Vector2)size / IconSize);
    }

    // The plane masters ("p" plane) and screen relays ("r" render_source) drawn last frame per map control. A new HUD
    // (a new body in TGMC) swaps them for new objects in one server tick, but a new one can come a frame after the
    // old one went: the plane drew without its master (TGMC's lighting plate), or its render target with no relay
    // (the whole view black), and the screen flashed.
    // Offset: the place relative to the view, so a held one moves with the view. Age: frames it was held.
    private readonly Dictionary<string, Dictionary<string, (DreamIcon Icon, Vector2 Offset, EntityUid Uid, int Age)>> _heldPlaneMasters = new();
    // A hold covers a new HUD's objects on their way (a server tick or two); never longer
    private const int MaxHeldFrames = 60;
    private int _lastShownScreenObjects;
    private int _lastPlaneMasters;

    // The place of screen_loc "1,1" for the screen objects in work now
    private Vector2 _screenOrigin;

    private readonly List<(EntityUid Uid, DMISpriteComponent Sprite, ScreenLocation ScreenLocation, Vector2i IconSize)>
        _screenObjectsScratch = new();
    private readonly Dictionary<string, (DreamIcon Icon, Vector2 Offset, EntityUid Uid, int Age)> _planeMastersScratch = new();
    private readonly Dictionary<int, string> _planeMasterKeys = new();
    private readonly Dictionary<(string, int), string> _relayKeys = new();

    private string PlaneMasterKey(int plane) {
        if (!_planeMasterKeys.TryGetValue(plane, out var key)) {
            key = "p" + plane.ToString(CultureInfo.InvariantCulture);
            if (_planeMasterKeys.Count < 4096)
                _planeMasterKeys[plane] = key;
        }

        return key;
    }

    private string RelayKey(string renderSource, int plane) {
        if (!_relayKeys.TryGetValue((renderSource, plane), out var key)) {
            key = $"r{renderSource}|{plane}";
            if (_relayKeys.Count < 4096)
                _relayKeys[(renderSource, plane)] = key;
        }

        return key;
    }

    private void CollectScreenObjects(sbyte seeVis, Vector2 viewOffset, string? mapControlId) {
        if (ScreenOverlayEnabled) {
            using var _ = _prof.Group("screen objects");
            if (mapControlId == null) {
                var firstKept = _spriteContainer.Count;
                if (TryKeptScreenObjects(seeVis, viewOffset)) {
                    if (ListVerifyOn)
                        CheckKeptScreen(firstKept, seeVis, viewOffset);
                    return;
                }

                StartKeptScreen();
            }

            var turnsWithMap = false;
            _perfScreenSprites = 0;

            // Kept lists and keys: made each frame they were 3 MB/s of garbage in /tg/ (206 screen objects, 100 plane
            // masters; PERF-16)
            var screenObjects = _screenObjectsScratch;
            screenObjects.Clear();
            ScreenLocationBounds screenBounds = new(0, 0, _interfaceManager.View.Width, _interfaceManager.View.Height);
            // What the default map grows to. BYOND grows it by whole tiles: pixel offsets don't widen it.
            ScreenLocationBounds mapBounds = screenBounds;

            // The default map grows past the view to fit screen objects outside it, so the
            // viewport's corner is no longer the view's. Screen positions stay relative to the view.
            if (mapControlId == null) {
                var displayed = _interfaceManager.DefaultMapBounds;
                viewOffset -= new Vector2(displayed.Left, displayed.Bottom);
            }

            int totalScreenObjects = 0;
            int nullSpriteOrLocation = 0;
            // Screen objects that cannot be drawn yet: their entity, screen_loc or appearance has not come
            int pending = 0;
            int invisibleObjects = 0;
            int wrongMapControl = 0;
            int matchingObjects = 0;
            foreach (var net in _screenOverlaySystem.ScreenObjects) {
                totalScreenObjects++;
                // Pending: the entity or its appearance has not come yet. No screen_loc is not pending: TGMC keeps
                // such objects in client.screen for good, and the holds below then never ended.
                if (!_entityManager.TryGetEntity(net, out var uidOrNull) || uidOrNull is not { } uid ||
                    !_entityManager.TryGetComponent(uid, out DMISpriteComponent? sprite)) {
                    // Deleted while the new screen waits: drawn with no entity, as a held plane master
                    if (!_screenOverlaySystem.Kept.TryGetValue(net, out sprite)) {
                        nullSpriteOrLocation++;
                        pending++;
                        continue;
                    }

                    uid = EntityUid.Invalid;
                }

                if (mapControlId == null)
                    _screenUids.Add(uid); // Also the ones that aren't shown yet
                if (sprite.Icon.Appearance == null)
                    pending++;
                if (sprite.ScreenLocation == null) {
                    nullSpriteOrLocation++;
                    continue;
                }
                if (!_spriteSystem.IsVisible(sprite, null, seeVis, null)) {
                    invisibleObjects++;
                    continue;
                }
                if (!string.Equals(sprite.ScreenLocation.MapControl, mapControlId, StringComparison.OrdinalIgnoreCase)) {
                    wrongMapControl++;
                    continue;
                }
                matchingObjects++;

                ScreenLocation screenLocation = sprite.ScreenLocation;
                Vector2i dmiIconSize = sprite.Icon.DMI?.IconSize ?? new(IconSize, IconSize);
                screenObjects.Add((uid, sprite, screenLocation, dmiIconSize));
                if (!screenLocation.AnchorToScreenBounds) {
                    var objectBounds = screenLocation.GetScreenBounds(_interfaceManager.View, IconSize, dmiIconSize);
                    var pixelX = screenLocation.PixelOffsetX / (float)IconSize;
                    var pixelY = screenLocation.PixelOffsetY / (float)IconSize;

                    screenBounds = screenBounds.Include(objectBounds);
                    var grown = mapBounds.Include(new(objectBounds.Left - pixelX, objectBounds.Bottom - pixelY,
                        objectBounds.Right - pixelX, objectBounds.Top - pixelY));
                    if (grown != mapBounds && mapControlId == null && grown != _interfaceManager.DefaultMapBounds &&
                        _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.DebugRenderPerf))
                        _sawmill.Info($"map grows to {grown} for screen object {sprite.Icon.Appearance?.Name} " +
                                      $"icon={sprite.Icon.DMI?.IconSize} screen_loc={screenLocation}");
                    mapBounds = grown;
                }
            }

            if (mapControlId == null)
                _interfaceManager.UpdateDefaultMapScreenBounds(mapBounds);

            var planeMastersNow = _planeMastersScratch;
            planeMastersNow.Clear();
            _screenOrigin = viewOffset;
            foreach ((EntityUid uid, DMISpriteComponent sprite, ScreenLocation screenLocation, Vector2i dmiIconSize) in screenObjects) {
                Vector2 position = screenLocation.GetViewPosition(viewOffset, _interfaceManager.View, IconSize, dmiIconSize, screenBounds);
                if (sprite.Icon.Appearance is { } shown) {
                    if ((shown.AppearanceFlags & AppearanceFlags.PlaneMaster) != 0)
                        planeMastersNow[PlaneMasterKey(shown.Plane)] = (sprite.Icon, position - viewOffset, uid, 0);
                    else if (!string.IsNullOrEmpty(shown.RenderSource))
                        planeMastersNow[RelayKey(shown.RenderSource, shown.Plane)] = (sprite.Icon, position - viewOffset, uid, 0);
                }
                Vector2 iconSize = sprite.Icon.DMI == null ? Vector2.Zero : sprite.Icon.DMI.IconSize / (float)IconSize;
                Vector2i repeat = screenLocation.GetRepeat(_interfaceManager.View, IconSize, dmiIconSize, screenBounds);

                // Emit the tiling as ONE sprite carrying a repeat count, not one sprite
                // per tile. A full-viewport backdrop is hundreds of tiles; giving each
                // its own metadata and sort entry made SS13's lighting backdrop cost
                // more per frame than every visible sprite on the station combined.
                _perfScreenSprites += repeat.X * repeat.Y;

                int firstSprite = _spriteContainer.Count;
                var onScreen = position - viewOffset;
                AddScreenObject(uid, sprite, position, onScreen, seeVis, mapControlId == null);
                if (mapControlId == null)
                    KeepScreenEntry(uid, sprite, onScreen, repeat, dmiIconSize);
                if (sprite.Icon.Appearance is { } turnLook && (turnLook.AppearanceFlags & AppearanceFlags.OdMapTurn) != 0) {
                    turnsWithMap |= _cameraTurned || !_viewIsWorld;
                    TurnWithMap(firstSprite, viewOffset);
                }

                RepeatSprites(firstSprite, repeat);
            }

            // While a screen object is still on its way, a plane that just lost its master, or a render target its
            // relay, keeps the last one. With nothing on its way the record follows the screen, so one the game
            // removes goes at once.
            var key = mapControlId ?? string.Empty;
            if (!_heldPlaneMasters.TryGetValue(key, out var held))
                _heldPlaneMasters[key] = held = new();
            if (pending > 0) {
                foreach (var (plane, last) in held) {
                    if (planeMastersNow.ContainsKey(plane) || last.Icon.Appearance == null || last.Age >= MaxHeldFrames)
                        continue;

                    // The old HUD's object is often deleted by now; drawn with no entity then, as a turf is
                    int tHeld = 0;
                    var heldUid = _entityManager.EntityExists(last.Uid) ? last.Uid : EntityUid.Invalid;
                    ProcessIconComponents(last.Icon, last.Offset + viewOffset, heldUid, true, ref tHeld, _spriteContainer, seeVis);
                    planeMastersNow[plane] = last with { Age = last.Age + 1 };
                }
            }

            held.Clear();
            foreach (var (plane, now) in planeMastersNow)
                held[plane] = now;

            if (mapControlId == null)
                EndKeptScreen(seeVis, pending == 0 && !turnsWithMap && _screenOverlaySystem.Kept.Count == 0);
            if (mapControlId == null)
                CountScreenLoss(planeMastersNow.Count, screenObjects, totalScreenObjects, pending, nullSpriteOrLocation,
                    invisibleObjects, wrongMapControl, seeVis);
        }
    }

    /// <summary>
    /// SHUTTLE-11: a screen object with OD_MAP_TURN (space parallax) turns about the view's centre as the world map is
    /// turned on the screen (on board a turned ship in Ship up camera; not in World up, not off a ship). Drawn the
    /// same frame as the map, so it never lags the world's turn.
    /// </summary>
    private void TurnWithMap(int firstSprite, Vector2 viewOffset) {
        var toScreen = _cameraTurned ? _viewFromWorld * _camera : _viewFromWorld;
        var angle = MathF.Atan2(toScreen.M12, toScreen.M11);
        TestProbeHook.LastMapTurn = angle * 180 / MathF.PI;
        if (MathF.Abs(angle) < 1e-5f)
            return;

        var centre = viewOffset + new Vector2(_interfaceManager.View.Width, _interfaceManager.View.Height) / 2;
        var turn = Matrix3x2.CreateTranslation(-centre) * Matrix3x2.CreateRotation(angle) * Matrix3x2.CreateTranslation(centre);
        for (var i = firstSprite; i < _spriteContainer.Count; i++) {
            var sprite = _spriteContainer[i];
            sprite.GridToView = sprite.GridToView is { } own ? own * turn : turn;
        }
    }

    // Probe and log: a main map frame that draws no plane master or no screen object with a look, after one that drew some
    // (/tg/ G14: the HUD and plane masters flashed off for one frame)
    private void CountScreenLoss(int planeMasters,
        List<(EntityUid Uid, DMISpriteComponent Sprite, ScreenLocation ScreenLocation, Vector2i IconSize)> screenObjects,
        int total, int pending, int noEntityOrLocation, int invisible, int otherMap, sbyte seeVis) {
        var shown = 0;
        foreach (var entry in screenObjects) {
            if (entry.Sprite.Icon.Appearance != null)
                shown++;
        }

        if ((shown == 0 && _lastShownScreenObjects > 0) || (planeMasters == 0 && _lastPlaneMasters > 0)) {
            TestProbeHook.FramesNoScreen++;
            TestProbeHook.LastNoScreen = $"shown {shown} (last {_lastShownScreenObjects}) planemasters {planeMasters} " +
                                         $"(last {_lastPlaneMasters}) screen {total} matched {screenObjects.Count} " +
                                         $"pending {pending} noentity {noEntityOrLocation} invisible {invisible} " +
                                         $"othermap {otherMap} seeinvisible {seeVis} tick {_gameTiming.CurTick.Value}";
            if (TestProbeHook.FramesNoScreen <= 20)
                _sawmill.Warning($"Frame with no HUD: {TestProbeHook.LastNoScreen}");
        }

        _lastShownScreenObjects = shown;
        _lastPlaneMasters = planeMasters;
    }

    // Planes whose master has a render_target, by that name
    private readonly Dictionary<string, DreamPlane> _renderTargetPlanes = new();

    internal void DrawRenderSourcesOf(DreamPlane plane, DrawingHandleWorld handle, Box2 worldAABB) {
        if (_renderTargetPlanes.Count == 0)
            return;

        foreach (var sprite in plane.Sprites) {
            if (sprite.HasRenderSource)
                DrawRenderSource(sprite.RenderSource!, handle, worldAABB);
            DrawFilterSources(sprite, handle, worldAABB);
            if (sprite.KeepTogetherGroup == null)
                continue;

            foreach (var member in sprite.KeepTogetherGroup) {
                if (member.HasRenderSource)
                    DrawRenderSource(member.RenderSource!, handle, worldAABB);
                DrawFilterSources(member, handle, worldAABB);
            }
        }

        if (plane.Master != null)
            DrawFilterSources(plane.Master, handle, worldAABB);
    }

    private void DrawFilterSources(RendererMetaData sprite, DrawingHandleWorld handle, Box2 worldAABB) {
        if (sprite.NoFilters || sprite.MainIcon?.Appearance is not { } appearance)
            return;

        foreach (var filter in appearance.Filters) {
            var source = FilterRenderSource(filter);
            if (source != null)
                DrawRenderSource(source, handle, worldAABB);
        }
    }

    private void DrawRenderSource(string name, DrawingHandleWorld handle, Box2 worldAABB) {
        if (_renderTargetPlanes.TryGetValue(name, out var source) && !source.Drawn)
            source.Draw(this, handle, worldAABB);
    }

    /// <summary>The render target a filter reads, or null</summary>
    public static string? FilterRenderSource(DreamFilter filter) {
        var source = filter switch {
            DreamFilterAlpha alpha => alpha.RenderSource,
            DreamFilterDisplace displace => displace.RenderSource,
            DreamFilterLayer layer => layer.RenderSource,
            _ => null
        };

        return string.IsNullOrEmpty(source) ? null : source;
    }

    // Render targets filled in this frame, and the render target each pooled texture held last
    private readonly HashSet<string> _filledRenderTargets = new();
    private readonly Dictionary<IRenderTexture, string> _renderTargetContent = new();
    private bool _foreignSourceThisFrame;

    /// <summary>Render targets that hold a clear image in this frame (their plane had nothing to draw)</summary>
    private readonly HashSet<string> _clearRenderTargets = new();

    internal void NoteRenderTargetClear(string name) => _clearRenderTargets.Add(name);

    /// <summary>
    /// The filter leaves the image as it is: a displace whose map is a render target that is clear in this frame
    /// (TGMC's gravity pulse plane, nearly always). It then needs no pass and no larger canvas.
    /// </summary>
    internal bool IsNoOpFilter(DreamFilter filter) {
        if (filter is DreamFilterBloom bloom)
            return !HasGlow(bloom);
        return filter is DreamFilterDisplace { RenderSource: { Length: > 0 } source } && _clearRenderTargets.Contains(source);
    }

    internal void NoteRenderTargetFilled(string name, IRenderTexture texture) {
        _filledRenderTargets.Add(name);
        if (_renderTargetContent.Count > 4096)
            _renderTargetContent.Clear();
        _renderTargetContent[texture] = name;
    }

    // Probe and log: a render_source read before its render target was drawn in this frame. The pool can give
    // the name another texture each frame, so the read can get the image of another render target (/tg/ G14).
    internal void NoteRenderSourceRead(string name) {
        if (_filledRenderTargets.Contains(name) || !RenderSourceLookup.TryGetValue(name, out var texture))
            return;

        TestProbeHook.EarlySourceReads++;
        if (_renderTargetContent.TryGetValue(texture, out var held) && held == name)
            return;

        TestProbeHook.ForeignSourceReads++;
        TestProbeHook.LastForeignSource = $"{name} read with the image of {held ?? "nothing"} tick {_gameTiming.CurTick.Value}";
        if (_foreignSourceThisFrame)
            return;

        _foreignSourceThisFrame = true;
        TestProbeHook.FramesForeignSource++;
        if (TestProbeHook.FramesForeignSource <= 20)
            _sawmill.Warning($"Render source read with another image: {TestProbeHook.LastForeignSource}");
    }

    private sealed class MapControlRenderState {
        public IRenderTexture? BaseRenderTarget;
        public readonly Dictionary<int, DreamPlane> Planes = new();
        // Frame hold, as the main map's
        public KeyBuffer DrawnKeys = new();
        public ViewKey? DrawnView;
        public TimeSpan LastFullDraw;
    }

    // The view's frame: the tiles of the eye's grid. A level on its own map is at the origin, so the frame is the
    // world and nothing below changes. A grid on another level's map (a shuttle) can be moved and turned: the view
    // then turns with it, so it stays upright (as SS14 turns the eye).
    private bool _viewIsWorld = true;
    private Matrix3x2 _viewFromWorld = Matrix3x2.Identity;
    private Matrix3x2 _worldFromView = Matrix3x2.Identity;
    private int _viewGridRank;
    private List<Entity<MapGridComponent>> _otherGrids = new();
    private readonly Dictionary<EntityUid, (Matrix3x2 ToView, int Z, int Rank)> _otherGridFrames = new();

    /// <summary>For the mouse on the default map: false when its view is not the world (the eye is on a moved grid)</summary>
    public bool MainViewIsWorld { get; private set; } = true;
    private Vector2 _mainViewShift;
    private Matrix3x2 _mainWorldFromView = Matrix3x2.Identity;

    private Vector2 ToView(Vector2 world) => _viewIsWorld ? world : Vector2.Transform(world, _viewFromWorld);

    /// <summary>The eye grid's tile at a world point. On a turned grid the point comes back a little off (3 as
    /// 2.9999998), so it is rounded first.</summary>
    private Vector2i ViewTile(EntityUid gridUid, MapGridComponent grid, Vector2 world) {
        // Atoms sit at tile centres (whole numbers): a place between tiles (a drift body) is on the nearest tile, as
        // its loc on the server
        if (_viewIsWorld)
            return _mapSystem.WorldToTile(gridUid, grid, world + new Vector2(0.5f, 0.5f));

        var local = ToView(world);
        return new Vector2i((int)MathF.Floor(local.X + 0.5f), (int)MathF.Floor(local.Y + 0.5f));
    }

    /// <summary>A point of the engine's view of the default map (ScreenToMap) as a point of the drawn view</summary>
    public Vector2 EngineToView(Vector2 enginePos) => MainViewIsWorld ? enginePos : enginePos + _mainViewShift;

    /// <summary>A point of the drawn default view as a world point</summary>
    public Vector2 ViewToWorld(Vector2 viewPos) {
        if (MainViewIsWorld)
            return viewPos;
        // Off the ship is the ground, which can be drawn smaller
        return Vector2.Transform(viewPos, ShipAt(viewPos, out _, out _, out _) ? _mainWorldFromView : _mainGroundFromView);
    }

    private Matrix3x2 _mainGroundFromView = Matrix3x2.Identity;

    /// <summary>A point of the view in the frame the sprite was placed in (its grid's tiles for another grid)</summary>
    public static Vector2 SpriteFrame(RendererMetaData sprite, Vector2 viewPos) {
        return sprite.GridToView is { } toView && Matrix3x2.Invert(toView, out var inverse)
            ? Vector2.Transform(viewPos, inverse)
            : viewPos;
    }

    /// <summary>A grid-to-view matrix (tiles) for render target pixels, whose origin is positionOffset tiles away</summary>
    public static Matrix3x2 GridPixelMatrix(Matrix3x2 gridToView, Vector2 positionOffset, int iconSize) {
        return Matrix3x2.CreateScale(1f / iconSize)
               * Matrix3x2.CreateTranslation(-positionOffset)
               * gridToView
               * Matrix3x2.CreateTranslation(positionOffset)
               * Matrix3x2.CreateScale(iconSize);
    }

    /// <summary>
    /// The grid the eye is on. The grid at the eye's place, as before; where grids overlap, the one the eye entity is
    /// on (a mob under a shuttle stays on its level).
    /// </summary>
    private bool TryGetEyeGrid(TransformComponent eyeTransform, MapCoordinates eyeCoords, out EntityUid gridUid, [NotNullWhen(true)] out MapGridComponent? grid) {
        var found = _mapSystem.TryFindGridAt(eyeCoords, out gridUid, out grid);
        if (found && eyeTransform.GridUid is { } own && own != gridUid &&_entityManager.TryGetComponent(own, out MapGridComponent? ownGrid)) {
            gridUid = own;
            grid = ownGrid;
            return true;
        }

        return found;
    }

    private void ResetViewFrame(string? mapControlId) {
        _viewIsWorld = true;
        _viewFromWorld = _worldFromView = Matrix3x2.Identity;
        _viewGridRank = 0;
        _otherGrids.Clear();
        _otherGridFrames.Clear();
        _footprintCount = 0;
        _shipAlpha = 1;
        ResetHeights();
        ResetCamera();
        if (mapControlId == null)
            MainViewIsWorld = true;
    }

    /// <param name="worldAABB">The view, its corner on whole pixels</param>
    /// <param name="exactAABB">The view at the eye's own place, where the image goes</param>
    private void SetViewFrame(EntityUid gridUid, MapId mapId, Box2 worldAABB, Box2 exactAABB, string? mapControlId, out Box2 viewAABB, out Box2 lookupBox) {
        ResetViewFrame(mapControlId);
        var world = _transformSystem.GetWorldMatrix(gridUid);
        _viewGridRank = _levelSystem.IsHosted(gridUid) ? 1 : 0;
        viewAABB = worldAABB;
        lookupBox = worldAABB;
        // Boarding or leaving a ship: the camera's turn eases (SHUTTLE-12); while it does, the host too is drawn
        // through a view frame
        var ease = mapControlId == null ? CrossingEase(gridUid, world) : 0;
        if ((!world.IsIdentity || ease != 0) && Matrix3x2.Invert(world, out var inverse)) {
            _viewIsWorld = false;
            _worldFromView = world;
            _viewFromWorld = inverse;
            // On whole pixels of the eye's grid, not of the world: a corner rounded in the world and then turned is at
            // a part of a pixel of the ship, so the ship and all on board shook against the screen.
            var exactView = Box2.CenteredAround(EyeInView(gridUid, exactAABB.Center, inverse), exactAABB.Size);
            var corner = exactView.BottomLeft;
            viewAABB = exactView.Translated(new Vector2(MathF.Round(corner.X * IconSize), MathF.Round(corner.Y * IconSize)) / IconSize - corner);
            // World up (SHUTTLE-5): the sprites are turned by the camera before they are drawn; collect all that can
            // come on the screen
            if (SetCamera(gridUid, world, inverse, exactView, exactAABB, mapControlId, ease))
                viewAABB = BoundsOf(_screenAABB, _cameraInverse);
            lookupBox = BoundsOf(viewAABB, world);
        }

        SetGroundLens(gridUid);
        if (_groundLensOn)
            lookupBox = BoundsOf(GroundBox(viewAABB), _worldFromView);

        if (mapControlId == null) {
            MainViewIsWorld = _viewIsWorld;
            _mainViewShift = DrawBox(viewAABB).BottomLeft - exactAABB.BottomLeft;
            _mainWorldFromView = _cameraTurned ? _cameraInverse * _worldFromView : _worldFromView;
            var groundFromView = _groundLensInverse * _worldFromView;
            _mainGroundFromView = _cameraTurned ? _cameraInverse * groundFromView : groundFromView;
        }

        _mapSystem.FindGridsIntersecting(mapId, lookupBox.Scale(1.2f), ref _otherGrids, approx: true, includeMap: false);
        AddLargeGrids(gridUid, mapId, lookupBox);
        for (var i = _otherGrids.Count - 1; i >= 0; i--) {
            var other = _otherGrids[i].Owner;
            if (other == gridUid || _xformQuery.GetComponent(other).MapID != mapId) {
                _otherGrids.RemoveAt(i);
                continue;
            }

            var (scale, alpha) = HeightLook(other);
            if (alpha <= 0) {
                _otherGrids.RemoveAt(i);
                continue;
            }

            _shipAlpha = MathF.Min(_shipAlpha, alpha);
            var toView = HeightToView(other, _transformSystem.GetWorldMatrix(other), scale);
            var rank = _levelSystem.IsHosted(other) ? 1 : 0;
            _otherGridFrames[other] = (toView, _levelSystem.GetZ(other), rank);
            if (rank > 0)
                AddFootprint(other, _otherGrids[i].Comp, toView, scale != 1);
        }

        if (_viewGridRank > 0 && _otherGrids.Count > 0 && _entityManager.TryGetComponent(gridUid, out MapGridComponent? eyeGrid))
            AddFootprint(gridUid, eyeGrid, Matrix3x2.Identity, _groundLensOn);
        CollectShadows(gridUid, viewAABB, mapControlId == null);
    }

    /// <summary>How often the eye's own sprite went to another pixel of the screen (test probe)</summary>
    public static long EyeShifts, EyeShiftFrames;
    private Vector2 _eyeOnScreen;

    private void NoteEyeOnScreen(Vector2 drawPos) {
        if (_cameraTurned)
            return;
        EyeShiftFrames++;
        var at = (drawPos - _probeOrigin) * IconSize;
        if ((at - _eyeOnScreen).LengthSquared() > 0.25f)
            EyeShifts++;
        _eyeOnScreen = at;
    }

    /// <summary>
    /// The middle of the view in the eye grid's tiles. The engine's eye can be a frame behind a ship that moves, and the
    /// eye's own sprite then went to the next pixel and back while it walked on board.
    /// </summary>
    private Vector2 EyeInView(EntityUid gridUid, Vector2 middle, Matrix3x2 inverse) {
        if (!ShipCuts || !_xformQuery.TryGetComponent(_currentEye, out var eyeXform) || eyeXform.ParentUid != gridUid)
            return Vector2.Transform(middle, inverse);
        var offset = middle - _eyeManager.CurrentEye.Position.Position;
        return eyeXform.LocalPosition + Vector2.TransformNormal(offset, inverse);
    }

    /// <summary>The tiles of a grid on another level's map (a shuttle), in rows, and its frame</summary>
    private sealed class GridFootprint {
        public Matrix3x2 ToView;
        public Matrix3x2 FromView;
        public readonly HashSet<Vector2i> Tiles = new();
        public readonly List<(int Y, int X0, int X1)> Rows = new();
        /// <summary>Hull tiles whose erase follows the turf's frame (ShapeFrame), not the whole tile</summary>
        public readonly List<(Vector2i Tile, AtlasTexture Frame)> Shaped = new();
        public readonly HashSet<Vector2i> ShapedTiles = new();
        public readonly Dictionary<Vector2i, int> TileTypes = new();
        public EntityUid Uid;
        /// <summary>It's up in the air: nothing on the ground reaches over it</summary>
        public bool Aloft;
        /// <summary>Counts rebuilds of the tile shape</summary>
        public int Version;
    }

    /// <summary>The main view's shuttle footprints as the mouse map was drawn (other map controls reuse _footprints)</summary>
    private sealed class MouseFootprint {
        public EntityUid Uid;
        public Matrix3x2 FromView;
        public readonly HashSet<Vector2i> Tiles = new();
        public readonly HashSet<Vector2i> ShapedTiles = new();
        public GridFootprint? Source;
        public int SourceVersion;
    }

    private readonly List<MouseFootprint> _mouseFootprints = new();
    private int _mouseFootprintCount;
    private IRenderTexture? _shipMouseMapRenderTarget;

    /// <summary>
    /// The mouse map of only the shuttle grids' world sprites, drawn when shuttles cover the host in the main view.
    /// Null when none do.
    /// </summary>
    public Texture? ShipMouseMap => _mouseFootprintCount > 0 ? _shipMouseMapRenderTarget?.Texture : null;

    private void DrawShipMouseMap(DrawingHandleWorld handle, Box2 worldAABB, Dictionary<int, DreamPlane> planes, Vector2i size) {
        _mouseFootprintCount = 0;
        if (!HasGridFootprints)
            return;

        if (_shipMouseMapRenderTarget == null || _shipMouseMapRenderTarget.Size != size) {
            _shipMouseMapRenderTarget?.Dispose();
            _shipMouseMapRenderTarget = _clyde.CreateRenderTarget(size, new(RenderTargetColorFormat.Rgba8), name: "ShipMouseMap");
        }

        handle.RenderInRenderTarget(_shipMouseMapRenderTarget, () => {
            foreach (int planeIndex in PlaneOrder(planes))
                planes[planeIndex].DrawMouseMap(handle, this, size, worldAABB, null, planeIndex, shipOnly: true);
        }, new Color());

        for (var i = 0; i < _footprintCount; i++) {
            if (_mouseFootprintCount == _mouseFootprints.Count)
                _mouseFootprints.Add(new MouseFootprint());

            var from = _footprints[i];
            var to = _mouseFootprints[_mouseFootprintCount++];
            to.Uid = from.Uid;
            to.FromView = from.FromView;
            if (to.Source == from && to.SourceVersion == from.Version)
                continue;
            to.Source = from;
            to.SourceVersion = from.Version;
            to.Tiles.Clear();
            to.Tiles.UnionWith(from.Tiles);
            to.ShapedTiles.Clear();
            to.ShapedTiles.UnionWith(from.ShapedTiles);
        }
    }

    /// <summary>
    /// The shuttle grid whose tile is under a point of the main view (as the mouse map was drawn), the point in that
    /// grid's tiles, and whether the tile is a shaped hull tile (its clear part shows the host)
    /// </summary>
    private bool ShipAt(Vector2 viewPos, out EntityUid grid, out Vector2 local, out bool shaped) {
        for (var i = 0; i < _mouseFootprintCount; i++) {
            var footprint = _mouseFootprints[i];
            local = Vector2.Transform(viewPos, footprint.FromView);
            var tile = new Vector2i((int)MathF.Floor(local.X + 0.5f), (int)MathF.Floor(local.Y + 0.5f));
            if (!footprint.Tiles.Contains(tile))
                continue;

            grid = footprint.Uid;
            shaped = footprint.ShapedTiles.Contains(tile);
            return true;
        }

        grid = EntityUid.Invalid;
        local = default;
        shaped = false;
        return false;
    }

    /// <summary>
    /// If a shuttle hides the host at a point of the main view (as EraseUnderGrids does): its tile is there, and not
    /// the clear part of a shaped hull tile. Then the ship's sprite at that mouse map pixel (null if none), its grid,
    /// and the point in its tiles.
    /// </summary>
    public bool HostHiddenAt(Vector2 viewPos, Vector2i mousePixel, out EntityUid grid, out Vector2 local, out RendererMetaData? ship) {
        ship = null;
        if (!ShipAt(viewPos, out grid, out local, out var shaped))
            return false;

        if (ShipMouseMap is { } map && mousePixel.X >= 0 && mousePixel.Y >= 0 && mousePixel.X < map.Size.X && mousePixel.Y < map.Size.Y)
            ship = MouseMapLookup.GetValueOrDefault(map.GetPixel(mousePixel.X, mousePixel.Y));
        return ship != null || !shaped;
    }

    private readonly List<GridFootprint> _footprints = new();
    private readonly Dictionary<EntityUid, (GridFootprint Footprint, Robust.Shared.Timing.GameTick Tick, int Frame)> _footprintCache = new();
    private int _footprintFrame;
    private const int FootprintRebuildFrames = 60;
    private int _footprintCount;

    /// <summary>If shuttle grids cover the host in this view: their footprints hide the host under them</summary>
    public bool HasGridFootprints => _footprintCount > 0;

    /// <summary>
    /// A host movable's sprite (or its maptext, or an image on it) whose own tile is beside a shuttle's hull and that
    /// reaches over the hull: as on one map it is drawn over the ship's lower layers, not erased with the host under
    /// the hull.
    /// </summary>
    public bool ReachesOverHull(RendererMetaData s) {
        if (_footprintCount == 0 || s.GridRank != 0 || s.IsScreen || s.EngineLight || s.BakedLayer != null || !s.Uid.IsValid())
            return false;
        // A screen object on BACKGROUND_LAYER, like /tg/'s black lighting backdrop, belongs under the map
        if (s.IsBackgroundLayer)
            return false;

        var toView = s.GridToView ?? Matrix3x2.Identity;
        if (UnderFootprint(Vector2.Transform(s.SortPosition + new Vector2(0.5f), toView)))
            return false;

        Vector2 size;
        if (s.MaptextSize is { } text)
            size = (Vector2)text / IconSize;
        else
            size = (Vector2)(s.MainIcon?.DMI?.IconSize ?? new Vector2i(IconSize, IconSize)) / IconSize;
        for (var i = 0; i <= 2; i++) {
            for (var j = 0; j <= 2; j++) {
                var point = s.Position + new Vector2(size.X * (0.05f + 0.45f * i), size.Y * (0.05f + 0.45f * j));
                if (UnderFootprint(Vector2.Transform(point, toView)))
                    return true;
            }
        }

        return false;
    }

    /// <summary>If a point of the view is on a hull tile of a shuttle footprint</summary>
    private bool UnderFootprint(Vector2 viewPoint) {
        for (var i = 0; i < _footprintCount; i++) {
            var footprint = _footprints[i];
            if (footprint.Aloft)
                continue;
            var local = Vector2.Transform(viewPoint, footprint.FromView);
            if (footprint.Tiles.Contains(new Vector2i((int)MathF.Round(local.X), (int)MathF.Round(local.Y))))
                return true;
        }

        return false;
    }

    private void AddFootprint(EntityUid uid, MapGridComponent grid, Matrix3x2 toView, bool aloft) {
        if (!Matrix3x2.Invert(toView, out var fromView))
            return;

        var footprint = GetFootprint(uid, grid);
        footprint.ToView = toView;
        footprint.FromView = fromView;
        footprint.Aloft = aloft;
        if (_footprintCount == _footprints.Count)
            _footprints.Add(footprint);
        else
            _footprints[_footprintCount] = footprint;
        _footprintCount++;
    }

    private GridFootprint GetFootprint(EntityUid uid, MapGridComponent grid) {
        // The tile shape is kept while the grid's tiles stay (a big ship has tens of thousands); made again now and
        // then for turf icons that load later
        _footprintFrame++;
        if (!_footprintCache.TryGetValue(uid, out var kept)) {
            if (_footprintCache.Count > 64)
                _footprintCache.Clear();
            kept = (new GridFootprint(), Robust.Shared.Timing.GameTick.Zero, _footprintFrame - FootprintRebuildFrames);
        }

        var footprint = kept.Footprint;
        footprint.Uid = uid;
        if (kept.Tick == grid.LastTileModifiedTick && _footprintFrame - kept.Frame < FootprintRebuildFrames && !_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.GridChildrenAll))
            return footprint;

        _footprintCache[uid] = (footprint, grid.LastTileModifiedTick, _footprintFrame);
        footprint.Version++;
        footprint.Tiles.Clear();
        footprint.Rows.Clear();
        footprint.Shaped.Clear();
        footprint.ShapedTiles.Clear();
        footprint.TileTypes.Clear();
        footprint.Uid = uid;
        var tiles = _mapSystem.GetAllTiles(uid, grid);
        while (tiles.MoveNext(out var tileRef)) {
            footprint.Tiles.Add(tileRef.Value.GridIndices);
            footprint.TileTypes[tileRef.Value.GridIndices] = tileRef.Value.Tile.TypeId;
        }

        // Only hull tiles: an open part of a tile inside the ship shows the ship's own floor (its underlay)
        foreach (var (tile, type) in footprint.TileTypes) {
            if (!OnHull(footprint.Tiles, tile) || ShapeFrame((uint)type) is not { } frame)
                continue;

            footprint.Shaped.Add((tile, frame));
            footprint.ShapedTiles.Add(tile);
        }

        foreach (var tile in footprint.Tiles) {
            if (footprint.ShapedTiles.Contains(tile) || (footprint.Tiles.Contains(tile - new Vector2i(1, 0)) && !footprint.ShapedTiles.Contains(tile - new Vector2i(1, 0))))
                continue;

            var end = tile.X;
            while (footprint.Tiles.Contains(new Vector2i(end + 1, tile.Y)) && !footprint.ShapedTiles.Contains(new Vector2i(end + 1, tile.Y)))
                end++;
            footprint.Rows.Add((tile.Y, tile.X, end));
        }

        return footprint;
    }

    private static bool OnHull(HashSet<Vector2i> tiles, Vector2i tile) {
        for (var dy = -1; dy <= 1; dy++) {
            for (var dx = -1; dx <= 1; dx++) {
                if (!tiles.Contains(tile + new Vector2i(dx, dy)))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The frame of a turf look that is all the turf draws on its tile (no underlay, no offset or transform), or null.
    /// The host under such a ship tile is erased only where the frame is drawn: a diagonal hull wall shows the host
    /// in its open corner. A frame with no clear part erases the whole tile, as a plain rect.
    /// </summary>
    private AtlasTexture? ShapeFrame(uint appearanceId) {
        var icon = _appearanceSystem.GetTurfIcon(appearanceId);
        if (icon.Appearance is not { } look || look.Underlays.Length > 0 || look.PixelOffset != Vector2i.Zero ||
            look.PixelOffset2 != Vector2i.Zero || !look.Transform.SequenceEqual(MutableAppearance.Default.Transform))
            return null;
        if (icon.DMI is not { } dmi || dmi.IconSize != new Vector2i(IconSize, IconSize))
            return null;

        return icon.CurrentFrame();
    }

    /// <summary>
    /// Makes the render target transparent under the tiles of the shuttle grids in view, so the host drawn so far does
    /// not show over a ship on a higher plane. A drawn tile (x, y) of a grid is centred on its point (x, y).
    /// </summary>
    /// <param name="shipFollows">The ship's tiles are drawn next on this target: the outer edge of the erase stays 1 px
    /// inside the hull. A turned tile drawn with nearest sampling can take a clear texel at its outer edge pixels; the
    /// host there then showed as a black line along the hull.</param>
    public void EraseUnderGrids(DrawingHandleWorld handle, Vector2i renderTargetSize, Vector2 positionOffset, bool shipFollows = false) {
        for (var i = 0; i < _footprintCount; i++) {
            var footprint = _footprints[i];
            handle.UseShader(IsUpright(footprint.ToView) ? _gridEraseInstance : _gridEraseFreeInstance);
            handle.SetTransform(ToTarget(GridPixelMatrix(footprint.ToView, positionOffset, IconSize) * CreateRenderTargetFlipMatrix(renderTargetSize, Vector2.Zero)));
            // Smooth rotations: the hull fades over a screen pixel; the host stays under that pixel, or it was black
            if ((shipFollows || SmoothRotate) && !IsUpright(footprint.ToView)) {
                var inset = shipFollows ? 1f : 1f / _drawScale;
                foreach (var tile in footprint.Tiles) {
                    if (footprint.ShapedTiles.Contains(tile))
                        continue;

                    var left = footprint.Tiles.Contains(tile + new Vector2i(-1, 0)) ? 0 : inset;
                    var right = footprint.Tiles.Contains(tile + new Vector2i(1, 0)) ? 0 : inset;
                    var bottom = footprint.Tiles.Contains(tile + new Vector2i(0, -1)) ? 0 : inset;
                    var top = footprint.Tiles.Contains(tile + new Vector2i(0, 1)) ? 0 : inset;
                    handle.DrawRect(new Box2((tile.X - 0.5f + positionOffset.X) * IconSize + left, (tile.Y - 0.5f + positionOffset.Y) * IconSize + bottom,
                        (tile.X + 0.5f + positionOffset.X) * IconSize - right, (tile.Y + 0.5f + positionOffset.Y) * IconSize - top), Color.White);
                }

                continue;
            }

            foreach (var (y, x0, x1) in footprint.Rows) {
                handle.DrawRect(new Box2((x0 - 0.5f + positionOffset.X) * IconSize, (y - 0.5f + positionOffset.Y) * IconSize,
                    (x1 + 0.5f + positionOffset.X) * IconSize, (y + 0.5f + positionOffset.Y) * IconSize), Color.White);
            }
        }

        // Same quad and sampling as the turf's own draw: the erase covers the pixels the ship then draws, no more
        for (var i = 0; i < _footprintCount; i++) {
            var footprint = _footprints[i];
            if (footprint.Shaped.Count == 0)
                continue;

            handle.UseShader(IsUpright(footprint.ToView) ? _gridEraseShapeInstance : _gridEraseShapeFreeInstance);
            handle.SetTransform(ToTarget(GridPixelMatrix(footprint.ToView, positionOffset, IconSize) * CreateRenderTargetFlipMatrix(renderTargetSize, Vector2.Zero)));
            // Smooth rotations: the faded hull side keeps the host under its last screen pixel, as the rects above
            var inset = SmoothRotate && !IsUpright(footprint.ToView) ? 1f / _drawScale : 0f;
            foreach (var (tile, frame) in footprint.Shaped) {
                if (inset == 0) {
                    handle.DrawTextureRect(frame, Box2.FromDimensions((tile.X - 0.5f + positionOffset.X) * IconSize,
                        (tile.Y - 0.5f + positionOffset.Y) * IconSize, IconSize, IconSize));
                    continue;
                }

                var left = footprint.Tiles.Contains(tile + new Vector2i(-1, 0)) ? 0 : inset;
                var right = footprint.Tiles.Contains(tile + new Vector2i(1, 0)) ? 0 : inset;
                var bottom = footprint.Tiles.Contains(tile + new Vector2i(0, -1)) ? 0 : inset;
                var top = footprint.Tiles.Contains(tile + new Vector2i(0, 1)) ? 0 : inset;
                var x = (tile.X - 0.5f + positionOffset.X) * IconSize;
                var y = (tile.Y - 0.5f + positionOffset.Y) * IconSize;
                handle.DrawTextureRectRegion(frame, new Box2(x + left, y + bottom, x + IconSize - right, y + IconSize - top),
                    null, new UIBox2(left, top, IconSize - right, IconSize - bottom));
            }
        }

        handle.UseShader(null);
    }

    /// <summary>No turn other than whole quarter turns, and at its own size (tiles then fall on whole pixels)</summary>
    private static bool IsUpright(Matrix3x2 m) => ScaleOf(m) == 1 && IsSquare(m);

    private static bool IsSquare(Matrix3x2 m) => (MathF.Abs(m.M12) < 1e-4f && MathF.Abs(m.M21) < 1e-4f) || (MathF.Abs(m.M11) < 1e-4f && MathF.Abs(m.M22) < 1e-4f);

    private void AddGridChildren(EntityUid gridUid, Box2 worldBox) {
        // Only those near the view, in the grid's frame: a big ship has far more than are seen
        var local = BoundsOf(worldBox, _transformSystem.GetInvWorldMatrix(gridUid)).Enlarged(GridChildMargin);
        var all = _configManager.GetCVar(OpenDreamShared.OpenDreamCVars.GridChildrenAll);
        // By the children's own places: the client's broadphase of a grid that came from another map missed them
        using var children = _xformQuery.GetComponent(gridUid).ChildEnumerator;
        while (children.MoveNext(out var child)) {
            if (!_spriteQuery.HasComponent(child))
                continue;
            if (all || local.Contains(_xformQuery.GetComponent(child).LocalPosition))
                EntitiesInView.Add(child);
        }
    }

    /// <summary>Tiles round the view box: sprites larger than a tile or drawn off their tile</summary>
    private const float GridChildMargin = 4;


    private static Box2 BoundsOf(Box2 box, Matrix3x2 matrix) {
        var a = Vector2.Transform(box.BottomLeft, matrix);
        var b = Vector2.Transform(box.BottomRight, matrix);
        var c = Vector2.Transform(box.TopLeft, matrix);
        var d = Vector2.Transform(box.TopRight, matrix);
        return new Box2(Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d)), Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d)));
    }

    /// <summary>Sprites added from index first are on this grid</summary>
    private void TagGrid(int first, EntityUid gridUid, Matrix3x2? toView, int rank) {
        for (var i = first; i < _spriteContainer.Count; i++) {
            var sprite = _spriteContainer[i];
            sprite.GridUid = gridUid;
            sprite.GridToView = toView;
            sprite.GridRank = rank;
        }
    }

    /// <summary>
    /// If a tile of another grid (its centre local, in its grid's frame) is seen: lines past every grid's walls, as the
    /// server's DreamMapManager.WorldSightRule.
    /// </summary>
    private bool ViewPointSeen(EntityUid grid, Vector2 local, Matrix3x2 toView, ViewAlgorithm.Tile?[,] tiles, TileRef eyeTile) {
        return RayTileSeen(grid, local);
    }

    private Box2 _otherTurfBox;

    private void CollectOtherGridTurfs(Entity<MapGridComponent> other, ViewAlgorithm.Tile?[,] tiles, TileRef eyeTile, sbyte seeVis, SightFlags sight, Box2 viewAABB) {
        var (toView, z, rank) = _otherGridFrames[other.Owner];
        if (!Matrix3x2.Invert(toView, out var fromView))
            return;

        // The grid's tiles under the view; a drawn tile (x, y) has its centre at grid point (x, y)
        var local = BoundsOf(viewAABB, fromView).Enlarged(1f).Translated(new Vector2(0.5f));
        var shown = viewAABB.Enlarged(1f);
        SetListGrid(other.Owner, z, rank);
        var tileRefs = _mapSystem.GetLocalTilesIntersecting(other.Owner, other.Comp, local);
        while (tileRefs.MoveNext(out var tileRef)) {
            var tilePos = tileRef.GridIndices;
            var viewPos = Vector2.Transform((Vector2)tilePos, toView);
            if (!shown.Contains(viewPos))
                continue;
            var hidden = (sight & SightFlags.SeeTurfs) == 0 && !ViewPointSeen(other.Owner, tilePos, toView, tiles, eyeTile);
            if (hidden && _shadeLight == 0)
                continue;
            if (_listOn && ListTileSame(tilePos, hidden))
                continue;
            var first = _spriteContainer.Count;
            var turfIcon = TurfIconToDraw(tilePos, z, (uint)tileRef.Tile.TypeId);
            if (hidden) {
                StartHidden(false);
                HiddenTurfs++;
            }

            _turfSortId = TurfSortId(tilePos.X, tilePos.Y, turfIcon.Appearance?.Layer ?? 0);
            var position = (Vector2)tilePos - new Vector2(0.5f);
            var kept = AddOtherGridTurf(turfIcon, (other.Owner, tilePos, z), new Vector3(tilePos.X, tilePos.Y, z), position, seeVis);
            if (_listOn)
                ListTileRest(tilePos, (uint)tileRef.Tile.TypeId, turfIcon, kept, position, seeVis);
            else
                AddAreaSprites(tilePos, z, position, seeVis);
            EndHidden();
            TagGrid(first, other.Owner, toView, rank);
        }
    }

    // Doesn't apply to turfs in another atom's vis_contents, BYOND always draws those
    private static bool TurfInvisible(DreamIcon turfIcon, sbyte seeVis) => turfIcon.Appearance?.Invisibility > seeVis;

    /// <summary>Only draws the client images of a turf that's hidden by see_invisible</summary>
    private void AddInvisibleTurf(DreamIcon turfIcon, Vector2 position, Vector3 turfCoords, sbyte seeVis) {
        if (_hiddenTile || !_imagesSystem.TryGetClientImages(EntityUid.Invalid, turfCoords, out _))
            return;

        var tValue = 0;
        ProcessIconComponents(turfIcon, position, EntityUid.Invalid, false, ref tValue, _spriteContainer, seeVis,
            turfCoords: turfCoords, imagesOnly: true);
    }

    // The sprites are placed in the grid's own tiles, so the ones of the last frame stay good while the grid moves
    /// <returns>Whether its sprites are in the kept list</returns>
    private bool AddOtherGridTurf(DreamIcon turfIcon, (EntityUid, Vector2i Tile, int Z) key, Vector3 turfCoords, Vector2 position, sbyte seeVis) {
        var flick = _hiddenTile ? null : _appearanceSystem.GetTurfFlick(key.Tile.X, key.Tile.Y, key.Z);
        var first = _spriteContainer.Count;
        var firstSortIndex = _sortIndex;
        var visTurfsAt = VisTurfsDrawn;
        var cacheable = false;
        _listTurf = key.Tile;
        if (TurfInvisible(turfIcon, seeVis)) {
            AddInvisibleTurf(turfIcon, position, turfCoords, seeVis);
            return false;
        }

        if (ShipCuts && flick == null && TryKeptTurf(turfIcon, key, turfCoords, position, seeVis, out cacheable)) {
            if (SpriteCacheVerify)
                VerifyKeptTurf(turfIcon, first, position, turfCoords, seeVis);
            return _keptTurfs.TryGetValue(key, out var kept) && kept.Entry != null;
        }

        var tValue = 0;
        ProcessIconComponents(turfIcon, position, EntityUid.Invalid, false, ref tValue, _spriteContainer, seeVis,
            turfCoords: _hiddenTile ? null : turfCoords, flick: flick);
        if (_hiddenTile)
            FinishHidden(_spriteContainer, first);
        if (cacheable)
            StoreKeptTurf(key, first, firstSortIndex, position, seeVis, visTurfsAt);
        return cacheable && _listOn && ListNewTurf(key, first, position, visTurfsAt);
    }

    /// <summary>For the test probe's "shipcuts": off, what other grids show is made again each frame, and turned frames
    /// each have their own texture</summary>
    public static bool ShipCuts = true;

    /// <summary>
    /// BYOND draws the area's appearance (icon, overlays) on each turf of the area, at its own plane and layer.
    /// /tg/ weather (TG-47) and base lighting of space and fullbright areas (TG-51) are overlays on areas.
    /// Only on the turf's own tile: not for a turf in vis_contents (BYOND, scenes/areaweather).
    /// </summary>
    private void AddAreaSprites(Vector2i tile, int z, Vector2 position, sbyte seeVis) {
        if (_areaSystem.GetAreaIcon(tile.X, tile.Y, z) is not { } areaIcon || areaIcon.Appearance!.Invisibility > seeVis)
            return;

        var tValue = 0;
        var first = _spriteContainer.Count;
        ProcessIconComponents(areaIcon, position, EntityUid.Invalid, false, ref tValue, _spriteContainer, seeVis);
        if (_hiddenTile)
            FinishHidden(_spriteContainer, first);
        // Clicks go to the turf: an area's sprites take none
        for (var i = first; i < _spriteContainer.Count; i++)
            _spriteContainer[i].MouseOpacity = MouseOpacity.Transparent;
        ProbeAreaSprites += _spriteContainer.Count - first;
    }

    /// <summary>Sprites of areas in the last frame (test probe)</summary>
    public static int ProbeAreaSprites;

    // Only mobs have a sight component
    private SightFlags SeeFlagFor(EntityUid entity) =>
        _mobSightQuery.HasComponent(entity) ? SightFlags.SeeMobs : SightFlags.SeeObjs;

    private void CollectOtherGridEntity(EntityUid entity, DMISpriteComponent sprite, TransformComponent transform, ViewAlgorithm.Tile?[,] tiles, TileRef eyeTile, sbyte seeVis, SightFlags sight) {
        if (transform.GridUid is not { } other || !_otherGridFrames.TryGetValue(other, out var frame))
            return;

        // Parented to its grid (IsVisible): the local place is the place in the grid's tiles
        var local = transform.LocalPosition;
        if ((sight & SeeFlagFor(entity)) == 0 && !ViewPointSeen(other, local, frame.ToView, tiles, eyeTile) &&
            !ReachesSeenOnGrid(other, sprite.Icon, local))
            return;

        var tValue = 0;
        var first = _spriteContainer.Count;
        // On whole pixels of its own grid (T73), not of the view: all of a ship turns and moves as one
        var drawPos = new Vector2(MathF.Round(local.X * IconSize), MathF.Round(local.Y * IconSize)) / IconSize;
        var flick = _appearanceSystem.GetMovableFlick(entity);
        var firstSortIndex = _sortIndex;
        var cacheable = false;
        SetListGrid(other, frame.Z, frame.Rank);
        if (!ShipCuts || flick != null || !TryKeptSprites(entity, sprite, drawPos, local, seeVis, out cacheable)) {
            if (cacheable)
                StartRecording();
            ProcessIconComponents(sprite.Icon, drawPos - new Vector2(0.5f), entity, false, ref tValue, _spriteContainer, seeVis,
                flick: flick, boundOffset: sprite.BoundOffset,
                sortPosition: local - new Vector2(0.5f), footprintRows: BoundRows(sprite.BoundSize));
            if (cacheable)
                StoreKeptSprites(entity, sprite, first, firstSortIndex, drawPos, local, seeVis);
        } else if (SpriteCacheVerify) {
            VerifyKept(entity, sprite, first, drawPos, local, seeVis);
        }

        TagGrid(first, other, frame.ToView, frame.Rank);
    }

    /// <summary><see cref="ReachesSeen"/> on another grid</summary>
    private bool ReachesSeenOnGrid(EntityUid grid, DreamIcon icon, Vector2 local) {
        if (_shadeLight == 0 || !_raySightReady || !_rayGridIndex.TryGetValue(grid, out var index))
            return false;
        Box2? box = null;
        icon.GetWorldAABB(local, ref box);
        if (box is not { } b)
            return false;
        var (left, bottom, right, top) = TilesUnder(b);
        for (var x = left; x <= right; x++) {
            for (var y = bottom; y <= top; y++) {
                if (!_raySight.IsOpaque(index, x, y) && RaySeen(index, x, y))
                    return true;
            }
        }

        return false;
    }

    // A glide's end is local to the parent (the level's grid). On a ship's level the grid is turned and moved on its
    // map: taken as a map place, the eye was off every grid for the whole glide and the frame was drawn black
    // (SHUTTLE-22: "flash black" at each step on board).
    private MapCoordinates GetLogicalMapCoordinates(EntityUid uid, TransformComponent transform) {
        var coords = _transformSystem.GetMapCoordinates(uid, transform);
        return _atomGlideSystem.TryGetLogicalPosition(uid, transform, out var logicalPosition)
            ? new MapCoordinates(LocalToWorld(transform, logicalPosition), coords.MapId)
            : coords;
    }

    private Vector2 GetLogicalWorldPosition(EntityUid uid, TransformComponent transform) {
        return _atomGlideSystem.TryGetLogicalPosition(uid, transform, out var logicalPosition)
            ? LocalToWorld(transform, logicalPosition)
            : _transformSystem.GetWorldPosition(transform);
    }

    private Vector2 LocalToWorld(TransformComponent transform, Vector2 local) {
        return transform.ParentUid.IsValid() ? Vector2.Transform(local, _transformSystem.GetWorldMatrix(transform.ParentUid)) : local;
    }

    private RendererMetaData RentRendererMetaData() {
        RendererMetaData result;
        if (_rendererMetaDataRental.Count == 0)
            result = new RendererMetaData();
        else {
            result = _rendererMetaDataRental.Pop();
            result.Reset();
        }

        _rendererMetaDataToReturn.Push(result);
        return result;
    }

    /// <summary>
    /// Collect all of an icon's keep-together group and render them into one texture.
    /// </summary>
    /// <summary>
    /// The pixel rect a keep-together group's texture must cover, relative to the main icon's position.
    /// BYOND sizes the group to fit every member, so overlays far outside the main icon (e.g. a tiled parallax
    /// layer) still draw. Members are only kept where they can reach the render target, unless the group is
    /// scaled or rotated: that pivots on the texture's centre, so the rect has to stay centred on the main icon.
    /// </summary>
    private (Vector2 Min, Vector2i Size) GetKeepTogetherBounds(RendererMetaData iconMetaData, Vector2i renderTargetSize, Vector2 positionOffset,
        out Vector2 contentMin, out Vector2 contentMax, bool clampToTarget = true) {
        // Room for filters and transforms on members that the rects below don't account for
        // Nested groups are usually single items without any of those, and displacement filters double the size again
        var margin = iconMetaData.IsNestedGroup && !iconMetaData.KeepTogetherGroup!.Exists(ChangesLook) ? 2f : 128f;
        const int maxSize = 8192;

        static int RoundUp(int value) => (value + 127) / 128 * 128;
        Vector2 IconSizeOf(RendererMetaData item) =>
            item.HasRenderSource && item != iconMetaData && RenderSourceLookup.TryGetValue(item.RenderSource!, out var source)
                ? source.Size / TexelScaleOf(source.Texture)
                : item.MainIcon?.DMI?.IconSize ?? new Vector2i(IconSize, IconSize);

        var mainSize = IconSizeOf(iconMetaData);
        var min = Vector2.Zero;
        var max = mainSize;
        foreach (var item in iconMetaData.KeepTogetherGroup!) {
            var itemMin = (item.Position - iconMetaData.Position) * IconSize;
            min = Vector2.Min(min, itemMin);
            max = Vector2.Max(max, itemMin + IconSizeOf(item));
        }

        contentMin = min;
        contentMax = max;
        min -= new Vector2(margin);
        max += new Vector2(margin);

        // Filters put their masks on the centre of the texture (an alpha mask from a render target, TGMC's mugshot
        // and hologram scanline), and a transform pivots there: the main icon must be at the centre. So does a
        // grid's turn.
        if (IsScalingOrRotating(iconMetaData.TransformToApply) || iconMetaData.GridToView != null ||
            iconMetaData.MainIcon?.Appearance?.Filters.Length > 0) {
            var center = mainSize / 2;
            var extent = Vector2.Max(center - min, max - center);
            // Round the half size, so the rounding does not move the centre
            var half = new Vector2(Math.Min(RoundUp((int)MathF.Ceiling(extent.X * 2)), maxSize) / 2f,
                Math.Min(RoundUp((int)MathF.Ceiling(extent.Y * 2)), maxSize) / 2f);
            return (center - half, new Vector2i((int)(half.X * 2), (int)(half.Y * 2)));
        } else if (clampToTarget) {
            // The group is drawn moved by its transform's translation: keep the part that is on the screen there.
            // Without it, TGMC's parallax in shuttle transit (layers moved 480 px by transform) kept only the
            // part that was on the screen before the move, and the space showed no stars.
            var translation = new Vector2(iconMetaData.TransformToApply.M31, iconMetaData.TransformToApply.M32);
            var origin = (iconMetaData.Position + positionOffset) * IconSize + translation;
            min = Vector2.Max(min, -origin - new Vector2(margin));
            max = Vector2.Min(max, renderTargetSize - origin + new Vector2(margin));        }

        // Rounded up so a moving group keeps reusing the same pooled render targets
        min = new Vector2(MathF.Floor(min.X), MathF.Floor(min.Y));
        var size = new Vector2i(
            Math.Clamp(RoundUp((int)MathF.Ceiling(max.X - min.X)), 1, maxSize),
            Math.Clamp(RoundUp((int)MathF.Ceiling(max.Y - min.Y)), 1, maxSize));
        return (min, size);
    }

    /// <summary>Whether the sprite needs more than drawing its icon at its position</summary>
    private static bool ChangesLook(RendererMetaData sprite) =>
        sprite.MainIcon?.Appearance?.Filters.Length > 0 || !sprite.TransformToApply.IsIdentity ||
        sprite.ColorToApply != Color.White || sprite.AlphaToApply != 1f ||
        !sprite.ColorMatrixToApply.Equals(ColorMatrix.Identity) ||
        sprite.BlendMode is not (BlendMode.Default or BlendMode.Overlay);

    /// <summary>
    /// Moves the members of nested groups to the nested group's main icon, which then draws them as one texture.
    /// Nested groups that don't change how their members look are left in the outer group.
    /// </summary>
    private static void SplitNestedGroups(List<RendererMetaData> items, RendererMetaData main) {
        static RendererMetaData? FindGroup(List<RendererMetaData> items, int nestedIn) {
            while (nestedIn != 0) {
                var id = nestedIn;
                var group = items.Find(item => item.IsNestedGroup && item.TieBreaker == id);
                if (group == null || ChangesLook(group))
                    return group;
                nestedIn = group.NestedIn;
            }

            return null;
        }

        var nested = false;
        foreach (var item in items) {
            nested |= item.NestedIn != 0;
            if (item.IsNestedGroup) {
                RendererMetaData.ReturnGroup(item.KeepTogetherGroup);
                item.KeepTogetherGroup = null;
            }
        }

        if (!nested)
            return;

        var own = RendererMetaData.RentGroup();
        foreach (var item in items) {
            if (item != main && FindGroup(items, item.NestedIn) is { } group)
                (group.KeepTogetherGroup ??= RendererMetaData.RentGroup()).Add(item);
            else
                own.Add(item);
        }

        items.Clear();
        items.AddRange(own);
        RendererMetaData.ReturnGroup(own);
    }

    /// <summary>
    /// Bounds of what a group draws, in pixels from the main icon's corner. For BYOND's right-click menu an empty main
    /// icon counts as a point in its corner, and members with filters count as their whole icon.
    /// </summary>
    private Box2 GroupDrawnPart(RendererMetaData main, List<RendererMetaData> members) {
        var all = new Box2();
        if (main.MainIcon is { DMI: { } mainDmi } mainIcon)
            all = mainIcon.DrawnPart(mainDmi.IconSize) ?? all;
        foreach (var item in members) {
            if (item == main)
                continue;

            Box2 part;
            Vector2 size = item.MainIcon?.DMI?.IconSize ?? new Vector2i(IconSize, IconSize);
            if (item.HasRenderSource) {
                if (!RenderSourceLookup.TryGetValue(item.RenderSource!, out var source))
                    continue;
                size = source.Size / TexelScaleOf(source.Texture);
                part = Box2.FromDimensions(Vector2.Zero, size);
            } else if (item.Maptext == null && item.MainIcon?.DrawnPart(size) is { } drawn) {
                part = item.MainIcon.Appearance?.Filters.Length > 0 ? Box2.FromDimensions(Vector2.Zero, size) : drawn;
            } else {
                continue;
            }

            if (!item.TransformToApply.IsIdentity)
                part = item.TransformToApply.TransformBox(part.Translated(-size / 2)).Translated(size / 2);

            part = part.Translated((item.Position - main.Position) * IconSize);
            all = all.Union(part);
        }

        return all;
    }

    /// <summary>
    /// Where the right-click menu lists a group, in pixels from the main icon's corner. Like in BYOND that's everything
    /// it draws, plus the main icon's whole tile if the group has no transform.
    /// </summary>
    private Box2 MenuPart(RendererMetaData main, Box2 drawnPart) {
        if (!main.TransformToApply.IsIdentity)
            return drawnPart;
        return drawnPart.Union(Box2.FromDimensions(Vector2.Zero, main.MainIcon?.DMI?.IconSize ?? new Vector2i(IconSize, IconSize)));
    }

    private Texture ProcessKeepTogether(DrawingHandleWorld handle, RendererMetaData iconMetaData, Vector2i size, Vector2 ktOffset, out Box2 drawnPart) {
        var ktStart = System.Diagnostics.Stopwatch.GetTimestamp();
        var ktItems = RendererMetaData.RentGroup();
        ktItems.Add(iconMetaData);
        var group = iconMetaData.KeepTogetherGroup!;
        ktItems.AddRange(group);
        group.Clear();
        ktItems.Sort();
        KeepTogetherGroups++;
        KeepTogetherMembers += ktItems.Count;

        // The members are as when the group was last drawn: its texture is used again
        var cache = GetGroupTexture(iconMetaData, ktItems);
        if (cache is { Same: true, Target: { } kept } && kept.Size == size && cache.Offset == ktOffset &&
            cache.Epoch == _redrawEpoch) {
            RendererMetaData.ReturnGroup(ktItems);
            KtPrepTicks += System.Diagnostics.Stopwatch.GetTimestamp() - ktStart;
            drawnPart = cache.DrawnPart;
            return kept.Texture;
        }

        drawnPart = GroupDrawnPart(iconMetaData, ktItems);
        if (!iconMetaData.IsNestedGroup)
            SplitNestedGroups(ktItems, iconMetaData);
        KtPrepTicks += System.Diagnostics.Stopwatch.GetTimestamp() - ktStart;

        //store the parent's transform, color, blend, and alpha - then clear them for drawing to the render target
        Matrix3x2 ktParentTransform = iconMetaData.TransformToApply;
        Matrix3x2? ktParentGrid = iconMetaData.GridToView;
        iconMetaData.GridToView = null;
        Color ktParentColor = iconMetaData.ColorToApply;
        float ktParentAlpha = iconMetaData.AlphaToApply;
        BlendMode ktParentBlendMode = iconMetaData.BlendMode;

        iconMetaData.TransformToApply = Matrix3x2.Identity;
        iconMetaData.ColorToApply = Color.White;
        iconMetaData.AlphaToApply = 1f;
        iconMetaData.BlendMode = BlendMode.Default;

        IRenderTexture ktTexture = _renderTargetPool.Rent(size);

        // Clear to the premultiplied identity, NOT Color.Transparent - that is white
        // with zero alpha, and this target is composited as a premultiplied source,
        // where the (One, 1-SrcAlpha) blend adds a texel's color regardless of its
        // alpha. White-alpha-0 padding would then wash out everything behind the
        // group's full render-target quad.
        // The group's filters are applied to the group texture later, so not to the main icon in it (an outline
        // was drawn twice: around the group and again around the main icon).
        iconMetaData.NoFilters = true;
        _keepTogetherDepth++;
        PerfKeepTogether++;
        KeepTogetherDraws++;
        GpuTag("kt");
        var drawScale = BeginNative();
        _ktHandle = handle;
        _ktTarget = ktTexture;
        _ktMain = iconMetaData;
        _ktItems = ktItems;
        _ktOffset = ktOffset;
        handle.RenderInRenderTarget(ktTexture, _ktAction ??= DrawKeepTogetherItems, Color.Black.WithAlpha(0));
        _drawScale = drawScale;
        RendererMetaData.ReturnGroup(ktItems);
        _keepTogetherDepth--;
        iconMetaData.NoFilters = false;

        GpuTag(null);

        //now restore the original color, alpha, blend, and transform so they can be applied to the render target as a whole
        iconMetaData.TransformToApply = ktParentTransform;
        iconMetaData.ColorToApply = ktParentColor;
        iconMetaData.AlphaToApply = ktParentAlpha;
        iconMetaData.BlendMode = ktParentBlendMode;
        iconMetaData.GridToView = ktParentGrid;

        if (cache != null) {
            // A new target each time: the old one can still be read in this frame (mouse map, another view)
            if (cache.Target != null)
                _renderTargetPool.ReturnAtEndOfFrame(cache.Target);
            if (cache.Filtered != null)
                _renderTargetPool.ReturnAtEndOfFrame(cache.Filtered);
            cache.Filtered = null;
            cache.Target = ktTexture;
            cache.Offset = ktOffset;
            cache.DrawnPart = drawnPart;
            cache.Epoch = _redrawEpoch;
            cache.Same = true; // Its keys are those of this texture now
        } else {
            _renderTargetPool.ReturnAtEndOfFrame(ktTexture);
        }

        return ktTexture.Texture;
    }

    public static Matrix3x2 CreateRenderTargetFlipMatrix(Vector2i renderTargetSize, Vector2 renderPosition) =>
        DrawMatrix.Flip(renderTargetSize, renderPosition);

    public static Matrix3x2 CalculateDrawingMatrix(Matrix3x2 transform, Vector2 pixelPosition, Vector2i frameSize,
        Vector2i renderTargetSize, Vector2? pivot = null, Matrix3x2? grid = null) =>
        DrawMatrix.Calculate(transform, pixelPosition, frameSize, renderTargetSize, pivot, grid);
}

#region Render Toggle Commands
public sealed class ToggleScreenOverlayCommand : IConsoleCommand {
    // ReSharper disable once StringLiteralTypo
    public string Command => "togglescreenoverlay";
    public string Description => "Toggle rendering of screen objects";
    public string Help => "";

    public void Execute(IConsoleShell shell, string argStr, string[] args) {
        if (args.Length != 0) {
            shell.WriteError("This command does not take any arguments!");
            return;
        }

        IOverlayManager overlayManager = IoCManager.Resolve<IOverlayManager>();
        if (overlayManager.TryGetOverlay(typeof(DreamViewOverlay), out var overlay) &&
            overlay is DreamViewOverlay screenOverlay) {
            screenOverlay.ScreenOverlayEnabled = !screenOverlay.ScreenOverlayEnabled;
        }
    }
}

public sealed class ToggleMouseOverlayCommand : IConsoleCommand {
    // ReSharper disable once StringLiteralTypo
    public string Command => "togglemouseoverlay";
    public string Description => "Toggle rendering of mouse click area for screen objects";
    public string Help => "";

    public void Execute(IConsoleShell shell, string argStr, string[] args) {
        if (args.Length != 0) {
            shell.WriteError("This command does not take any arguments!");
            return;
        }

        IOverlayManager overlayManager = IoCManager.Resolve<IOverlayManager>();
        if (overlayManager.TryGetOverlay(typeof(DreamViewOverlay), out var overlay) &&
            overlay is DreamViewOverlay screenOverlay) {
            screenOverlay.MouseMapRenderEnabled = !screenOverlay.MouseMapRenderEnabled;
        }
    }
}
#endregion
