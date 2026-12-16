using System.Diagnostics;
using OpenDreamShared.Dream;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Test probe "turfbake" (measure only): which turfs of the main map a chunk bake (tiles built once into one mesh, as
/// SS14 draws tiles) could draw, what they hold, and how often a chunk of them would be built again.
/// Skip modes leave such turfs out of the frame to read the time they cost: the picture is wrong in them.
/// 1 = a turf that was still when last made is not made at all; 2 = turfs are made, their still sprites dropped.
/// </summary>
internal sealed partial class DreamViewOverlay {
    public static bool TurfBakeWanted;
    public static int TurfBakeSkip;

    public static readonly string[] TurfBakeReasons = {
        "anim_state", "animate", "flick", "filters", "keep_together", "render_target", "blend", "maptext", "particles",
        "color_matrix", "engine_light", "client_images", "vis_contents", "animated_turf"
    };

    public sealed class TurfBakeStats {
        public long Frames, Turfs, Sprites, StillTurfs, StillSprites, PartTurfs, PartStillSprites, PartLiveSprites;
        public long StillBase, StillOverlays, StillUnderlays, StillDecals, StillSmoothed, StillTransformed;
        public readonly long[] Reasons = new long[14];
        public readonly Dictionary<int, long> PlaneAll = new(), PlaneStill = new();
        // Chunks of 8 and 16 tiles holding still turfs (sum per frame), chunks with a changed still turf, chunks new in view
        public long Chunks8, Chunks16, Changed8, Changed16, New8, New16, ChangedTurfs, Skipped;
        public long StartTicks, LastTicks;
    }

    public static TurfBakeStats TurfBake = new();

    private readonly struct TurfBakeState(uint appearance, bool still, int sig) {
        public readonly uint Appearance = appearance;
        public readonly bool Still = still;
        public readonly int Sig = sig;
    }

    private readonly Dictionary<(EntityUid, Vector2i, int), TurfBakeState> _turfBakeLast = new(), _turfBakeNow = new();
    private readonly HashSet<(int, int)> _bakeChunks8 = new(), _bakeChunks16 = new(), _bakeChanged8 = new(),
        _bakeChanged16 = new(), _bakeLast8 = new(), _bakeLast16 = new();
    private static readonly ColorMatrix IdentityMatrix = ColorMatrix.Identity;

    // tg's smoothing names states "<base>-<junction>"
    private static bool EndsInNumber(string? state) {
        if (state == null)
            return false;
        var i = state.Length - 1;
        while (i >= 0 && char.IsDigit(state[i]))
            i--;
        return i >= 0 && i < state.Length - 1 && state[i] == '-';
    }

    private bool TurfBakeActive => TurfBakeWanted || TurfBakeSkip != 0;

    /// <summary>Skip mode 1: the turf was still when last made and its look did not change since</summary>
    private bool TurfBakeSkips((EntityUid, Vector2i, int) key, uint appearanceId, Vector3 turfCoords) {
        if (!_turfBakeLast.TryGetValue(key, out var last) || !last.Still || last.Appearance != appearanceId)
            return false;
        if (_appearanceSystem.GetAnimatedTurf(key.Item2.X, key.Item2.Y, key.Item3) != null)
            return false;
        if (_imagesSystem.TryGetClientImages(EntityUid.Invalid, turfCoords, out _))
            return false;

        _turfBakeNow[key] = last;
        TurfBake.Skipped++;
        return true;
    }

    private void TurfBakeFrameStart() {
        _turfBakeNow.Clear();
        _bakeChunks8.Clear();
        _bakeChunks16.Clear();
        _bakeChanged8.Clear();
        _bakeChanged16.Clear();
    }

    private static int SpriteReasons(RendererMetaData s) {
        var icon = s.MainIcon;
        var look = icon?.Appearance;
        var r = 0;
        if (icon != null && icon.StateFrames > 1)
            r |= 1 << 0;
        if (icon is { AnimatesValues: true })
            r |= 1 << 1;
        if (s.Flick != null)
            r |= 1 << 2;
        if (look is { Filters.Length: > 0 })
            r |= 1 << 3;
        if (s.KeepTogetherGroup != null || (s.AppearanceFlags & AppearanceFlags.KeepTogether) != 0)
            r |= 1 << 4;
        if (!string.IsNullOrEmpty(s.RenderTarget) || !string.IsNullOrEmpty(s.RenderSource))
            r |= 1 << 5;
        if (s.BlendMode is not (BlendMode.Default or BlendMode.Overlay))
            r |= 1 << 6;
        if (s.Maptext != null)
            r |= 1 << 7;
        if (s.Particles != null)
            r |= 1 << 8;
        if (!s.ColorMatrixToApply.Equals(IdentityMatrix))
            r |= 1 << 9;
        if (s.EngineLight)
            r |= 1 << 10;
        return r;
    }

    /// <summary>After the turf's sprites were made (from <paramref name="first"/>): note them; skip mode 2 drops
    /// the still ones</summary>
    private void NoteTurfBake((EntityUid, Vector2i, int) key, uint appearanceId, DreamIcon turfIcon, int first,
        Vector2 turfPosition, Vector3 turfCoords, bool flick) {
        var stats = TurfBake;
        var turfReasons = 0;
        if (flick)
            turfReasons |= 1 << 2;
        if (_imagesSystem.TryGetClientImages(EntityUid.Invalid, turfCoords, out _))
            turfReasons |= 1 << 11;
        if (turfIcon.Appearance is { VisContents.Length: > 0 })
            turfReasons |= 1 << 12;
        if (_appearanceSystem.GetAnimatedTurf(key.Item2.X, key.Item2.Y, key.Item3) != null)
            turfReasons |= 1 << 13;

        var end = _spriteContainer.Count;
        var all = turfReasons;
        var live = 0;
        var sig = new HashCode();
        for (var i = first; i < end; i++) {
            var s = _spriteContainer[i];
            var r = SpriteReasons(s);
            all |= r;
            if (r != 0)
                live++;
            if (TurfBakeWanted) {
                var look = s.MainIcon?.Appearance;
                sig.Add(look?.Icon);
                sig.Add(look?.IconState);
                sig.Add(s.MainIcon?.Direction);
                sig.Add(s.MainIcon?.AnimationFrame);
                sig.Add(s.Position - turfPosition);
                sig.Add(s.Plane);
                sig.Add(s.Layer);
                sig.Add(s.ColorToApply);
                sig.Add(s.AlphaToApply);
                sig.Add(s.TransformToApply);
                sig.Add(s.BlendMode);
            }
        }

        var still = all == 0 && end > first;
        var now = new TurfBakeState(appearanceId, still, sig.ToHashCode());
        _turfBakeNow[key] = now;

        if (TurfBakeWanted) {
            stats.Turfs++;
            stats.Sprites += end - first;
            for (var b = 0; b < TurfBakeReasons.Length; b++) {
                if ((all & (1 << b)) != 0)
                    stats.Reasons[b]++;
            }

            if (still) {
                stats.StillTurfs++;
                stats.StillSprites += end - first;
                for (var i = first; i < end; i++) {
                    var s = _spriteContainer[i];
                    if (ReferenceEquals(s.MainIcon, turfIcon)) {
                        stats.StillBase++;
                        if (EndsInNumber(turfIcon.IconState))
                            stats.StillSmoothed++;
                    } else if (turfIcon.Underlays.Contains(s.MainIcon!)) {
                        stats.StillUnderlays++;
                    } else {
                        stats.StillOverlays++;
                        if (Math.Abs(s.AppearanceLayer - (RendererMetaData.TopdownLayer + 4)) < 0.01f ||
                            Math.Abs(s.AppearanceLayer - (RendererMetaData.TopdownLayer + 3)) < 0.01f)
                            stats.StillDecals++;
                    }

                    if (!s.TransformToApply.IsIdentity)
                        stats.StillTransformed++;
                    stats.PlaneStill[s.Plane] = stats.PlaneStill.GetValueOrDefault(s.Plane) + 1;
                }

                var x = key.Item2.X;
                var y = key.Item2.Y;
                _bakeChunks8.Add((x >> 3, y >> 3));
                _bakeChunks16.Add((x >> 4, y >> 4));
            } else if (turfReasons == 0 && live < end - first) {
                stats.PartTurfs++;
                stats.PartLiveSprites += live;
                stats.PartStillSprites += end - first - live;
            }

            for (var i = first; i < end; i++) {
                var p = _spriteContainer[i].Plane;
                stats.PlaneAll[p] = stats.PlaneAll.GetValueOrDefault(p) + 1;
            }

            // A chunk is built again when a still turf in it changes, starts or stops being still
            if (_turfBakeLast.TryGetValue(key, out var last) && (last.Still || still) &&
                (last.Still != still || last.Sig != now.Sig)) {
                stats.ChangedTurfs++;
                _bakeChanged8.Add((key.Item2.X >> 3, key.Item2.Y >> 3));
                _bakeChanged16.Add((key.Item2.X >> 4, key.Item2.Y >> 4));
            }
        }

        if (TurfBakeSkip == 2 && turfReasons == 0) {
            var keep = first;
            for (var i = first; i < end; i++) {
                if (SpriteReasons(_spriteContainer[i]) != 0)
                    _spriteContainer[keep++] = _spriteContainer[i];
            }

            _spriteContainer.RemoveRange(keep, end - keep);
        }
    }

    private void TurfBakeFrameEnd() {
        // Tiles not seen this frame keep their state for skip mode (a turf may come back into view)
        foreach (var (key, state) in _turfBakeNow)
            _turfBakeLast[key] = state;
        if (_turfBakeLast.Count > 20000)
            _turfBakeLast.Clear();
        if (!TurfBakeWanted)
            return;

        var stats = TurfBake;
        var now = Stopwatch.GetTimestamp();
        if (stats.StartTicks == 0)
            stats.StartTicks = now;
        stats.LastTicks = now;
        if (stats.Frames++ == 0) {
            _bakeLast8.Clear();
            _bakeLast8.UnionWith(_bakeChunks8);
            _bakeLast16.Clear();
            _bakeLast16.UnionWith(_bakeChunks16);
        }

        stats.Chunks8 += _bakeChunks8.Count;
        stats.Chunks16 += _bakeChunks16.Count;
        stats.Changed8 += _bakeChanged8.Count;
        stats.Changed16 += _bakeChanged16.Count;
        foreach (var c in _bakeChunks8) {
            if (!_bakeLast8.Contains(c))
                stats.New8++;
        }

        foreach (var c in _bakeChunks16) {
            if (!_bakeLast16.Contains(c))
                stats.New16++;
        }

        _bakeLast8.Clear();
        _bakeLast8.UnionWith(_bakeChunks8);
        _bakeLast16.Clear();
        _bakeLast16.UnionWith(_bakeChunks16);
    }

    public static Dictionary<string, object?> TurfBakeReport() {
        var s = TurfBake;
        var f = (double)Math.Max(1, s.Frames);
        var secs = Math.Max(1e-6, (s.LastTicks - s.StartTicks) / (double)Stopwatch.Frequency);
        var reasons = new Dictionary<string, object?>();
        for (var i = 0; i < TurfBakeReasons.Length; i++)
            reasons[TurfBakeReasons[i]] = Math.Round(s.Reasons[i] / f, 2);
        var planes = new Dictionary<string, object?>();
        foreach (var (plane, n) in s.PlaneAll) {
            planes[plane.ToString(System.Globalization.CultureInfo.InvariantCulture)] =
                $"{Math.Round(n / f, 1)} / {Math.Round(s.PlaneStill.GetValueOrDefault(plane) / f, 1)}";
        }

        double Rate(long changed, long chunks) => chunks == 0 ? 0 : Math.Round(changed / secs / (chunks / f), 4);
        return new Dictionary<string, object?> {
            ["frames"] = s.Frames, ["secs"] = Math.Round(secs, 2), ["skip"] = TurfBakeSkip,
            ["skipped_per_frame"] = Math.Round(s.Skipped / f, 1),
            ["turfs"] = Math.Round(s.Turfs / f, 1), ["sprites"] = Math.Round(s.Sprites / f, 1),
            ["still_turfs"] = Math.Round(s.StillTurfs / f, 1), ["still_sprites"] = Math.Round(s.StillSprites / f, 1),
            ["part_turfs"] = Math.Round(s.PartTurfs / f, 1), ["part_still_sprites"] = Math.Round(s.PartStillSprites / f, 1),
            ["part_live_sprites"] = Math.Round(s.PartLiveSprites / f, 1),
            ["still_base"] = Math.Round(s.StillBase / f, 1), ["still_overlays"] = Math.Round(s.StillOverlays / f, 1),
            ["still_underlays"] = Math.Round(s.StillUnderlays / f, 1), ["still_decals"] = Math.Round(s.StillDecals / f, 1),
            ["still_smoothed"] = Math.Round(s.StillSmoothed / f, 1),
            ["still_transformed"] = Math.Round(s.StillTransformed / f, 1),
            ["reasons_turfs"] = reasons, ["planes_all_still"] = planes,
            ["chunks8"] = Math.Round(s.Chunks8 / f, 1), ["chunks16"] = Math.Round(s.Chunks16 / f, 1),
            ["changed_turfs_s"] = Math.Round(s.ChangedTurfs / secs, 2),
            ["rebuilds8_s"] = Math.Round(s.Changed8 / secs, 2), ["rebuilds16_s"] = Math.Round(s.Changed16 / secs, 2),
            ["rebuilds8_s_chunk"] = Rate(s.Changed8, s.Chunks8), ["rebuilds16_s_chunk"] = Rate(s.Changed16, s.Chunks16),
            ["new8_s"] = Math.Round(s.New8 / secs, 2), ["new16_s"] = Math.Round(s.New16 / secs, 2)
        };
    }
}
