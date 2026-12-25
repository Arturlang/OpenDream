using System;
using Robust.Shared.Configuration;

namespace OpenDreamShared;

[CVarDefs]
public abstract class OpenDreamCVars {
    public static readonly CVarDef<string> JsonPath =
        CVarDef.Create("opendream.json_path", string.Empty, CVar.SERVERONLY);

    /// <summary>
    /// Server: world.Reboot() ends the process (exit code 0) as before, for a host whose watchdog (TGS) starts it
    /// again. False: OpenDreamServer's host starts the server again and the players join again.
    /// </summary>
    public static readonly CVarDef<bool> RebootExit =
        CVarDef.Create("opendream.reboot_exit", false, CVar.SERVERONLY);

    public static readonly CVarDef<int> DownloadTimeout =
        CVarDef.Create("opendream.download_timeout", 30, CVar.CLIENTONLY);

    /// <summary>Icon files sent ahead (or read from the cache) are decoded on workers as they come; the load stays in its frame and waits for its own decode. False: decoded in the frame that loads them</summary>
    public static readonly CVarDef<bool> DmiDecodeAsync =
        CVarDef.Create("opendream.dmi_decode_async", true, CVar.CLIENTONLY);

    /// <summary>PHYS-2 test switch: false draws drifting bodies by glide_size as other moves (as before)</summary>
    public static readonly CVarDef<bool> DriftGlide =
        CVarDef.Create("opendream.drift_glide", true, CVar.CLIENTONLY);

    /// <summary>A walk step that comes late (a busy server tick) is caught up at most a little over the glide speed;
    /// false: the glide as before (it jumps to two ticks of glide behind)</summary>
    public static readonly CVarDef<bool> WalkLateGlide =
        CVarDef.Create("opendream.walk_late_glide", true, CVar.CLIENTONLY);

    /// <summary>PHYS-2 test switch: log each drift state the client takes (sawmill "drift")</summary>
    public static readonly CVarDef<bool> DriftDebug =
        CVarDef.Create("opendream.drift_debug", false, CVar.CLIENTONLY);

    /// <summary>Test only: each frame looks at every sprite of a ship grid, not only those near the view (to compare)</summary>
    public static readonly CVarDef<bool> GridChildrenAll =
        CVarDef.Create("opendream.grid_children_all", false, CVar.CLIENTONLY);

    /// <summary>
    /// Server: how many network channels resource files are sent on (1 to 8; 0: the old shared channel). Each
    /// channel has 64 packets (about 44 KB) in flight per round trip, so more channels download faster over
    /// latency. A slow link queues more data in front of game traffic while a download runs.
    /// </summary>
    public static readonly CVarDef<int> ResourceChannels =
        CVarDef.Create("opendream.resource_channels", 8, CVar.SERVERONLY);

    /// <summary>
    /// Server: KB per second of each client's background download of the resource files it does not have on disk
    /// (icons first), as BYOND's preload at connect. 0: no preload, files come only when first used. There is no
    /// congestion control: this cap per client keeps joining players from filling the uplink.
    /// </summary>
    public static readonly CVarDef<int> PreloadRate =
        CVarDef.Create("opendream.preload_rate", 2048, CVar.SERVERONLY);

    /// <summary>
    /// Server: KB per second of the preload to all clients together, split evenly between the clients that preload
    /// (each still at most opendream.preload_rate). At round start many players join at once. 0: no total cap.
    /// </summary>
    public static readonly CVarDef<int> PreloadRateTotal =
        CVarDef.Create("opendream.preload_rate_total", 8192, CVar.SERVERONLY);

    /// <summary>
    /// Client: seconds a new look waits for its icon files (its own, its overlays' and underlays') before it is drawn
    /// without the missing ones. Until then the atom keeps its old look, or is not drawn. 0: each part is drawn when
    /// its file comes.
    /// </summary>
    public static readonly CVarDef<float> IconWait =
        CVarDef.Create("opendream.icon_wait", 4f, CVar.CLIENTONLY);

    /// <summary>
    /// Client: icon files up to 2048x2048 share atlas textures (4096x4096 pages), so sprites of different files draw in one batch
    /// (PERF-14). Read when an icon file loads. Off: each file its own texture (as before). For tests.
    /// </summary>
    public static readonly CVarDef<bool> DmiAtlas =
        CVarDef.Create("opendream.dmi_atlas", true, CVar.CLIENTONLY);

    /// <summary>
    /// Client: an entity's sprite list is kept from frame to frame while its icon tree is the same (PERF-16); a place
    /// change moves it. Off: made again each frame (as before).
    /// </summary>
    public static readonly CVarDef<bool> SpriteCache =
        CVarDef.Create("opendream.sprite_cache", true, CVar.CLIENTONLY);

    /// <summary>
    /// Client: each turf's sprite list is kept from frame to frame while its icon tree is the same (PERF-16 part 5),
    /// as the entity lists of <see cref="SpriteCache"/>. Off: made again each frame.
    /// </summary>
    public static readonly CVarDef<bool> TurfCache =
        CVarDef.Create("opendream.turf_cache", true, CVar.CLIENTONLY);

    /// <summary>
    /// Client: the map's sprite list is sorted from the last frame's order (PERF-16): sprites of kept lists take their
    /// last places, the list is checked and mended, new sprites are merged in. Off: a full sort each frame.
    /// </summary>
    public static readonly CVarDef<bool> KeptSort =
        CVarDef.Create("opendream.kept_sort", true, CVar.CLIENTONLY);

    /// <summary>
    /// Client: the map's entities are looked at on worker threads before the sprite pass (PERF-47): visibility, place,
    /// sight, and whether the kept sprite list fits. The main thread waits, then makes the list in the same order.
    /// </summary>
    public static readonly CVarDef<bool> ParallelCollect =
        CVarDef.Create("opendream.parallel_collect", true, CVar.CLIENTONLY);

    /// <summary>
    /// Client: the map's look at an entity (visibility, place, sight, kept list fits) is used again in the next frame
    /// while the entity and the view did not change (PERF-47). Off: each entity is looked at in each frame.
    /// </summary>
    public static readonly CVarDef<bool> KeptLooks =
        CVarDef.Create("opendream.kept_looks", true, CVar.CLIENTONLY);

    /// <summary>
    /// Keep the sprites of unchanged turfs and movables sorted between frames instead of rebuilding the whole list
    /// </summary>
    public static readonly CVarDef<bool> KeptList =
        CVarDef.Create("opendream.kept_list", true, CVar.CLIENTONLY);

    /// <summary>
    /// Only look at the map's atoms and turfs again when something about them changed, instead of every frame. Needs the
    /// kept list.
    /// </summary>
    public static readonly CVarDef<bool> ChangeCollect =
        CVarDef.Create("opendream.change_collect", true, CVar.CLIENTONLY);

    /// <summary>
    /// Only draw the map of what's under the mouse when something asks for it, instead of every frame
    /// </summary>
    public static readonly CVarDef<bool> LazyMouseMap =
        CVarDef.Create("opendream.lazy_mouse_map", true, CVar.CLIENTONLY);

    /// <summary>
    /// Work out the engine's light for a few more tiles than are in view, so that it can be reused for the next steps
    /// </summary>
    public static readonly CVarDef<bool> EngineLightHoldField =
        CVarDef.Create("opendream.engine_light_hold_field", true, CVar.CLIENTONLY);

    /// <summary>
    /// Keep the last image of the map during a glide until the glide has moved something by a whole pixel. Line of sight
    /// and carried lights then move by whole pixels too, like the sprites.
    /// </summary>
    public static readonly CVarDef<bool> HoldWalk =
        CVarDef.Create("opendream.hold_walk", false, CVar.CLIENTONLY);

    /// <summary>
    /// Change what animate() changes a fixed number of times a second, so that the frames in between can be kept. Pixel
    /// offsets and gliding atoms still change every frame.
    /// </summary>
    public static readonly CVarDef<bool> StepAnimations =
        CVarDef.Create("opendream.step_animations", false, CVar.CLIENTONLY);

    /// <summary>How many times a second <see cref="StepAnimations"/> changes an animation</summary>
    public static readonly CVarDef<int> StepAnimationsRate =
        CVarDef.Create("opendream.step_animations_rate", 60, CVar.CLIENTONLY);

    /// <summary>For testing: draw the frames that would keep the last image too, and compare the two. Slow.</summary>
    public static readonly CVarDef<bool> HoldVerify =
        CVarDef.Create("opendream.hold_verify", false, CVar.CLIENTONLY);

    /// <summary>For testing: rebuild all the map's sprites every frame and compare them to the kept list. Slow.</summary>
    public static readonly CVarDef<bool> KeptListVerify =
        CVarDef.Create("opendream.kept_list_verify", false, CVar.CLIENTONLY);

    /// <summary>Client, tests: each worker's or kept look is worked out again on the main thread and compared (slow)</summary>
    public static readonly CVarDef<bool> ParallelCollectVerify =
        CVarDef.Create("opendream.parallel_collect_verify", false, CVar.CLIENTONLY);

    /// <summary>Client, tests: each kept sort is compared with a full sort of the same list; a difference is logged (slow)</summary>
    public static readonly CVarDef<bool> KeptSortVerify =
        CVarDef.Create("opendream.kept_sort_verify", false, CVar.CLIENTONLY);

    /// <summary>Keep the render targets of atoms between frames, and only draw them again when they would look different</summary>
    public static readonly CVarDef<bool> KeepAtomTargets =
        CVarDef.Create("opendream.keep_atom_targets", true, CVar.CLIENTONLY);

    /// <summary>For testing: draw the kept render targets again anyway, and compare the two. Slow.</summary>
    public static readonly CVarDef<bool> KeepAtomTargetsVerify =
        CVarDef.Create("opendream.keep_atom_targets_verify", false, CVar.CLIENTONLY);

    /// <summary>
    /// Draw the filters of a plane master straight from the plane into its render target, and leave out the ones that
    /// don't change anything
    /// </summary>
    public static readonly CVarDef<bool> DirectPlaneFilters =
        CVarDef.Create("opendream.direct_plane_filters", true, CVar.CLIENTONLY);

    /// <summary>
    /// Client: draw the turfs a movable shows in its vis_contents (/tg/'s z_holders: the level below under the solid
    /// neighbours of a hole, seen at the hole's rim when the lower level is scaled). Off changes the picture at the rim
    /// of multi-z holes; for measurement and the user's choice.
    /// </summary>
    public static readonly CVarDef<bool> MultizRing =
        CVarDef.Create("opendream.multiz_ring", true, CVar.CLIENTONLY);

    /// <summary>
    /// Client: a plane keeps its image from the last drawn frame when the sprites and master on it, the view and the
    /// images it reads are the same (its content pass and copies are not done). Off by default: on /tg/ the planes it can
    /// hold are the cheap ones (the light plates read the animated game plane), no gain measured.
    /// </summary>
    public static readonly CVarDef<bool> PlaneHold =
        CVarDef.Create("opendream.plane_hold", false, CVar.CLIENTONLY);

    /// <summary>Client, tests: each frame is drawn with held planes and again in full, and the two compared (slow)</summary>
    public static readonly CVarDef<bool> PlaneHoldVerify =
        CVarDef.Create("opendream.plane_hold_verify", false, CVar.CLIENTONLY);

    /// <summary>
    /// Client: each screen object's sprite list is kept from frame to frame while its icon tree, its place on the
    /// screen, see_invisible, map format and client colour are the same (as <see cref="TurfCache"/>). Off: made again.
    /// </summary>
    public static readonly CVarDef<bool> ScreenCache =
        CVarDef.Create("opendream.screen_cache", true, CVar.CLIENTONLY);

    /// <summary>
    /// Client: a sprite that is proven to be hidden in the final picture (under opaque turfs drawn over its plane's
    /// image, through plane relays that only move and scale it) is not drawn. Its place in the mouse map stays.
    /// Off by default: on /tg/ the proof costs more than it saves (the multi-z scale and the plates' filters spread
    /// the level below past the covered tiles).
    /// </summary>
    public static readonly CVarDef<bool> CoverCull =
        CVarDef.Create("opendream.cover_cull", false, CVar.CLIENTONLY);

    /// <summary>Client, tests: each frame with hidden sprites is drawn with and without them and the two compared (slow)</summary>
    public static readonly CVarDef<bool> CoverCullVerify =
        CVarDef.Create("opendream.cover_cull_verify", false, CVar.CLIENTONLY);

    /// <summary>Client, tests: each kept sprite list is compared with one made again; a difference is logged (slow)</summary>
    public static readonly CVarDef<bool> SpriteCacheVerify =
        CVarDef.Create("opendream.sprite_cache_verify", false, CVar.CLIENTONLY);

    /// <summary>Client: draw each area's appearance on its turfs (TG-47, TG-51). Off: no area drawn (as before). For tests.</summary>
    public static readonly CVarDef<bool> DrawAreas =
        CVarDef.Create("opendream.draw_areas", true, CVar.CLIENTONLY);

    /// <summary>Client: the folder (in user data, under OpenDream) of the disk cache of resource files. For tests.</summary>
    public static readonly CVarDef<string> RscCacheFolder =
        CVarDef.Create("opendream.rsc_cache", "RscCache", CVar.CLIENTONLY);

    /// <summary>
    /// Skips the browser storage shim (window.hubStorage).
    /// Diagnostic toggle: the shim gives TGUI's fallback storage backend, so it is the first thing
    /// to rule out when TGUI dies with a bare "Script error." that master does not produce.
    /// </summary>
    public static readonly CVarDef<bool> DisableBrowserStorageShim =
        CVarDef.Create("opendream.disable_browser_storage_shim", false, CVar.CLIENTONLY);

    /// <summary>
    /// Skips the geometry shim, which redefines Element.prototype.getBoundingClientRect,
    /// MouseEvent.prototype.screenX/screenY and window.screenLeft/screenTop.
    /// Diagnostic toggle: patching DOM prototypes underneath a framework is invasive enough
    /// to be worth ruling out on its own.
    /// </summary>
    public static readonly CVarDef<bool> DisableBrowserGeometryShim =
        CVarDef.Create("opendream.disable_browser_geometry_shim", false, CVar.CLIENTONLY);

    /// <summary>
    /// When set to a file path, the client writes a JSON dump of every skin element's
    /// computed properties there shortly after the interface loads, then keeps going.
    /// Used to diff skin geometry against DreamSeeker without needing a human to look at it.
    /// Empty (the default) disables the dump entirely.
    /// </summary>
    public static readonly CVarDef<string> SkinDumpPath =
        CVarDef.Create("opendream.skin_dump_path", string.Empty, CVar.CLIENTONLY);

    /// <summary>
    /// Seconds to wait after the interface loads before writing <see cref="SkinDumpPath"/>,
    /// so that anchoring and splitter layout have settled.
    /// </summary>
    public static readonly CVarDef<float> SkinDumpDelay =
        CVarDef.Create("opendream.skin_dump_delay", 10f, CVar.CLIENTONLY);

    /// <summary>
    /// User data directory for the prompt test hook (prompts.json, answer.txt). Empty disables the hook.
    /// </summary>
    public static readonly CVarDef<string> TestPromptDir =
        CVarDef.Create("opendream.test_prompt_dir", string.Empty, CVar.CLIENTONLY);

    /// <summary>
    /// Enables the periodic entity/sprite census logging on both client and server.
    /// Each census walks EVERY entity to build its histogram - a quarter of a million
    /// of them on a full station - so it is a real periodic stall, not just log noise.
    /// Off by default; turn it on when diagnosing "objects exist but nothing renders".
    /// </summary>
    public static readonly CVarDef<bool> DebugCensus =
        CVarDef.Create("opendream.debug_census", false, CVar.ARCHIVE);

    /// <summary>
    /// PERF-11: this client draws the engine's light (menu OpenDream > Engine lighting), where the game gives it
    /// (od_light_plane). Off (the default): the game's own light objects only. On: the engine's light, and the icons the
    /// game names with od_light_hide (/tg/'s lighting objects and overlay light images) are not drawn.
    /// </summary>
    public static readonly CVarDef<bool> EngineLightClient =
        CVarDef.Create("opendream.engine_lighting", false, CVar.CLIENT | CVar.ARCHIVE | CVar.REPLICATED);

    /// <summary>PERF-11: every client draws the engine's light, whatever its own choice (od_light_force; /tg/'s engine
    /// lighting only rounds)</summary>
    public static readonly CVarDef<bool> EngineLightForced =
        CVarDef.Create("opendream.engine_light_forced", false, CVar.SERVER | CVar.REPLICATED);

    /// <summary>PERF-11: resource ids of the icons a client with engine lighting on does not draw (od_light_hide)</summary>
    public static readonly CVarDef<string> EngineLightHide =
        CVarDef.Create("opendream.engine_light_hide", "", CVar.SERVER | CVar.REPLICATED);

    /// <summary>PERF-11: the cone image of moving lights that Cast, "resource id:state" (od_light_cone; /tg/'s
    /// light_cone.dmi); empty: a drawn fan</summary>
    public static readonly CVarDef<string> EngineLightCone =
        CVarDef.Create("opendream.engine_light_cone", "", CVar.SERVER | CVar.REPLICATED);

    /// <summary>
    /// PERF-11 (engine lighting): the plane the client draws the engine's light on (od_light_plane), at
    /// <see cref="EngineLightLayer"/>. Off when <see cref="EngineLightOn"/> is false (the default).
    /// </summary>
    public static readonly CVarDef<bool> EngineLightOn =
        CVarDef.Create("opendream.engine_light", false, CVar.SERVER | CVar.REPLICATED);

    public static readonly CVarDef<int> EngineLightPlane =
        CVarDef.Create("opendream.engine_light_plane", 0, CVar.SERVER | CVar.REPLICATED);

    public static readonly CVarDef<float> EngineLightLayer =
        CVarDef.Create("opendream.engine_light_layer", 0f, CVar.SERVER | CVar.REPLICATED);

    /// <summary>The plane moving lights are drawn on (od_light_plane with Dynamic); off when false</summary>
    public static readonly CVarDef<bool> EngineDynamicLightOn =
        CVarDef.Create("opendream.engine_dynamic_light", false, CVar.SERVER | CVar.REPLICATED);

    public static readonly CVarDef<int> EngineDynamicLightPlane =
        CVarDef.Create("opendream.engine_dynamic_light_plane", 0, CVar.SERVER | CVar.REPLICATED);

    /// <summary>Test switch: true scans the light's tiles every frame (as before the dirty marks), to compare costs</summary>
    public static readonly CVarDef<bool> EngineLightAlwaysScan =
        CVarDef.Create("opendream.engine_light_always_scan", false, CVar.CLIENTONLY);

    /// <summary>Test switch: after each part scan (a ship moved) all tiles are scanned again and the tiles that differ
    /// are counted (probe light_scan_diffs)</summary>
    public static readonly CVarDef<bool> EngineLightVerifyScan =
        CVarDef.Create("opendream.engine_light_verify_scan", false, CVar.CLIENTONLY);

    /// <summary>When a ship docks or leaves, the light before is mixed into the light after for a short time (false:
    /// the change is drawn at once)</summary>
    public static readonly CVarDef<bool> EngineLightDockFade =
        CVarDef.Create("opendream.engine_light_dock_fade", true, CVar.CLIENTONLY);

    /// <summary>Test switch: each kept set of seen turfs (another grid's sources) is checked against a fresh one (probe
    /// light_seen_checks / light_seen_diffs)</summary>
    public static readonly CVarDef<bool> EngineLightVerifyCache =
        CVarDef.Create("opendream.engine_light_verify_cache", false, CVar.CLIENTONLY);

    /// <summary>Test switch: sources of other grids and sources near other grids' walls are drawn per pixel (exact
    /// shadows of moving and turned ships). False: walls sampled at tile centres (before)</summary>
    public static readonly CVarDef<bool> EngineLightPixelSources =
        CVarDef.Create("opendream.engine_light_pixel_sources", true, CVar.CLIENTONLY);

    /// <summary>
    /// PERF-11 B, the SS14 vision mode: what an eye sees is worked out by straight lines from the eye past the opaque
    /// tiles of every grid (RaySight), not by BYOND's view algorithm. The server's view() and every client use the same
    /// rule (server config, or od_sight_rays()).
    /// </summary>
    public static readonly CVarDef<bool> SightRays =
        CVarDef.Create("opendream.sight_rays", false, CVar.SERVER | CVar.REPLICATED);

    /// <summary>
    /// The server lets each player pick the rule their own picture is drawn by (menu OpenDream > SS14 vision); the
    /// server's sight answers keep <see cref="SightRays"/>. Off: every picture follows the server's rule.
    /// </summary>
    public static readonly CVarDef<bool> SightPictureChoice =
        CVarDef.Create("opendream.sight_picture_choice", false, CVar.SERVER | CVar.REPLICATED);

    /// <summary>This player's picture by the SS14 vision rule, when the server lets players pick (saved)</summary>
    public static readonly CVarDef<bool> SightPicture =
        CVarDef.Create("opendream.sight_picture", false, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// The game lets each player pick "Zero-g pixel movement" (menu OpenDream; od_zerog_walk_choice()). Off: the entry
    /// is disabled and od_zerog_walk() is 0 for every player.
    /// </summary>
    public static readonly CVarDef<bool> ZeroGWalkChoice =
        CVarDef.Create("opendream.zerog_walk_choice", false, CVar.SERVER | CVar.REPLICATED);

    /// <summary>This player's pick of zero-g pixel movement (saved; the server reads it with od_zerog_walk())</summary>
    public static readonly CVarDef<bool> ZeroGWalk =
        CVarDef.Create("opendream.zerog_walk", false, CVar.CLIENT | CVar.ARCHIVE | CVar.REPLICATED);

    /// <summary>
    /// The game lets each player pick "Pixel movement with gravity" (menu OpenDream; od_grav_walk_choice()). Off: the
    /// entry is disabled and od_grav_walk() is 0 for every player.
    /// </summary>
    public static readonly CVarDef<bool> GravWalkChoice =
        CVarDef.Create("opendream.grav_walk_choice", false, CVar.SERVER | CVar.REPLICATED);

    /// <summary>This player's pick of pixel movement with gravity (saved; the server reads it with od_grav_walk())</summary>
    public static readonly CVarDef<bool> GravWalk =
        CVarDef.Create("opendream.grav_walk", false, CVar.CLIENT | CVar.ARCHIVE | CVar.REPLICATED);

    /// <summary>
    /// MOVE-28: a body at rest between tiles that something dense comes beside (a mob, a crate, a door, a wall) slides
    /// back to its tile's centre (the rule before; the user: "you being slowly pushed to the center of the tile for no
    /// reason"). Off (default): it stays where it stopped; the game's rules are by turf, only the sprites overlap.
    /// </summary>
    public static readonly CVarDef<bool> DriftRestSlide =
        CVarDef.Create("opendream.drift_rest_slide", false, CVar.SERVERONLY);

    /// <summary>
    /// PERF-11 C: how this client draws the engine's static light (menu OpenDream > SS14 light look, checked = 1): 0 tg's look (corner
    /// sums, tg's lighting objects' gradients; the default), 1 the SS14 look (each light per pixel, soft shadows of every
    /// grid's walls). The same sources either way; the server's light level is the same.
    /// </summary>
    public static readonly CVarDef<int> LightLook =
        CVarDef.Create("opendream.light_look", 0, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Keep the static lights of the Cast shadows look in a picture that moves with the map, and only redraw the parts
    /// that come into view or change
    /// </summary>
    public static readonly CVarDef<bool> LightKeep =
        CVarDef.Create("opendream.light_keep", true, CVar.CLIENTONLY);

    /// <summary>For testing: also draw the static lights in full every frame and compare them to the kept picture. Slow.</summary>
    public static readonly CVarDef<bool> LightKeepVerify =
        CVarDef.Create("opendream.light_keep_verify", false, CVar.CLIENTONLY);

    /// <summary>
    /// Engine light effect (menu OpenDream > Light effects > Bloom, saved): a soft glow round each light source this
    /// player sees, added on top of the lit picture (the rest of the picture as with it off). Off by default: the look
    /// changes.
    /// </summary>
    public static readonly CVarDef<bool> LightBloom =
        CVarDef.Create("opendream.light_bloom", false, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>Bloom: the glow's brightness for a source of power 1 (0..2)</summary>
    public static readonly CVarDef<float> LightBloomStrength =
        CVarDef.Create("opendream.light_bloom_strength", 0.6f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>Bloom: the glow's radius in tiles (0.1..4)</summary>
    public static readonly CVarDef<float> LightBloomSize =
        CVarDef.Create("opendream.light_bloom_size", 1f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Engine light look (0..1): where some light reaches a pixel, it is lifted toward the light round it (about a
    /// tile), so the shadow of one light inside the light of others is filled. 0: off (shadows as each light alone).
    /// </summary>
    public static readonly CVarDef<float> LightShadowFill =
        CVarDef.Create("opendream.light_shadow_fill", 0.7f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Engine light look (0..1): how soft the edges of cast shadows are (Cast shadows look and moving lights). Each light
    /// is cast from a square of half side 0.6 x this in tiles; 0: hard edges. Light with no wall in reach is the same.
    /// </summary>
    public static readonly CVarDef<float> LightFeather =
        CVarDef.Create("opendream.light_feather", 0.5f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// How big lamps are in the "Cast shadows" light look, as half their width over their range. Shadows of bigger lamps
    /// have softer edges further from the wall. 0 leaves only Feathering's own soft edge.
    /// </summary>
    public static readonly CVarDef<float> LightSize =
        CVarDef.Create("opendream.light_size", 0.1f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>Menu OpenDream > Light effects > Shadow fill (saved): light_shadow_fill is used, else none</summary>
    public static readonly CVarDef<bool> LightShadowFillOn =
        CVarDef.Create("opendream.light_shadow_fill_on", true, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>Menu OpenDream > Light effects > Feathering (saved): light_feather is used, else none</summary>
    public static readonly CVarDef<bool> LightFeatherOn =
        CVarDef.Create("opendream.light_feather_on", true, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Whether walls fade out towards their far side in the "Cast shadows" light look, instead of being lit evenly
    /// </summary>
    public static readonly CVarDef<bool> LightWallFade =
        CVarDef.Create("opendream.light_wall_fade", true, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Line of sight look (0..1): how much of <see cref="SightFeatherWidth"/> the shading's edge is softened by. 0: off.
    /// </summary>
    public static readonly CVarDef<float> SightFeather =
        CVarDef.Create("opendream.sight_feather", 1f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Line of sight look (0..0.3): slivers of the map seen between two corners fade in with their width, so they're no
    /// hard bright lines. 0: off.
    /// </summary>
    public static readonly CVarDef<float> SightThinFade =
        CVarDef.Create("opendream.sight_thin_fade", 0.25f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// How much of the light (0..1) is left on what the player sees through walls, with x-ray, mesons or thermals on,
    /// when they use Line of sight
    /// </summary>
    public static readonly CVarDef<float> SightThroughShow =
        CVarDef.Create("opendream.sight_through_show", 0.4f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// The engine updates its audio streams on the main thread (true) or hands them to the thread pool (false, as
    /// before). On the pool, a blast's 200 sounds took 10-65 ms in a frame: each update takes OpenAL's one lock.
    /// </summary>
    public static readonly CVarDef<bool> AudioSerial =
        CVarDef.Create("opendream.audio_serial", true, CVar.CLIENTONLY);

    /// <summary>
    /// Client (DEV-51): still turfs of the eye's grid are drawn from images of 8 x 8 tiles (one for each plane and
    /// layer), made again only when a tile in them changes; the same picture with fewer sprites a frame.
    /// </summary>
    public static readonly CVarDef<bool> TurfBake =
        CVarDef.Create("opendream.turf_bake", false, CVar.CLIENTONLY);

    /// <summary>Line of sight feathering: how much softer the edge gets (0..0.15)</summary>
    public static readonly CVarDef<float> SightFeatherWidth =
        CVarDef.Create("opendream.sight_feather_width", 0.15f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Engine light effect (menu OpenDream > Light effects > Animated lights, saved): lights the game gave an animation
    /// (od_light_anim: flicker, pulse, failing, fire) change each frame on this client. Off: each at its base value.
    /// </summary>
    public static readonly CVarDef<bool> LightAnim =
        CVarDef.Create("opendream.light_anim", true, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>Test switch: other grids' shadow edges from 5 to 9 points round each pixel (soft); false: one (hard)</summary>
    public static readonly CVarDef<bool> EngineLightSoftEdge =
        CVarDef.Create("opendream.engine_light_soft_edge", true, CVar.CLIENTONLY);

    /// <summary>Test switch: false draws only the eye grid's light from its own sources (as before step 6)</summary>
    public static readonly CVarDef<bool> EngineLightGrids =
        CVarDef.Create("opendream.engine_light_grids", true, CVar.CLIENTONLY);

    /// <summary>A client whose see_invisible is lower does not draw the engine's light (tg's lighting objects: 20)</summary>
    public static readonly CVarDef<int> EngineLightInvisibility =
        CVarDef.Create("opendream.engine_light_invisibility", 0, CVar.SERVER | CVar.REPLICATED);

    /// <summary>
    /// Logs world-render frame time and sprite counts periodically. Off by default:
    /// it is for answering "is the client or the server behind?" with numbers.
    /// </summary>
    public static readonly CVarDef<bool> DebugRenderPerf =
        CVarDef.Create("opendream.debug_renderperf", false, CVar.CLIENTONLY);

    /// <summary>
    /// Simulations for one /particles datum on many atoms: each atom draws one of these (by its entity). 0: one for
    /// each atom, as BYOND runs them.
    /// </summary>
    public static readonly CVarDef<int> ParticlePool =
        CVarDef.Create("opendream.particle_pool", 8, CVar.CLIENTONLY | CVar.ARCHIVE);


    /// <summary>
    /// Logs what the mouse map actually registers each second: which planes were
    /// skipped and why, and how many sprites made it in. Clicks resolve against that
    /// map, so "the atom is drawn but not clickable" is only answerable from here.
    /// </summary>
    /// <summary>Adds OpenDream's debug entries (Debug Icon, RT ViewVariables) to the right-click menu. BYOND has none.</summary>
    public static readonly CVarDef<bool> DebugContextMenu =
        CVarDef.Create("opendream.debug_context_menu", false, CVar.CLIENTONLY);

    public static readonly CVarDef<bool> DebugMouseMap =
        CVarDef.Create("opendream.debug_mousemap", false, CVar.CLIENTONLY);

    /// <summary>
    /// Test: "WxH". A probe client does not go fullscreen; with this set, is-fullscreen=true makes its OS window this
    /// size instead (and false puts the old size back), so the size change comes some frames later, as a real switch.
    /// </summary>
    public static readonly CVarDef<string> TestFullscreenSize =
        CVarDef.Create("opendream.test_fullscreen_size", string.Empty, CVar.CLIENTONLY);

    /// <summary>
    /// Test: the main window keeps its OS size and state on is-fullscreen and is-maximized (the harness sets it on its
    /// test clients). A player's client with only a probe folder (od-debug's "user") goes fullscreen as on BYOND.
    /// </summary>
    public static readonly CVarDef<bool> TestWindowKept =
        CVarDef.Create("opendream.test_window_kept", false, CVar.CLIENTONLY);

    /// <summary>Test: with opendream.test_fullscreen_size, the window takes its new size this many frames later (a
    /// slow mode switch, or a loaded PC)</summary>
    public static readonly CVarDef<int> TestFullscreenDelay =
        CVarDef.Create("opendream.test_fullscreen_delay", 0, CVar.CLIENTONLY);

    /// <summary>
    /// Folder for the test probe (TestProbeSystem). Empty: probe off. Test tools write probe_cmd.txt there and read
    /// probe_out.txt, so tests need no real mouse and no window focus.
    /// </summary>
    public static readonly CVarDef<string> TestProbeDir =
        CVarDef.Create("opendream.test_probe_dir", string.Empty, CVar.CLIENTONLY);

    /// <summary>
    /// MouseMove and MouseDrag at most once a server tick, newest wins; a held one goes before any other input.
    /// False: one per mouse move, as before (PERF-50).
    /// </summary>
    public static readonly CVarDef<bool> MouseMoveMerge =
        CVarDef.Create("opendream.mouse_move_merge", true, CVar.CLIENTONLY);

    /// <summary>
    /// Bug report (.bugreport, Ctrl+Shift+F12, the OpenDream menu): the GitHub repository "owner/name" whose new-issue
    /// page opens with the report filled in. Empty: no browser, the files only.
    /// </summary>
    public static readonly CVarDef<string> BugReportRepo =
        CVarDef.Create("opendream.bug_report_repo", "Arturlang/OpenDream", CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>Bug report: the folder in the client's user data for the reports</summary>
    public static readonly CVarDef<string> BugReportDir =
        CVarDef.Create("opendream.bug_report_dir", "bugreports", CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Bug report: the last 20 lines of the output control go in the state file. Off by default: they can hold
    /// other players' chat, and the issue tracker is public.
    /// </summary>
    public static readonly CVarDef<bool> BugReportOutputLines =
        CVarDef.Create("opendream.bug_report_output_lines", false, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>Bug report: put the screenshot and state file on the clipboard, for one paste in the issue page</summary>
    public static readonly CVarDef<bool> BugReportClipboard =
        CVarDef.Create("opendream.bug_report_clipboard", true, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Tests: the bug report writes the issue URL to url.txt in its folder, and opens no browser and no folder
    /// window and does not touch the clipboard.
    /// </summary>
    public static readonly CVarDef<bool> BugReportTest =
        CVarDef.Create("opendream.bug_report_test", false, CVar.CLIENTONLY);

    /// <summary>
    /// Server, tests only: a file path. The server loads the json at start but runs no DM code (world/New, map
    /// atoms' New) until this file exists. The test harness starts the next scene's server while a test runs.
    /// Empty: the world starts at once.
    /// </summary>
    public static readonly CVarDef<string> TestStartFile =
        CVarDef.Create("opendream.test_start_file", string.Empty, CVar.SERVERONLY);

    /// <summary>
    /// Renders one plane's render target straight to the viewport instead of the
    /// composited world, so a screenshot shows exactly what that plane contains.
    /// Set to the plane number (SS13's lighting plate is 22, turf lighting 10).
    /// int.MinValue (the default) renders normally.
    /// </summary>
    public static readonly CVarDef<int> DebugPlane =
        CVarDef.Create("opendream.debug_plane", int.MinValue, CVar.CLIENTONLY);

    /// <summary>
    /// With <see cref="DebugPlane"/>, render that plane's ALPHA channel as
    /// greyscale instead of its colour. Screenshots are always opaque, and alpha
    /// is what alpha_mask_filter actually gates on.
    /// </summary>
    public static readonly CVarDef<bool> DebugPlaneAlpha =
        CVarDef.Create("opendream.debug_plane_alpha", false, CVar.CLIENTONLY);

    /// <summary>
    /// Seconds after startup at which to run one compacting gen2 collection, or 0 to never.
    /// Round init churns the large object heap hard and leaves it fragmented; compacting
    /// once before players arrive reclaims that. It is a blocking collection - every
    /// managed thread stops, including the game loop - so this is deliberately a one shot
    /// on a timer rather than something that can fire mid-round. The log line reports how
    /// long the freeze lasted and what it bought.
    /// </summary>
    public static readonly CVarDef<int> CompactHeapAfter =
        CVarDef.Create("opendream.compact_heap_after", 0, CVar.SERVERONLY);

    /// <summary>
    /// When the server gives memory it no longer needs back to the system. It stops for a few seconds each time.
    /// 1: while nobody is on, after start and again if it has grown. 2: once after start with players on too, which
    /// is most of the gain if they join while the world is set up. 0: never.
    /// </summary>
    public static readonly CVarDef<int> TrimHeap =
        CVarDef.Create("opendream.trim_heap", 1, CVar.SERVERONLY);

    /// <summary>
    /// Server: a file to write a line each tick to: ms of the parts of the tick, GC counts and pause, bytes
    /// allocated. Empty: off. For measurements.
    /// </summary>
    public static readonly CVarDef<string> TickLog =
        CVarDef.Create("opendream.tick_log", string.Empty, CVar.SERVERONLY);

    /// <summary>
    /// Server, NOT BYOND's behaviour (0 = off = BYOND): a percent of the tick period. When the procs of a tick
    /// have run that long, the tick ends and the procs still waiting to run in it (spawn(0), sleep(0), background
    /// yields) run first in the next tick. BYOND runs them all before the tick ends, so a game whose loop queues
    /// itself with spawn(0) and never sleeps for a positive time holds one tick for ever (old games such as SS13
    /// of 2003). With this set, such a game ticks and gets player input; world.time goes on while the loop runs.
    /// Leave room for the map send and input: 70 is a good value.
    /// </summary>
    public static readonly CVarDef<int> TickCarryOver =
        CVarDef.Create("opendream.tick_carry_over", 0, CVar.SERVERONLY);

    /// <summary>
    /// Server: write every slow tick (engine server.slow_tick_ms) to a stall file of its own next to the server log
    /// (log.path, stalls_&lt;date&gt;-T&lt;time&gt;.txt): parts, GC, memory, players, the events before it, the sampled DM stacks.
    /// </summary>
    public static readonly CVarDef<bool> StallLog =
        CVarDef.Create("opendream.stall_log", true, CVar.SERVERONLY);

    /// <summary>Server: the stall file's folder; empty: log.path (next to the server log)</summary>
    public static readonly CVarDef<string> StallLogDir =
        CVarDef.Create("opendream.stall_log_dir", string.Empty, CVar.SERVERONLY);

    /// <summary>Server: seconds between health lines in the server log (tick times, GC, memory, counts); 0: off</summary>
    public static readonly CVarDef<int> HealthLogSeconds =
        CVarDef.Create("opendream.health_log_secs", 60, CVar.SERVERONLY);

    /// <summary>Server: a line for each gen2 GC and each GC that is induced, by low memory, or pauses 100 ms or more</summary>
    public static readonly CVarDef<bool> GcLog =
        CVarDef.Create("opendream.gc_log", true, CVar.SERVERONLY);

    /// <summary>Server: the runtime's GC latency mode (Batch, Interactive, SustainedLowLatency) set once the world runs;
    /// empty: the runtime's default</summary>
    public static readonly CVarDef<string> GcLatency =
        CVarDef.Create("opendream.gc_latency", string.Empty, CVar.SERVERONLY);

    /// <summary>Client: a log line when no game state came for this many ms (server or link stall); 0: off</summary>
    public static readonly CVarDef<int> StateGapLogMs =
        CVarDef.Create("opendream.state_gap_log_ms", 250, CVar.CLIENTONLY);

    public static readonly CVarDef<bool> AlwaysShowExceptions =
        CVarDef.Create("opendream.always_show_exceptions", false, CVar.SERVERONLY);

    public static readonly CVarDef<int> DebugAdapterLaunched =
        CVarDef.Create("opendream.debug_adapter_launched", 0, CVar.SERVERONLY);

    /// <summary>
    /// Older versions of BYOND used Internet Explorer. Set this if you need to spoof the old user agent.
    /// </summary>
    public static readonly CVarDef<bool> SpoofIEUserAgent =
        CVarDef.Create("opendream.spoof_ie_user_agent", false, CVar.CLIENTONLY);

    public static readonly CVarDef<string> WorldParams =
        CVarDef.Create("opendream.world_params", string.Empty, CVar.SERVERONLY);

    /// <summary>
    /// Write savefiles in BYOND's binary format, so a BYOND server can read them. Off: OpenDream's own text form.
    /// OpenDream reads both forms either way.
    /// </summary>
    public static readonly CVarDef<bool> SavefileByondFormat =
        CVarDef.Create("opendream.savefile_byond_format", false, CVar.SERVERONLY);

    public static readonly CVarDef<ushort> TopicPort =
        CVarDef.Create<ushort>("opendream.topic_port", 25567, CVar.SERVERONLY);

    /// <summary>
    /// How large a /list's capacity has to be before it will be held in the list pool
    /// </summary>
    public static readonly CVarDef<int> ListPoolThreshold =
        CVarDef.Create("opendream.list_pool_threshold", 2048, CVar.SERVERONLY);

    /// <summary>
    /// The maximum amount of lists kept in the list pool
    /// </summary>
    public static readonly CVarDef<int> ListPoolSize =
        CVarDef.Create("opendream.list_pool_size", 256, CVar.SERVERONLY);

    /// <summary>MB of list storage the list pool holds in all; a list of more than a quarter of it is not kept</summary>
    public static readonly CVarDef<int> ListPoolMaxMb =
        CVarDef.Create("opendream.list_pool_max_mb", 8, CVar.SERVERONLY);

    /// <summary>
    /// Microseconds a tick the server spends on giving back memory that lists and vars don't use: a quarter of it in
    /// ticks more than half full, none in full ones, ten times it while nobody is on. 0 is off.
    /// </summary>
    public static readonly CVarDef<int> MemoryPackTime =
        CVarDef.Create("opendream.memory_pack_us", 1000, CVar.SERVERONLY);

    /// <summary>
    /// MB of decoded icon pixels the server keeps for icons it can decode again from their PNG (least recently used
    /// dropped first). Icons with no PNG yet keep theirs. Read at start.
    /// </summary>
    public static readonly CVarDef<int> IconPixelsBudgetMb =
        CVarDef.Create("opendream.icon_pixels_budget_mb", 64, CVar.SERVERONLY);

    /// <summary>MB of freed image buffers ImageSharp keeps for reuse on the server. Read at start.</summary>
    public static readonly CVarDef<int> ImagePoolMb =
        CVarDef.Create("opendream.image_pool_mb", 16, CVar.SERVERONLY);

    /// <summary>
    /// If Tracy should be enabled. ONLY FUNCTIONS IN TOOLS BUILD.
    /// </summary>
    public static readonly CVarDef<bool> TracyEnable =
        CVarDef.Create("opendream.enable_tracy", false, CVar.SERVERONLY);

    /// <summary>
    /// Seconds to wait before Tracy starts recording, so a capture can cover steady state without world init.
    /// The Tracy client only accepts one connection per process, so this is the way to profile a running round.
    /// </summary>
    public static readonly CVarDef<float> TracyDelay =
        CVarDef.Create("opendream.tracy_delay", 0f, CVar.SERVERONLY);

    /*
    * INFOLINKS
    */

    /// <summary>
    /// Link to Discord server to show in the launcher.
    /// </summary>
    public static readonly CVarDef<string> InfoLinksDiscord =
        CVarDef.Create("infolinks.discord", "", CVar.SERVER | CVar.REPLICATED);

    /// <summary>
    /// Link to forum to show in the launcher.
    /// </summary>
    public static readonly CVarDef<string> InfoLinksForum =
        CVarDef.Create("infolinks.forum", "", CVar.SERVER | CVar.REPLICATED);

    /// <summary>
    /// Link to GitHub page to show in the launcher.
    /// </summary>
    public static readonly CVarDef<string> InfoLinksGithub =
        CVarDef.Create("infolinks.github", "", CVar.SERVER | CVar.REPLICATED);

    /// <summary>
    /// Link to website to show in the launcher.
    /// </summary>
    public static readonly CVarDef<string> InfoLinksWebsite =
        CVarDef.Create("infolinks.website", "", CVar.SERVER | CVar.REPLICATED);

    /// <summary>
    /// Link to wiki to show in the launcher.
    /// </summary>
    public static readonly CVarDef<string> InfoLinksWiki =
        CVarDef.Create("infolinks.wiki", "", CVar.SERVER | CVar.REPLICATED);

    /// <summary>
    /// Apply a game state in the frame after it comes, not on the client's next tick (up to a tick later). BYOND
    /// draws an update when it comes. Turn off if a jittery connection stutters.
    /// </summary>
    public static readonly CVarDef<bool> ApplyStatesOnArrival =
        CVarDef.Create("opendream.apply_states_on_arrival", true, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Smooth rotations (MISC-50): turned and scaled sprites and flying ships get smooth edges, and their pixels
    /// stay sharp. Not as BYOND: off by default. Menu entry opendream_smoothrotate.
    /// </summary>
    public static readonly CVarDef<bool> SmoothRotate =
        CVarDef.Create("opendream.smooth_rotate", false, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Smooth rotations: the most screen pixels for each map pixel the map is drawn at while a turned sprite is in
    /// view (MISC-54: each step up costs the square in fill and memory for every plane image). 1: the filter only.
    /// </summary>
    public static readonly CVarDef<int> SmoothRotateMaxScale =
        CVarDef.Create("opendream.smooth_rotate_max_scale", 2, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Performance display over the main map's top left corner (MISC-51): 0 off, 1 small (FPS, frame time), 2 full.
    /// Menu entry opendream_perf; Ctrl+Shift+F10 goes to the next level. Saved.
    /// </summary>
    public static readonly CVarDef<int> PerfDisplay =
        CVarDef.Create("opendream.perf_display", 0, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// The camera on board a flying ship (SHUTTLE-5): 0 ship up (the ship stays upright, the world turns), 1 world
    /// up (north stays up, the ship turns). Menu entry opendream_shuttlecam. Saved. The server reads it with
    /// od_shuttle_camera() (a game turns the move keys to the view in World up).
    /// </summary>
    public static readonly CVarDef<int> ShuttleCamera =
        CVarDef.Create("opendream.shuttle_camera", 0, CVar.CLIENT | CVar.ARCHIVE | CVar.REPLICATED);

    /// <summary>
    /// MISC-55: the address of the last connect from the connect screen; the screen shows it next time. First run: the
    /// packed server's port on this machine. A command-line connect does not change it.
    /// </summary>
    public static readonly CVarDef<string> LastConnectAddress =
        CVarDef.Create("opendream.last_connect_address", "127.0.0.1:26400", CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Path to the server's login key, od_login_key.txt in the data folder if empty. Stored passwords stop working without it.
    /// </summary>
    public static readonly CVarDef<string> LoginKeyFile =
        CVarDef.Create("opendream.login_key_file", string.Empty, CVar.SERVERONLY);

    /// <summary>
    /// How many logins an address can attempt within opendream.login_window seconds (auth.mode 3). 0 for no limit.
    /// </summary>
    public static readonly CVarDef<int> LoginAttempts =
        CVarDef.Create("opendream.login_attempts", 6, CVar.SERVERONLY);

    public static readonly CVarDef<int> LoginWindow =
        CVarDef.Create("opendream.login_window", 300, CVar.SERVERONLY);

    /// <summary>How many seconds the game has to answer a login (auth.mode 3)</summary>
    public static readonly CVarDef<int> LoginTimeout =
        CVarDef.Create("opendream.login_timeout", 30, CVar.SERVERONLY);

    /// <summary>File in the client's data folder that login tokens and server keys are saved to</summary>
    public static readonly CVarDef<string> LoginStore =
        CVarDef.Create("opendream.login_store", "od_logins.txt", CVar.CLIENTONLY);

    /// <summary>
    /// File in the client's data folder to log in with, containing the user name and password on separate lines
    /// </summary>
    public static readonly CVarDef<string> LoginFile =
        CVarDef.Create("opendream.login_file", string.Empty, CVar.CLIENTONLY);

    /// <summary>
    /// PERF-28: the server deflates large text payloads (browse() pages, output() batches) on the wire. The client
    /// reads either way.
    /// </summary>
    public static readonly CVarDef<bool> CompressMessages =
        CVarDef.Create("opendream.compress_messages", true, CVar.SERVERONLY);

    /// <summary>PERF-28: the server logs the size and time of other compressions of each join's appearance table</summary>
    /// <summary>PERF-28: the join's appearance table goes in zstd, not deflate (/tg/: 2.3-2.5 MB, not 3.1-3.45 MB)</summary>
    public static readonly CVarDef<bool> AppearanceTableZstd =
        CVarDef.Create("opendream.appearance_table_zstd", true, CVar.SERVERONLY);

    public static readonly CVarDef<bool> AppearanceTableStats =
        CVarDef.Create("opendream.appearance_table_stats", false, CVar.SERVERONLY);
}
