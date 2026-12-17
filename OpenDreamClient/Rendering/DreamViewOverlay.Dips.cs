using LoopStats = Robust.Shared.Timing.LoopStats;

namespace OpenDreamClient.Rendering;

// Dip recorder (test probe "dips"): each drawn map frame adds what happened in it to the engine's pass counters: the
// map draw by part (us) and the change of the cache and rebuild counters.
internal sealed partial class DreamViewOverlay {
    private static readonly string[] DipNames = {
        "sprite_cache_misses", "sprite_cache_refreshes", "turf_cache_misses", "screen_cache_misses", "tiles_worked_out",
        "light_scans", "light_builds", "light_source_builds", "light_textures_made", "kept_sort_full", "planes_made",
        "vis_turf_lists_made", "animated_looks_made", "overlay_icons_made", "icon_updates", "frames_held", "dmi_uploads",
        "dmi_upload_ticks", "dmi_decodes_main", "dmi_decode_main_ticks"
    };

    private static long[] DipCounters() => new long[] {
        SpriteCacheMisses, SpriteCacheRefreshes, TurfCacheMisses, ScreenCacheMisses, TileWorkedOut,
        LightScans, EngineLightBuilds, LightSourceBuilds, LightTexturesMade, KeptSortFull, PlanesMade,
        VisTurfListsMade, DreamIcon.AnimatedLooksMade, DreamIcon.OverlayIconsMade, DreamIcon.IconUpdates, FramesHeld,
        Resources.ResourceTypes.DMIResource.Uploads, Resources.ResourceTypes.DMIResource.UploadTicks,
        Resources.ResourceTypes.DMIResource.DecodesMain, Resources.ResourceTypes.DMIResource.DecodeMainTicks
    };

    private static long[]? _dipLast;
    private static readonly long[] DipSplitLast = new long[18];
    private int _dipEntitiesLast;

    private void DipFrameEnd() {
        if (!LoopStats.DipOn) {
            _dipLast = null;
            return;
        }

        var now = DipCounters();
        if (_dipLast != null) {
            for (var i = 0; i < now.Length; i++)
                LoopStats.DipAdd(DipNames[i], now[i] - _dipLast[i]);
        }

        _dipLast = now;
        for (var i = 0; i < SplitTicks.Length; i++) {
            LoopStats.DipAddTicks("map_" + SplitNames[i] + "_us", SplitTicks[i] - DipSplitLast[i]);
            DipSplitLast[i] = SplitTicks[i];
        }

        LoopStats.DipAdd("entities_in_view", EntitiesInView.Count);
        LoopStats.DipAdd("entities_view_change", Math.Abs(EntitiesInView.Count - _dipEntitiesLast));
        _dipEntitiesLast = EntitiesInView.Count;
        LoopStats.DipAdd("sprites", _spriteContainer.Count);
    }
}
