using System.Linq;
using Robust.Shared.Timing;
using Matrix3x2 = System.Numerics.Matrix3x2;

namespace OpenDreamClient.Rendering;

/// <summary>
/// Test probe "planereuse" (PERF-16 part 5, measure only): for each plane of the main map, each drawn frame, how its
/// world sprites changed from the frame before (same icon and entity): still, a fixed animation's frame step, moved,
/// other values, a new look, animate() running, particles, new, gone; the world tiles they cover, the tiles a
/// scrolling kept image would draw again (dirty), the tiles new in view, and the plane's draw time.
/// </summary>
internal sealed partial class DreamViewOverlay {
    public static bool PlaneReuseWanted;

    internal readonly struct ReuseState(Vector2 position, object? look, int frame, Color color, float alpha,
        Matrix3x2 transform, uint seen) {
        public readonly Vector2 Position = position;
        public readonly object? Look = look;
        public readonly int Frame = frame;
        public readonly Color Color = color;
        public readonly float Alpha = alpha;
        public readonly Matrix3x2 Transform = transform;
        public readonly uint Seen = seen;
    }

    public sealed class PlaneReuseStats {
        // still, frame step, moved, values, new look, animate, particles, new, gone, screen
        public readonly long[] Sprites = new long[10];
        public long Frames, Tiles, DirtyTiles, LiveTiles, NewTiles, DrawTicks;
        // animate(): looping, loop that a bake of 30 steps a second moves under 1 px / level a step, tiles still live
        // with such bakes
        public long AnimLooping, AnimBakeable, LiveTilesBaked;
        public readonly Dictionary<string, long> AnimKinds = new();
        internal readonly Dictionary<(DreamIcon, EntityUid, int), ReuseState> Last = new();
        internal readonly HashSet<(int, int, int)> LastTiles = new();
        internal uint Pass;
    }

    public static readonly Dictionary<int, PlaneReuseStats> PlaneReuse = new();
    private static readonly HashSet<(int, int, int)> ReuseTiles = new(), ReuseDirty = new(), ReuseLive = new(),
        ReuseLiveUnbaked = new();
    private static readonly Dictionary<(DreamIcon, EntityUid), int> ReuseCounts = new();

    public static string[] PlaneReuseKinds =
        { "still", "framestep", "moved", "values", "newlook", "animate", "particles", "new", "gone", "screen" };

    private static (int, int, int) TileOf(Vector2 position, int z) =>
        new((int)MathF.Floor(position.X + 0.001f), (int)MathF.Floor(position.Y + 0.001f), z);

    private void NotePlaneReuse(int planeIndex, DreamPlane plane, long drawTicks, int z) {
        if (!PlaneReuse.TryGetValue(planeIndex, out var stats)) {
            stats = new PlaneReuseStats();
            PlaneReuse.Add(planeIndex, stats);
        }

        var pass = ++stats.Pass;
        stats.Frames++;
        stats.DrawTicks += drawTicks;
        ReuseTiles.Clear();
        ReuseDirty.Clear();
        ReuseLive.Clear();
        ReuseLiveUnbaked.Clear();
        ReuseCounts.Clear();
        foreach (var sprite in plane.Sprites) {
            var icon = sprite.MainIcon;
            if (sprite.IsScreen || icon == null) {
                stats.Sprites[9]++;
                continue;
            }

            var tile = TileOf(sprite.Position, z);
            ReuseTiles.Add(tile);
            var baseKey = (icon, sprite.Uid);
            ReuseCounts.TryGetValue(baseKey, out var n);
            ReuseCounts[baseKey] = n + 1;
            var key = (icon, sprite.Uid, n);
            var now = new ReuseState(sprite.Position, icon.Appearance, icon.AnimationFrame, sprite.ColorToApply,
                sprite.AlphaToApply, sprite.TransformToApply, pass);
            int kind;
            if (!stats.Last.TryGetValue(key, out var last)) {
                kind = 7;
            } else if (icon.AnimatesValues) {
                kind = 5;
            } else if (sprite.Particles != null) {
                kind = 6;
            } else if (!ReferenceEquals(last.Look, now.Look)) {
                kind = 4;
            } else if ((last.Position - now.Position).LengthSquared() > 1e-8f) {
                kind = 2;
                ReuseDirty.Add(TileOf(last.Position, z));
            } else if (last.Color != now.Color || !last.Alpha.Equals(now.Alpha) || last.Transform != now.Transform) {
                kind = 3;
            } else if (last.Frame != now.Frame) {
                kind = 1;
            } else {
                kind = 0;
            }

            stats.Sprites[kind]++;
            if (kind == 5) {
                var a = icon.AnimationProbe();
                var amp = Math.Max(Math.Max(a.Pixel, a.Transform), Math.Max(a.Alpha, a.Color));
                // Up and down in one pass: about 2 x amp over the pass, at 30 steps a second
                var bakeable = a.Looping && a.Period > 0 && amp * 2 / (a.Period * 30) <= 1;
                if (a.Looping)
                    stats.AnimLooping++;
                if (bakeable)
                    stats.AnimBakeable++;
                else
                    ReuseLiveUnbaked.Add(tile);
                var sig = $"{a.Vars} loop={a.Looping} period={Math.Round(a.Period, 2)} px={a.Pixel} tr={Math.Round(a.Transform, 1)} " +
                          $"alpha={a.Alpha} col={Math.Round(a.Color)} bake={bakeable}";
                stats.AnimKinds[sig] = stats.AnimKinds.GetValueOrDefault(sig) + 1;
            } else if (kind == 6) {
                ReuseLiveUnbaked.Add(tile);
            }

            if (kind is 5 or 6)
                ReuseLive.Add(tile);
            else if (kind != 0)
                ReuseDirty.Add(tile);
            stats.Last[key] = now;
        }

        // Gone: noted last frame, not this one
        List<(DreamIcon, EntityUid, int)>? goneKeys = null;
        foreach (var (key, state) in stats.Last) {
            if (state.Seen == pass)
                continue;
            stats.Sprites[8]++;
            ReuseDirty.Add(TileOf(state.Position, z));
            (goneKeys ??= new()).Add(key);
        }

        if (goneKeys != null) {
            foreach (var key in goneKeys)
                stats.Last.Remove(key);
        }

        foreach (var tile in ReuseTiles) {
            if (!stats.LastTiles.Contains(tile))
                stats.NewTiles++;
        }

        stats.Tiles += ReuseTiles.Count;
        stats.DirtyTiles += ReuseDirty.Count;
        stats.LiveTiles += ReuseLive.Count;
        stats.LiveTilesBaked += ReuseLiveUnbaked.Count;
        stats.LastTiles.Clear();
        stats.LastTiles.UnionWith(ReuseTiles);
    }

    public static Dictionary<string, object?> PlaneReuseReport() {
        var freq = System.Diagnostics.Stopwatch.Frequency / 1000.0;
        var planes = new Dictionary<string, object?>();
        foreach (var (index, s) in PlaneReuse) {
            var f = Math.Max(1, s.Frames);
            var kinds = new Dictionary<string, object?>();
            for (var i = 0; i < s.Sprites.Length; i++)
                kinds[PlaneReuseKinds[i]] = Math.Round(s.Sprites[i] / (double)f, 2);
            planes[index.ToString(System.Globalization.CultureInfo.InvariantCulture)] = new Dictionary<string, object?> {
                ["frames"] = s.Frames, ["sprites"] = kinds,
                ["tiles"] = Math.Round(s.Tiles / (double)f, 1), ["dirty_tiles"] = Math.Round(s.DirtyTiles / (double)f, 2),
                ["live_tiles"] = Math.Round(s.LiveTiles / (double)f, 2), ["new_tiles"] = Math.Round(s.NewTiles / (double)f, 2),
                ["draw_ms"] = Math.Round(s.DrawTicks / freq / f, 4),
                ["anim_looping"] = Math.Round(s.AnimLooping / (double)f, 2),
                ["anim_bakeable"] = Math.Round(s.AnimBakeable / (double)f, 2),
                ["live_tiles_with_bake"] = Math.Round(s.LiveTilesBaked / (double)f, 2),
                ["anim_kinds"] = s.AnimKinds.OrderByDescending(kv => kv.Value).Take(10)
                    .ToDictionary(kv => kv.Key, kv => (object?)Math.Round(kv.Value / (double)f, 2))
            };
        }

        return planes;
    }
}
