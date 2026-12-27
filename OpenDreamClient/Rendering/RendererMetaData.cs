using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using OpenDreamClient.Rendering.Particles;

namespace OpenDreamClient.Rendering;

internal sealed class RendererMetaData : IComparable<RendererMetaData> {
    public DreamIcon? MainIcon;
    public Vector2 Position;
    public Vector2 SortPosition;
    /// <summary>Rows the atom's bounds cover, from SortPosition to the north. Side-map sort uses it.</summary>
    public int FootprintRows = 1;
    /// <summary>SIDE_MAP: the atom's pixel_y in tiles. BYOND sorts by it as a place; pixel_z is not (scenes/sideoverlap).</summary>
    public float SortPixelY;
    /// <summary>DreamViewOverlay.PlaceSpanningSprites, this frame: where it is drawn (tiles), its index in the sprite list, a query mark</summary>
    public Box2 PlaceBox;
    public int PlaceIndex, PlaceStamp, PlaceMark;
    public MapFormat MapFormat;
    public int Plane; //true plane value may be different from appearance plane value, due to special flags
    public float Layer; //ditto for layer
    public float AppearanceLayer;
    public EntityUid Uid;
    public int NetId; //server entity id, which follows the creation order of atoms
    public EntityUid ClickUid; //the UID of the object clicks on this should be passed to (ie, for overlays)
    public bool IsScreen;
    public int TieBreaker; //Used for biasing render order (ie, for overlays)
    public int SortIndex; //Preserves BYOND-visible insertion order when all other ordering matches
    /// <summary>PERF-16 kept sort: the kept sprite this one is a copy of (or was kept as), this frame</summary>
    public RendererMetaData? KeptFrom;
    /// <summary>PERF-16 kept sort, on a kept sprite: its copy's place in the last sorted list, and that sort's stamp</summary>
    public int LastRank;
    public uint RankStamp;
    public Color ColorToApply;
    public ColorMatrix ColorMatrixToApply;
    public float AlphaToApply;
    public Matrix3x2 TransformToApply;
    /// <summary>When the current short turn animation ends (DreamIcon.ShortTurnEnd)</summary>
    public TimeSpan ShortTurnEnd;
    public string? RenderSource;
    public string? RenderTarget;
    public List<RendererMetaData>? KeepTogetherGroup;
    /// <summary>Whether this is the main icon of a KEEP_TOGETHER group inside another one</summary>
    public bool IsNestedGroup;
    /// <summary>The TieBreaker of the nested group's main icon, or 0 for the outer group's own members</summary>
    public int NestedIn;
    public AppearanceFlags AppearanceFlags;
    public BlendMode BlendMode;
    public MouseOpacity MouseOpacity;

    /// <summary>State set while drawing. This is all that drawing may modify on a sprite in the kept list.</summary>
    public struct DrawRecord {
        public Texture? TextureOverride, RenderedTexture;
        public bool TextureOverridePremultiplied, FrameIsShared, Culled, KeepTogetherDrawn;
        public float TexelScale;
        public Vector2 KeepTogetherPixelOffset;
        public Box2 KeepTogetherContent, KeepTogetherMenu;
    }

    public DrawRecord Drawn = new() { TexelScale = 1 };

    /// <summary>For kept list sprites: whether DrawStill can handle this one, and its sRGB-encoded color</summary>
    public DreamViewOverlay.StillKind Still;
    public Color StillColor;

    /// <summary>In the map's kept list (DreamViewOverlay.KeptList), or removed from it but not recycled yet</summary>
    public bool InList, Gone;
    /// <summary>What it showed in the last hold check, for the ones in the list</summary>
    internal DreamViewOverlay.ListMark HoldMark;

    public Texture? TextureOverride { get => Drawn.TextureOverride; set => Drawn.TextureOverride = value; }
    // The texture this sprite drew this frame. The mouse map uses it. Not on MainIcon: a maptext sprite shares the
    // icon of its atom, and its text texture made the atom clickable only on the letters.
    public Texture? RenderedTexture { get => Drawn.RenderedTexture; set => Drawn.RenderedTexture = value; }
    /// <summary>A baked turf chunk image this sprite draws (DreamViewOverlay.ChunkBake), and its version</summary>
    public DreamViewOverlay.BakedLayer? BakedLayer;
    public int BakeVersion;
    public bool TextureOverridePremultiplied { get => Drawn.TextureOverridePremultiplied; set => Drawn.TextureOverridePremultiplied = value; }
    /// <summary>Texels of TextureOverride for each map pixel: more than 1 for a plane image (smooth rotations, MISC-50)</summary>
    public float TexelScale { get => Drawn.TexelScale; set => Drawn.TexelScale = value; }
    /// <summary>The texture of this frame does not change while it is in use: an icon frame or a shared colour frame</summary>
    public bool FrameIsShared { get => Drawn.FrameIsShared; set => Drawn.FrameIsShared = value; }
    /// The main icon drawn into its own keep-together group: its filters apply to the whole group, not to it.
    public bool NoFilters;
    /// BACKGROUND_LAYER content: renders behind everything on its plane and, like
    /// TOPDOWN content, takes no part in the SIDE_MAP row sort.
    public bool IsBackgroundLayer;
    /// <summary>PERF-11: not an atom, the engine's light (DreamViewOverlay.DrawEngineLight)</summary>
    public bool EngineLight;
    /// <summary>Hidden in this frame's picture by opaque sprites drawn over it: not drawn (DreamViewOverlay.Cover)</summary>
    public bool Culled { get => Drawn.Culled; set => Drawn.Culled = value; }
    /// BYOND's TOPDOWN_LAYER: in SIDE_MAP, layers from here up are drawn as in TOPDOWN
    public const float TopdownLayer = 10000;

    /// How many times this sprite tiles, for a stretched "a to b" screen_loc.
    /// The tiles are one sprite with a repeat count rather than N separate sprites:
    /// a full-viewport backdrop is hundreds of tiles, and giving each its own
    /// metadata and sort entry made SS13's lighting backdrop cost more per frame
    /// than the entire visible station.
    public int RepeatX = 1;
    public int RepeatY = 1;

    /// Pixels by which a keep-together group's texture is shifted to centre it in its
    /// oversized buffer. The mouse map has to apply the same shift, or a KT mob's
    /// clickable area sits several tiles from where the mob is drawn.
    public Vector2 KeepTogetherPixelOffset { get => Drawn.KeepTogetherPixelOffset; set => Drawn.KeepTogetherPixelOffset = value; }

    /// <summary>The texture is a keep-together group: it turns about the main icon, not about its own centre</summary>
    public bool KeepTogetherDrawn { get => Drawn.KeepTogetherDrawn; set => Drawn.KeepTogetherDrawn = value; }

    /// <summary>The part of the keep-together texture that holds the group, without the empty margin (texture pixels)</summary>
    public Box2 KeepTogetherContent { get => Drawn.KeepTogetherContent; set => Drawn.KeepTogetherContent = value; }

    /// <summary>The part of the keep-together texture where the right-click menu lists the atom, in texture pixels</summary>
    public Box2 KeepTogetherMenu { get => Drawn.KeepTogetherMenu; set => Drawn.KeepTogetherMenu = value; }
    public string? Maptext;
    public Vector2i? MaptextSize;
    public ParticleSystem? Particles;
    public ClientAppearanceSystem.Flick? Flick;

    /// <summary>
    /// For a sprite on a grid that is not the eye's: the place is in that grid's own tiles, and this moves it into
    /// the view's tiles (turn and move). Null for the eye's grid and screen objects.
    /// </summary>
    public Matrix3x2? GridToView;
    /// <summary>The grid the sprite is on (turf sprites too), invalid for screen objects</summary>
    public EntityUid GridUid;
    /// <summary>Order of grids within a plane: a grid on another level's map draws over that level</summary>
    public int GridRank;

    public bool IsPlaneMaster => (AppearanceFlags & AppearanceFlags.PlaneMaster) != 0;
    public bool HasRenderSource => !string.IsNullOrEmpty(RenderSource);
    public bool ShouldPassMouse => HasRenderSource && (AppearanceFlags & AppearanceFlags.PassMouse) != 0;

    public RendererMetaData() {
        Reset();
    }

    // Keep-together member lists are lent, not made each frame (TG-17: 3 lists a /tg/ human a frame fed the GC)
    private static readonly Stack<List<RendererMetaData>> GroupPool = new();

    /// <summary>Keep-together member lists made since start (test probe)</summary>
    public static long GroupListsMade;

    public static List<RendererMetaData> RentGroup() {
        if (GroupPool.Count > 0)
            return GroupPool.Pop();

        GroupListsMade++;
        return new List<RendererMetaData>();
    }

    /// <summary>Gives a list back; the caller must hold no other reference to it</summary>
    public static void ReturnGroup(List<RendererMetaData>? list) {
        if (list == null)
            return;

        list.Clear();
        GroupPool.Push(list);
    }

    public void ClearDrawn() => Drawn = new() { TexelScale = 1 };

    public void Reset() {
        MainIcon = null;
        ClearDrawn();
        Still = DreamViewOverlay.StillKind.Unknown;
        InList = false;
        Gone = false;
        Position = Vector2.Zero;
        SortPosition = Vector2.Zero;
        FootprintRows = 1;
        SortPixelY = 0;
        PlaceStamp = 0;
        PlaceMark = 0;
        MapFormat = MapFormat.TopDown;
        Plane = 0;
        Layer = 0;
        AppearanceLayer = 0;
        Uid = EntityUid.Invalid;
        NetId = 0;
        ClickUid = EntityUid.Invalid;
        IsScreen = false;
        TieBreaker = 0;
        SortIndex = 0;
        KeptFrom = null;
        ColorToApply = Color.White;
        ColorMatrixToApply = ColorMatrix.Identity;
        AlphaToApply = 1.0f;
        TransformToApply = Matrix3x2.Identity;
        ShortTurnEnd = TimeSpan.Zero;
        RenderSource = "";
        RenderTarget = "";
        ReturnGroup(KeepTogetherGroup);
        KeepTogetherGroup = null; //don't actually need to allocate this 90% of the time
        IsNestedGroup = false;
        NestedIn = 0;
        AppearanceFlags = AppearanceFlags.None;
        BlendMode = BlendMode.Default;
        MouseOpacity = MouseOpacity.Transparent;
        BakedLayer = null;
        BakeVersion = 0;
        NoFilters = false;
        IsBackgroundLayer = false;
        EngineLight = false;
        RepeatX = 1;
        RepeatY = 1;
        Maptext = null;
        MaptextSize = null;
        Particles = null;
        GridToView = null;
        GridUid = EntityUid.Invalid;
        GridRank = 0;
        Flick = null;
    }

    /// <summary>
    /// The fields of another sprite, moved by <paramref name="move"/> and <paramref name="sortMove"/> (PERF-16 sprite
    /// cache). The keep-together group is not copied: the caller makes its own.
    /// </summary>
    public void CopyFrom(RendererMetaData o, Vector2 move, Vector2 sortMove, int sortIndex) {
        MainIcon = o.MainIcon;
        Drawn = o.Drawn;
        Still = DreamViewOverlay.StillKind.Unknown;
        Culled = false;
        Position = o.Position + move;
        SortPosition = o.SortPosition + sortMove;
        FootprintRows = o.FootprintRows;
        SortPixelY = o.SortPixelY;
        PlaceBox = o.PlaceBox;
        PlaceIndex = o.PlaceIndex;
        PlaceStamp = o.PlaceStamp;
        PlaceMark = o.PlaceMark;
        MapFormat = o.MapFormat;
        Plane = o.Plane;
        Layer = o.Layer;
        AppearanceLayer = o.AppearanceLayer;
        Uid = o.Uid;
        NetId = o.NetId;
        ClickUid = o.ClickUid;
        IsScreen = o.IsScreen;
        TieBreaker = o.TieBreaker;
        SortIndex = sortIndex;
        KeptFrom = null;
        ColorToApply = o.ColorToApply;
        ColorMatrixToApply = o.ColorMatrixToApply;
        AlphaToApply = o.AlphaToApply;
        TransformToApply = o.TransformToApply;
        ShortTurnEnd = o.ShortTurnEnd;
        RenderSource = o.RenderSource;
        RenderTarget = o.RenderTarget;
        AppearanceFlags = o.AppearanceFlags;
        IsNestedGroup = o.IsNestedGroup;
        NestedIn = o.NestedIn;
        BlendMode = o.BlendMode;
        MouseOpacity = o.MouseOpacity;
        BakedLayer = o.BakedLayer;
        BakeVersion = o.BakeVersion;
        NoFilters = o.NoFilters;
        IsBackgroundLayer = o.IsBackgroundLayer;
        EngineLight = o.EngineLight;
        RepeatX = o.RepeatX;
        RepeatY = o.RepeatY;
        Maptext = o.Maptext;
        MaptextSize = o.MaptextSize;
        Particles = o.Particles;
        Flick = o.Flick;
        GridToView = o.GridToView;
        GridUid = o.GridUid;
        GridRank = o.GridRank;
    }

    public Texture? GetTexture(DreamViewOverlay viewOverlay, DrawingHandleWorld handle) {
        if (MainIcon == null)
            return null;

        FrameIsShared = false;
        var texture = MainIcon.GetTexture(viewOverlay, handle, this, TextureOverride, Flick);
        RenderedTexture = texture;
        if (Maptext == null) // Debug windows show the icon, not its text
            MainIcon.LastRenderedTexture = texture;
        return texture;
    }

    public int CompareTo(RendererMetaData? other) {
        if (other == null)
            return 1;

        //Render target and source ordering is done first.
        //Anything with a render target goes first
        int val = (!string.IsNullOrEmpty(RenderTarget)).CompareTo(!string.IsNullOrEmpty(other.RenderTarget));
        if (val != 0) {
            return -val;
        }

        //Anything with a render source which points to a render target must come *after* that render_target
        if (HasRenderSource && RenderSource == other.RenderTarget) {
            return 1;
        }

        //We now return to your regularly scheduled sprite render order

        //Plane
        val =  Plane.CompareTo(other.Plane);
        if (val != 0) {
            return val;
        }

        //Plane master objects go first for any given plane
        val = IsPlaneMaster.CompareTo(other.IsPlaneMaster);
        if (val != 0) {
            return -val; //sign flip because we want 1 < -1
        }

        //sub-plane (ie, HUD vs not HUD)
        val = IsScreen.CompareTo(other.IsScreen);
        if (val != 0) {
            return val;
        }

        val = GridRank.CompareTo(other.GridRank);
        if (val != 0) {
            return val;
        }

        if (MapFormat == MapFormat.TopDown || IsScreen) {
            val = Layer.CompareTo(other.Layer);
            if (val != 0) {
                return val;
            }
        } else {
            // Side-map draws in tile rows from north to south; southern rows are in
            // front. Rows come from the sprite's visual position, floored to whole
            // tiles, so a glide keeps the mover in its departure row until it has
            // visually arrived. Within a row, layer decides - and X never does: BYOND
            // doesn't depth-sort horizontally, and doing so drew a departed tile's
            // floor content over westward-gliding mobs.
            // BACKGROUND_LAYER content is exempt from the row sort. It is screen
            // content pinned to the view, so its position is fractional while the
            // camera glides and its row flips as the view scrolls. Sorting it into
            // rows let SS13's black lighting backdrop land a row south of a turf,
            // where southern-rows-in-front drew it OVER that turf's lighting - the
            // top half of every turf blacking out at each tile transition.
            // TOPDOWN_LAYER and up: drawn as in TOPDOWN, no rows (TGMC's floors), over all lower layers of the plane
            // (BYOND 516, scene topdownmix). Rows for a pair with one of them gave no single order: T33, TGMC's
            // landing lights (2.75) on the floor plane showed on some floors and not on others while walking.
            if (IsBackgroundLayer || other.IsBackgroundLayer || Layer >= TopdownLayer || other.Layer >= TopdownLayer) {
                val = Layer.CompareTo(other.Layer);
                if (val != 0) {
                    return val;
                }
            } else {
                val = other.SortRow.CompareTo(SortRow);
                if (val != 0) {
                    return val;
                }

                val = Layer.CompareTo(other.Layer);
                if (val != 0) {
                    return val;
                }
            }
        }

        return CompareTie(other);
    }

    //Finally, tie-breaker - in BYOND, this is order of creation of the sprites
    //for us, we use the server's entity id, with a tie-breaker (for underlays/overlays).
    //The client makes its entities in the order the state arrives, which is not creation order.
    private int CompareTie(RendererMetaData other) {
        int val = NetId.CompareTo(other.NetId);
        if (val != 0) {
            return val;
        }

        val = Uid.CompareTo(other.Uid);
        if (val != 0) {
            return val;
        }

        // Float layers (FLOAT_LAYER and below) are in layer order in the tie-breaker already
        // (DreamViewOverlay.InFloatLayerOrder). A float step here made the order depend on which pair was compared:
        // -1 skipped it and fell to the tie-breaker, and a sort with such a compare could hide gloves under the body.
        val = TieBreaker.CompareTo(other.TieBreaker);
        if (val != 0) {
            return val;
        }

        // Two ships over each other can have sprites that are the same up to here
        val = GridUid.CompareTo(other.GridUid);
        if (val != 0) {
            return val;
        }

        return SortIndex.CompareTo(other.SortIndex);
    }

    /// <summary>
    /// Side-map row. Bounds of more rows sort in their north row: "the layer var only matters when icons overlap
    /// each other in the physical space" (BYOND reference), and TGMC's tram floor tiles (2.58) draw over the one
    /// tram subfloor (2.57) whose bounds cover them all. A pairwise overlap test is not a total order.
    /// pixel_y counts to the nearest row: an item at pixel_y -6 sorts with the mob on its tile, and only the rare pair
    /// over the row edge is left to DreamViewOverlay.PlaceSpanningSprites (TG-40).
    /// </summary>
    public int SortRow => (int)MathF.Floor(SortPosition.Y - 0.5f) + (int)MathF.Floor(SortPixelY + 0.5f) + FootprintRows - 1;

    /// <summary>South edge of the place in the side-map sort: the tile row and pixel_y</summary>
    public float PlaceSouth => MathF.Floor(SortPosition.Y - 0.5f) + 1 + SortPixelY;

    /// <summary>The place is not one whole row: rows alone can not sort it against its neighbours</summary>
    public bool SpansRows => FootprintRows > 1 || SortPixelY != MathF.Floor(SortPixelY);

    /// <summary>
    /// SIDE_MAP order of two places, BYOND 516 (scenes/sideoverlap): where they overlap, layer decides; else the north
    /// one is drawn first. The same as <see cref="CompareTo"/> for two places of one whole row each.
    /// </summary>
    public int ComparePlace(RendererMetaData other) {
        var south = PlaceSouth;
        var otherSouth = other.PlaceSouth;
        if (south < otherSouth + other.FootprintRows && otherSouth < south + FootprintRows) {
            var val = Layer.CompareTo(other.Layer);
            if (val != 0)
                return val;
        } else {
            return otherSouth.CompareTo(south);
        }

        return CompareTie(other);
    }
}
