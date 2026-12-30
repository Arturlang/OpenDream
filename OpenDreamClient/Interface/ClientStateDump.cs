using System.Collections;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenDreamClient.Rendering;
using OpenDreamShared.Dream;
using Robust.Client;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.UserInterface;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace OpenDreamClient.Interface;

/// <summary>
/// The client's state as plain data (dictionaries, lists, strings, numbers) and as JSON. The test probe and the bug
/// report both use it. No IP addresses, no user or machine names, no paths.
/// </summary>
internal static class ClientStateDump {
    /// <summary>Each OS window: title, OS size (px), shown, the size of its UI root and of the root's children</summary>
    public static List<object?> OsWindows(bool children = true) {
        var uiMgr = IoCManager.Resolve<IUserInterfaceManager>();
        var list = new List<object?>();
        foreach (var w in IoCManager.Resolve<IClyde>().AllWindows) {
            var wroot = uiMgr.GetWindowRoot(w);
            var window = new Dictionary<string, object?> {
                ["id"] = (int)w.Id, ["title"] = w.Title, ["size"] = $"{w.Size.X}x{w.Size.Y}", ["pos"] = $"{w.Position.X},{w.Position.Y}",
                ["visible"] = w.IsVisible, ["root"] = wroot == null ? null : $"{wroot.Size}"
            };

            if (children) {
                var kids = new List<object?>();
                if (wroot != null) {
                    foreach (var child in wroot.Children)
                        kids.Add($"{child.GetType().Name} {child.Position} {child.Size}");
                }

                window["children"] = kids;
            }

            list.Add(window);
        }

        return list;
    }

    /// <summary>Each particle system: live particles, mean and highest y (pixels, y up, from the atom centre)</summary>
    public static Dictionary<string, object?> Particles() {
        var list = new List<object?>();
        var simulations = new HashSet<OpenDreamClient.Rendering.Particles.ParticleSystem>();
        foreach (var kv in IoCManager.Resolve<OpenDreamClient.Rendering.Particles.ParticlesManager>().AllSystems()) {
            float sumY = 0, maxY = float.MinValue, sumX = 0;
            var n = 0;
            foreach (var (position, _, _) in kv.Value.ActiveParticleStates()) {
                sumY += position.Y;
                sumX += position.X;
                maxY = Math.Max(maxY, position.Y);
                n++;
            }

            simulations.Add(kv.Value);
            list.Add(new Dictionary<string, object?> {
                ["entity"] = kv.Key.Id, ["count"] = n, ["mean_x"] = n > 0 ? sumX / n : 0,
                ["mean_y"] = n > 0 ? sumY / n : 0, ["max_y"] = n > 0 ? maxY : 0
            });
        }

        return new() { ["systems"] = list, ["simulations"] = simulations.Count };
    }

    /// <summary>Animations held back until their atom's look comes</summary>
    public static Dictionary<string, object?> HeldAnimations(IEntitySystemManager systems) {
        systems.TryGetEntitySystem<ClientAppearanceSystem>(out var appearances);
        return new() {
            ["waiting_animations"] = appearances?.WaitingAnimationsInfo,
            ["waiting_animation_count"] = appearances?.WaitingAnimationCount ?? 0,
            ["held_animations_total"] = appearances?.HeldAnimationsTotal ?? 0
        };
    }

    /// <summary>An entity's place: tile x, y, z (as DM's) and the exact position in tiles</summary>
    public static Dictionary<string, object?>? Place(IEntityManager entities, EntityUid uid) {
        if (!entities.TryGetComponent<TransformComponent>(uid, out var xform))
            return null;

        var world = entities.System<SharedTransformSystem>().GetMapCoordinates(uid, xform);
        if (world.MapId == MapId.Nullspace)
            return new() { ["nullspace"] = true };

        return new() {
            ["x"] = (int)MathF.Floor(world.Position.X + 0.5f), ["y"] = (int)MathF.Floor(world.Position.Y + 0.5f),
            ["z"] = (int)world.MapId,
            ["exact"] = $"{world.Position.X.ToString("0.###", CultureInfo.InvariantCulture)}," +
                        world.Position.Y.ToString("0.###", CultureInfo.InvariantCulture)
        };
    }

    /// <summary>
    /// The state for a bug report: build, system, window, game, place, view, planes, screen objects, counts.
    /// </summary>
    public static Dictionary<string, object?> Collect(DreamInterfaceManager manager, TimeSpan? sinceConnect,
        bool outputLines) {
        var entities = IoCManager.Resolve<IEntityManager>();
        var systems = IoCManager.Resolve<IEntitySystemManager>();
        var clyde = IoCManager.Resolve<IClyde>();
        var cfg = IoCManager.Resolve<IConfigurationManager>();
        var ui = IoCManager.Resolve<IUserInterfaceManager>();

        var mob = entities.GetEntity(manager.Mob);
        var eye = IoCManager.Resolve<IPlayerManager>().LocalSession?.AttachedEntity;
        var mapViewport = manager.DefaultMap?.Viewport;

        // Screen objects and plane masters, from the atoms the client has
        var screen = new List<object?>();
        var planes = new List<object?>();
        int sprites = 0;
        var query = entities.AllEntityQueryEnumerator<DMISpriteComponent>();
        while (query.MoveNext(out var uid, out var sprite)) {
            sprites++;
            if (sprite.ScreenLocation == null || sprite.Icon.Appearance is not { } look)
                continue;

            if ((look.AppearanceFlags & AppearanceFlags.PlaneMaster) != 0) {
                planes.Add(new Dictionary<string, object?> {
                    ["plane"] = look.Plane, ["name"] = look.Name, ["render_target"] = look.RenderTarget,
                    ["blend_mode"] = look.BlendMode.ToString(), ["appearance_flags"] = (int)look.AppearanceFlags,
                    ["alpha"] = (int)look.Alpha, ["color"] = look.Color.ToHex(),
                    ["color_matrix"] = look.ColorMatrix.Equals(ColorMatrix.Identity) ? null : string.Join(",", look.ColorMatrix.GetValues()),
                    ["filters"] = look.Filters.Length > 0 ? string.Join(";", look.Filters.Select(f => f.ToString())) : null,
                    ["screen_loc"] = sprite.ScreenLocation.ToString()
                });
            } else {
                screen.Add(new Dictionary<string, object?> {
                    ["name"] = look.Name, ["icon_state"] = look.IconState, ["screen_loc"] = sprite.ScreenLocation.ToString(),
                    ["plane"] = look.Plane, ["layer"] = look.Layer, ["entity"] = entities.GetNetEntity(uid).Id
                });
            }
        }

        planes.Sort((a, b) => ((int)((Dictionary<string, object?>)a!)["plane"]!).CompareTo((int)((Dictionary<string, object?>)b!)["plane"]!));
        var screenTotal = screen.Count;
        if (screen.Count > 200)
            screen.RemoveRange(200, screen.Count - 200);

        var skinWindows = new List<object?>();
        foreach (var (id, window) in manager.Windows) {
            var element = window.UIElement;
            skinWindows.Add(new Dictionary<string, object?> {
                ["id"] = id, ["shown"] = element.VisibleInTree, ["size"] = $"{element.PixelWidth}x{element.PixelHeight}"
            });
        }

        var particles = Particles();
        var particleCount = 0;
        foreach (var system in (List<object?>)particles["systems"]!)
            particleCount += (int)((Dictionary<string, object?>)system!)["count"]!;

        var main = clyde.MainWindow;
        var state = new Dictionary<string, object?> {
            ["od_version"] = OpenDreamShared.BuildInfo.Version,
            ["server_od_version"] = manager.ServerVersion,
            ["od_commit"] = OpenDreamShared.BuildInfo.Commit,
            ["server_od_commit"] = manager.ServerCommit,
            ["system"] = clyde.SystemDescription,
            ["window"] = new Dictionary<string, object?> {
                ["size"] = $"{main.Size.X}x{main.Size.Y}", ["content_scale"] = main.ContentScale.X,
                ["ui_scale"] = ui.DefaultUIScale,
                ["map_viewport"] = mapViewport == null ? null : $"{mapViewport.ViewportSize.X}x{mapViewport.ViewportSize.Y}",
                ["map_render_scale"] = mapViewport?.CurrentRenderScale,
                ["map_zoom"] = mapViewport?.MapZoom
            },
            ["fps"] = new Dictionary<string, object?> {
                ["client_fps"] = manager.ClientFps, ["world_fps"] = cfg.GetCVar(Robust.Shared.CVars.NetTickrate),
                ["vsync"] = cfg.GetCVar(Robust.Shared.CVars.DisplayVSync),
                ["max_fps"] = cfg.GetCVar(Robust.Shared.CVars.DisplayMaxFPS),
                ["measured"] = (float)Math.Round(IoCManager.Resolve<IGameTiming>().FramesPerSecondAvg, 1)
            },
            ["performance"] = PerfDisplay.Instance?.Describe(),
            ["game"] = manager.WorldName,
            ["connected"] = IoCManager.Resolve<IBaseClient>().RunLevel.ToString(),
            ["seconds_since_connect"] = sinceConnect == null ? null : (float)Math.Round(sinceConnect.Value.TotalSeconds, 1),
            ["mob"] = new Dictionary<string, object?> {
                ["type"] = manager.MobType, ["place"] = mob.IsValid() ? Place(entities, mob) : null
            },
            ["eye"] = new Dictionary<string, object?> {
                ["is_mob"] = eye == mob, ["place"] = eye is { } e ? Place(entities, e) : null
            },
            ["view"] = $"{manager.View.Width}x{manager.View.Height}",
            ["icon_size"] = manager.IconSize,
            ["map_format"] = manager.MapFormat.ToString(),
            ["client_pixel_offset_tiles"] = $"{manager.ClientPixelOffset.X.ToString(CultureInfo.InvariantCulture)}," +
                                            manager.ClientPixelOffset.Y.ToString(CultureInfo.InvariantCulture),
            ["counts"] = new Dictionary<string, object?> {
                ["entities"] = entities.EntityCount, ["sprites"] = sprites, ["screen_objects"] = screenTotal,
                ["plane_masters"] = planes.Count, ["particles"] = particleCount
            },
            ["plane_masters"] = planes,
            ["screen_objects"] = screen,
            ["skin_windows"] = skinWindows,
            ["os_windows"] = OsWindows(false),
            ["particles"] = particles,
            ["held_animations"] = HeldAnimations(systems)
        };

        if (IoCManager.Resolve<OpenDreamClient.Audio.IDreamSoundEngine>() is OpenDreamClient.Audio.DreamSoundEngine sound &&
            sound.DescribeLog(false)["sounds"] is List<object?> sounds)
            state["last_sounds"] = sounds.GetRange(Math.Max(0, sounds.Count - 20), Math.Min(20, sounds.Count));

        if (outputLines)
            state["output_lines"] = manager.DefaultOutput?.RecentLines.Select(l => (object?)l).ToList();

        return state;
    }

    // System.Text.Json is not allowed in the client sandbox
    /// <param name="indent">Spaces per level for a file people read; below 0: one line</param>
    public static void Json(StringBuilder sb, object? value, int indent = -1, int depth = 0) {
        switch (value) {
            case null:
                sb.Append("null");
                break;
            case string s:
                sb.Append('"');
                foreach (var c in s) {
                    if (c == '"' || c == '\\')
                        sb.Append('\\').Append(c);
                    else if (c < ' ')
                        sb.Append($"\\u{(int)c:x4}");
                    else
                        sb.Append(c);
                }

                sb.Append('"');
                break;
            case bool b:
                sb.Append(b ? "true" : "false");
                break;
            case float f:
                sb.Append(float.IsFinite(f) ? f.ToString("R", CultureInfo.InvariantCulture) : "null");
                break;
            case double d:
                sb.Append(double.IsFinite(d) ? d.ToString("R", CultureInfo.InvariantCulture) : "null");
                break;
            case int i:
                sb.Append(i.ToString(CultureInfo.InvariantCulture));
                break;
            case uint u:
                sb.Append(u.ToString(CultureInfo.InvariantCulture));
                break;
            case long l:
                sb.Append(l.ToString(CultureInfo.InvariantCulture));
                break;
            case Dictionary<string, object?> dict:
                sb.Append('{');
                var first = true;
                foreach (var (k, v) in dict) {
                    if (!first)
                        sb.Append(',');
                    first = false;
                    NewLine(sb, indent, depth + 1);
                    Json(sb, k);
                    sb.Append(indent >= 0 ? ": " : ":");
                    Json(sb, v, indent, depth + 1);
                }

                if (!first)
                    NewLine(sb, indent, depth);
                sb.Append('}');
                break;
            case IList list:
                sb.Append('[');
                for (var i = 0; i < list.Count; i++) {
                    if (i > 0)
                        sb.Append(',');
                    NewLine(sb, indent, depth + 1);
                    Json(sb, list[i], indent, depth + 1);
                }

                if (list.Count > 0)
                    NewLine(sb, indent, depth);
                sb.Append(']');
                break;
            default:
                Json(sb, value.ToString());
                break;
        }
    }

    private static void NewLine(StringBuilder sb, int indent, int depth) {
        if (indent < 0)
            return;
        sb.Append('\n');
        sb.Append(' ', indent * depth);
    }
}
