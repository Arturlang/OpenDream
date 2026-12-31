using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using OpenDreamClient.Input;
using OpenDreamClient.Rendering;
using OpenDreamShared;
using OpenDreamShared.Dream;
using Robust.Client;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.Map;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using Robust.Client.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Interface;

/// <summary>
/// Test hook for map input and layout, so tests need no real mouse and no window focus (cvar opendream.test_probe_dir).
/// The tool writes probe_cmd.txt, lines of <c>id&lt;TAB&gt;command&lt;TAB&gt;args</c>; the hook deletes it and appends one
/// JSON line per command to probe_out.txt. Points are pixels of the default map's render target, origin top left.
/// <list type="bullet">
/// <item><c>screen</c>: every sprite of the next frame, with its rect in those pixels</item>
/// <item><c>pick x y</c>: the atom the mouse map gives for the point</item>
/// <item><c>hover x y</c>: a mouse move to the point (MouseEntered/MouseExited/MouseMove), then the same as pick</item>
/// <item><c>press x y</c>, <c>release x y</c>: the left button down or up at the point (MouseDown, MouseUp, Click,
/// MouseDrag after a hover with the button down, MouseDrop)</item>
/// </list>
/// </summary>
internal static partial class TestProbeHook {
    private static readonly Queue<string> _uploadPicks = new();
    private static readonly List<string> _uploadFilters = new();

    /// <summary>Map frames drawn since the last probe "connect" (or since start)</summary>
    public static int FramesDrawn;
    /// <summary>Connections made to a server since start</summary>
    public static int Connects;
    /// <summary>Map frames drawn while a state waited for an appearance (the old look was drawn)</summary>
    public static int FramesWaitingAppearance;
    /// <summary>Main map frames drawn with no screen object while the frame before had some (the HUD flashed off)</summary>
    public static int FramesNoScreen;
    /// <summary>Why the last such frame drew no screen object</summary>
    public static string? LastNoScreen;
    /// <summary>SHUTTLE-11: the last turn (degrees) given to OD_MAP_TURN screen objects</summary>
    public static float LastMapTurn;
    /// <summary>SHUTTLE-12: the main map's screen up as a world angle (degrees), with the crossing ease</summary>
    public static float DrawnUp;
    /// <summary>SHUTTLE-12: the crossing ease of the main map is running</summary>
    public static bool CameraEasing;
    /// <summary>render_source reads before their render target was drawn in that frame</summary>
    public static int EarlySourceReads;
    /// <summary>Of those, reads whose texture last held another render target or nothing</summary>
    public static int ForeignSourceReads;
    /// <summary>Frames with one or more such reads</summary>
    public static int FramesForeignSource;
    public static string? LastForeignSource;
    private static float _sinceCheck;
    private static string? _pendingScreenId;
    private static string? _pendingMapScreenId;
    private static string? _pendingWatchId;
    // movetime: the entity, where it was, and the time since the command
    private static string? _pendingMoveId;
    private static EntityUid _moveUid;
    private static Vector2 _moveFrom;
    private static readonly System.Diagnostics.Stopwatch _moveClock = new();
    // State of a running acttime command
    private static string? _pendingActId;
    private static string _actWatch = string.Empty;
    private static long _actBefore;
    private static readonly System.Diagnostics.Stopwatch _actClock = new();
    // track: map entities with an icon_state, left to right, and their drawn pixel_y each frame for some ms
    private static string? _pendingTrackId;
    private static string _trackState = string.Empty;
    private static double _trackMs;
    // wiggle: mouse moves over the map each frame between two points
    private static int _wiggleLeft, _wiggleDone;
    private static Vector2 _wiggleA, _wiggleB, _wigglePress;
    private static string? _wigglePressId;

    /// <summary>track xy: the icon_state is one of the names between "|"; a name that ends with "*" is a prefix</summary>
    private static bool TrackMatches(string? state) {
        if (state == null)
            return false;
        foreach (var name in _trackState.Split('|')) {
            if (name.EndsWith('*') ? state.StartsWith(name.Substring(0, name.Length - 1), StringComparison.Ordinal) : state == name)
                return true;
        }

        return false;
    }
    private static bool _trackXY, _trackImg, _trackEye, _trackState6, _trackSight;
    private static readonly HashSet<string> _sightNow = new(), _sightLast = new();
    private static long _sightFrames;
    private static List<EntityUid>? _trackUids;
    private static int _missWhyFrames;
    private static readonly List<object?> _trackRows = new();
    private static readonly List<object?> _trackTimes = new();
    private static readonly System.Diagnostics.Stopwatch _trackClock = new();
    // framedump: the window's pixels of each frame; a frame the same as the last kept one is only counted
    private static string? _pendingDumpId;
    private static int _dumpAsked, _dumpQueued, _dumpGot, _dumpMaxKept;
    private static readonly System.Diagnostics.Stopwatch _dumpClock = new();
    private static readonly List<(Image<Rgb24> Image, int Frame, double Ms)> _dumpKept = new();
    private static readonly List<string> _dumpIndex = new();
    // Cvars set through the probe, with the value before the first set: a reused scene client puts them back between
    // cases (resetclient), as a new client would have them
    private static readonly Dictionary<string, object> _cvarStart = new();
    // Static test switches set through the probe: how to put each back (resetclient)
    private static readonly Dictionary<string, Action> _switchStart = new();

    /// <summary>The state that acttime watches, as a number</summary>
    private static long ActState(IDreamInterfaceManager interfaceManager) {
        if (_actWatch == "output")
            return (interfaceManager as DreamInterfaceManager)?.OutputsReceived ?? 0;

        var entities = IoCManager.Resolve<IEntityManager>();
        if (_actWatch == "move") {
            var mob = IoCManager.Resolve<Robust.Client.Player.IPlayerManager>().LocalSession?.AttachedEntity;
            return entities.TryGetComponent<TransformComponent>(mob, out var xform) ? xform.LocalPosition.GetHashCode() : 0;
        }

        long sum = 0;
        foreach (var net in entities.System<ClientScreenOverlaySystem>().ScreenObjects) {
            if (!entities.TryGetEntity(net, out var uid) || !entities.TryGetComponent<DMISpriteComponent>(uid, out var sprite))
                continue;
            var look = sprite.Icon.Appearance is { } appearance ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(appearance) : 0;
            sum += HashCode.Combine(net.Id, look, sprite.ScreenLocation?.ToString());
        }

        return sum;
    }

    private static void SetSwitch<T>(string name, T now, Action<T> set, T value) {
        _switchStart.TryAdd(name, () => set(now));
        set(value);
    }
    // Replies not written yet: the tool can hold probe_out.txt open while it reads it
    private static readonly StringBuilder PendingOut = new();
    /// <summary>"probe:" texts from browser pages (byond://odlog), "control text"; any thread adds</summary>
    public static readonly System.Collections.Concurrent.ConcurrentQueue<string> JsReplies = new();

    private static OpenDreamClient.Audio.DreamSoundEngine? _soundEngine;

    // PVS leave messages: entities out of the client's view, and the tick of the leave, until the client detaches them
    private static bool _leaveHooked;
    private static readonly Dictionary<NetEntity, GameTick> LeavesPending = new();
    private static int _leavesReceived;

    private static void OnPvsLeave(Robust.Shared.Network.Messages.MsgStateLeavePvs msg) {
        _leavesReceived += msg.Entities.Count;
        foreach (var net in msg.Entities)
            LeavesPending[net] = msg.Tick;
    }

    /// <summary>Leaves not applied yet (entity not detached and no newer state), and the oldest one's age in ticks</summary>
    private static (int Count, long OldestTicks) PendingLeaves() {
        var entities = IoCManager.Resolve<IEntityManager>();
        var now = IoCManager.Resolve<Robust.Client.Timing.IClientGameTiming>().LastRealTick;
        long oldest = 0;
        var done = new List<NetEntity>();
        foreach (var (net, tick) in LeavesPending) {
            if (!entities.TryGetEntityData(net, out _, out var meta) ||
                (meta.Flags & MetaDataFlags.Detached) != 0 || meta.LastStateApplied > tick) {
                done.Add(net);
                continue;
            }

            oldest = Math.Max(oldest, (long) now.Value - tick.Value);
        }

        foreach (var net in done)
            LeavesPending.Remove(net);
        return (LeavesPending.Count, oldest);
    }

    public static void FrameUpdate(float deltaSeconds, IConfigurationManager cfg, IResourceManager resources,
        IDreamInterfaceManager interfaceManager, IOverlayManager overlayManager, IEntitySystemManager systems) {
        var dir = cfg.GetCVar(OpenDreamCVars.TestProbeDir);
        if (string.IsNullOrWhiteSpace(dir))
            return;

        if (!_leaveHooked) {
            _leaveHooked = true;
            IoCManager.Resolve<Robust.Client.GameStates.IClientGameStateManager>().PvsLeave += OnPvsLeave;
        }

        var root = new ResPath(dir).ToRootedPath();
        FlushOut(resources, root);
        _soundEngine ??= IoCManager.Resolve<OpenDreamClient.Audio.IDreamSoundEngine>() as OpenDreamClient.Audio.DreamSoundEngine;
        _soundEngine?.ProbeFrame();
        if (_pendingScreenId != null && overlayManager.TryGetOverlay<DreamViewOverlay>(out var view) && view.ProbeSnapshot != null) {
            Write(resources, root, _pendingScreenId, DescribeScreen(view.ProbeSnapshot, view.ProbeViewportSize));
            view.ProbeSnapshot = null;
            _pendingScreenId = null;
        }

        if (_pendingMapScreenId != null && overlayManager.TryGetOverlay<DreamViewOverlay>(out var mapView) && mapView.ProbeMapSnapshot != null) {
            var described = DescribeScreen(mapView.ProbeMapSnapshot, mapView.ProbeMapViewportSize);
            described["groups"] = mapView.ProbeMapGroups;
            Write(resources, root, _pendingMapScreenId, described);
            mapView.ProbeMapSnapshot = null;
            _pendingMapScreenId = null;
        }

        if (_pendingWatchId != null && overlayManager.TryGetOverlay<DreamViewOverlay>(out var watched) &&
            watched.ProbeWatchFramesLeft == 0) {
            int notDrawn = 0, noPlaneMaster = 0;
            foreach (var (drawn, planeMasters) in watched.ProbeWatch) {
                if (!drawn)
                    notDrawn++;
                else if (planeMasters == 0)
                    noPlaneMaster++;
            }

            // The plane master count over time as runs: "count x frames" (-1 for a frame not drawn)
            var runs = new List<object?>();
            int? runValue = null;
            var runLength = 0;
            foreach (var (drawn, planeMasters) in watched.ProbeWatch) {
                var value = drawn ? planeMasters : -1;
                if (value == runValue) {
                    runLength++;
                    continue;
                }

                if (runValue != null)
                    runs.Add($"{runValue}x{runLength}");
                runValue = value;
                runLength = 1;
            }

            if (runValue != null)
                runs.Add($"{runValue}x{runLength}");

            // Planes that lost their master for a while: in the first and last frame, missing in between
            var watchedPlanes = watched.ProbeWatchPlanes;
            var lost = new List<object?>();
            if (watchedPlanes.Count > 0) {
                var steady = new HashSet<string>(watchedPlanes[0].Split(',', StringSplitOptions.RemoveEmptyEntries));
                steady.IntersectWith(watchedPlanes[^1].Split(',', StringSplitOptions.RemoveEmptyEntries));
                for (var i = 0; i < watchedPlanes.Count; i++) {
                    var have = new HashSet<string>(watchedPlanes[i].Split(',', StringSplitOptions.RemoveEmptyEntries));
                    foreach (var plane in steady) {
                        if (!have.Contains(plane))
                            lost.Add($"frame {i}: plane {plane}");
                    }
                }
            }

            Write(resources, root, _pendingWatchId, new Dictionary<string, object?> {
                ["frames"] = watched.ProbeWatch.Count,
                ["not_drawn"] = notDrawn,
                ["no_plane_master"] = noPlaneMaster,
                ["runs"] = runs,
                ["lost"] = lost,
                ["last_planes"] = watchedPlanes.Count > 0 ? watchedPlanes[^1] : "",
                ["info"] = InfoRuns(watched.ProbeWatchInfo),
                ["detail"] = new List<object?>(watched.ProbeWatchDetail)
            });
            _pendingWatchId = null;
        }

        if (_pendingMoveId != null) {
            var entities = IoCManager.Resolve<IEntityManager>();
            var ms = _moveClock.Elapsed.TotalMilliseconds;
            if (!entities.TryGetComponent<TransformComponent>(_moveUid, out var xform)) {
                Write(resources, root, _pendingMoveId, Error("entity gone"));
                _pendingMoveId = null;
            } else if ((xform.LocalPosition - _moveFrom).Length() > 0.01f || ms > 3000) {
                Write(resources, root, _pendingMoveId, new() { ["ms"] = ms, ["moved"] = ms <= 3000 });
                _pendingMoveId = null;
            }
        }

        if (_pendingActId != null) {
            var actMs = _actClock.Elapsed.TotalMilliseconds;
            var changed = ActState(interfaceManager) != _actBefore;
            if (changed || actMs > 3000) {
                Write(resources, root, _pendingActId, new() { ["ms"] = Math.Round(actMs, 2), ["changed"] = changed });
                _pendingActId = null;
            }
        }

        if (_wiggleLeft > 0 && interfaceManager.DefaultMap is { } wiggleMap) {
            // Back and forth between the two points, one mouse move a frame, as a hand on a real mouse
            var step = _wiggleDone % 60;
            var f = (step < 30 ? step : 60 - step) / 30f;
            var p = _wiggleA + (_wiggleB - _wiggleA) * f;
            if (MapPoint(interfaceManager, p.X, p.Y) is { } wp)
                wiggleMap.MouseMoveTo(wp.Relative, wp.Global);
            _wiggleDone++;
            _wiggleLeft--;
            // A press in the frame after the last move, as a hand that stops on the target and clicks
            if (_wiggleLeft == 0 && _wigglePressId != null) {
                Write(resources, root, _wigglePressId, Button(interfaceManager, _wigglePress.X, _wigglePress.Y, true));
                _wigglePressId = null;
            }
        }

        if (_pendingTrackId != null)
            TrackFrame(resources, root);

        if (_pendingDumpId != null)
            DumpFrame(resources, root);

        if (_filmId != null)
            FilmFrame(resources, root);

        _sinceCheck += deltaSeconds;
        if (_sinceCheck < 0.05f)
            return;
        _sinceCheck = 0f;

        var cmdPath = root / "probe_cmd.txt";
        if (!resources.UserData.Exists(cmdPath))
            return;

        string text;
        using (var reader = resources.UserData.OpenText(cmdPath))
            text = reader.ReadToEnd();
        resources.UserData.Delete(cmdPath);

        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
            var parts = line.TrimEnd('\r').Split('\t');
            var id = parts[0];
            var command = parts.Length > 1 ? parts[1] : string.Empty;
            try {
                switch (command) {
                    case "screen":
                        if (!overlayManager.TryGetOverlay<DreamViewOverlay>(out var overlay)) {
                            Write(resources, root, id, Error("no map overlay"));
                            break;
                        }

                        overlay.ProbeSnapshotRequested = true;
                        _pendingScreenId = id;
                        break;
                    case "mapscreen":
                        // mapscreen ID: as screen, for a secondary map control (drawn only while it is shown)
                        if (!overlayManager.TryGetOverlay<DreamViewOverlay>(out var mapScreenOverlay)) {
                            Write(resources, root, id, Error("no map overlay"));
                            break;
                        }

                        mapScreenOverlay.ProbeMapControlRequest = parts[2];
                        _pendingMapScreenId = id;
                        break;
                    case "framewatch":
                        // framewatch N: record the next N frames (map drawn, plane masters drawn); one reply at the end
                        if (!overlayManager.TryGetOverlay<DreamViewOverlay>(out var watchOverlay)) {
                            Write(resources, root, id, Error("no map overlay"));
                            break;
                        }

                        watchOverlay.ProbeWatch.Clear();
                        watchOverlay.ProbeWatchPlanes.Clear();
                        watchOverlay.ProbeWatchInfo.Clear();
                        watchOverlay.ProbeWatchDetail.Clear();
                        watchOverlay.ProbeWatchClock.Restart();
                        watchOverlay.ProbeWatchFramesLeft = int.Parse(parts[2], CultureInfo.InvariantCulture);
                        _pendingWatchId = id;
                        break;
                    case "framedump":
                        // framedump N [max kept] [command]: the window's pixels for the next N frames into framedump/; one
                        // reply at the end. A command runs as the clock starts: the dump's times are from it (key to pixel).
                        foreach (var kept in _dumpKept)
                            kept.Image.Dispose();
                        _dumpKept.Clear();
                        _dumpIndex.Clear();
                        _dumpAsked = int.Parse(parts[2], CultureInfo.InvariantCulture);
                        _dumpMaxKept = parts.Length > 3 ? int.Parse(parts[3], CultureInfo.InvariantCulture) : 200;
                        _dumpQueued = 0;
                        _dumpGot = 0;
                        _dumpClock.Restart();
                        _pendingDumpId = id;
                        if (parts.Length > 4)
                            interfaceManager.RunCommand(string.Join('\t', parts[4..]));
                        break;
                    case "winshot":
                        // winshot [=title], winfilm ms [=title]: a window's own drawn image (TestProbeHook.WinShot.cs)
                        WinShot(resources, root, id, parts.Length > 2 ? parts[2] : string.Empty);
                        break;
                    case "winfilm":
                        WinFilm(resources, root, id, double.Parse(parts[2], CultureInfo.InvariantCulture),
                            parts.Length > 3 ? parts[3] : string.Empty);
                        break;
                    case "mousemap":
                        // Show the mouse map in place of the map (again: the map), for a screenshot of the click areas
                        if (!overlayManager.TryGetOverlay<DreamViewOverlay>(out var mapOverlay)) {
                            Write(resources, root, id, Error("no map overlay"));
                            break;
                        }

                        mapOverlay.MouseMapRenderEnabled = !mapOverlay.MouseMapRenderEnabled;
                        Write(resources, root, id, new() { ["mousemap"] = mapOverlay.MouseMapRenderEnabled });
                        break;
                    case "context": {
                        // context x y: a right click at the point, as a real one; gives the entries of the menu it opens
                        if (MapPoint(interfaceManager, float.Parse(parts[2], CultureInfo.InvariantCulture),
                                float.Parse(parts[3], CultureInfo.InvariantCulture)) is not { } menuPoint) {
                            Write(resources, root, id, Error("no default map"));
                            break;
                        }

                        var menu = systems.GetEntitySystem<MouseInputSystem>().ContextMenu;
                        menu.CloseAll();
                        interfaceManager.DefaultMap!.MouseButtonAt(menuPoint.Relative, menuPoint.Global, true, right: true);
                        Write(resources, root, id, new() {
                            ["open"] = menu.Visible,
                            ["items"] = menu.Visible ? menu.ItemNames().ConvertAll(n => (object?)n) : new List<object?>(),
                            ["icons"] = menu.Visible ? menu.ItemIcons().ConvertAll(n => (object?)n) : new List<object?>(),
                            ["x"] = menu.GlobalPixelPosition.X, ["y"] = menu.GlobalPixelPosition.Y,
                            ["w"] = menu.PixelSize.X, ["h"] = menu.PixelSize.Y
                        });
                        break;
                    }
                    case "mouse": {
                        // mouse X Y left|right|middle: a button press and release at the map point, through the input
                        // manager as an OS mouse button (open menus and other modals see it first)
                        if (MapPoint(interfaceManager, float.Parse(parts[2], CultureInfo.InvariantCulture),
                                float.Parse(parts[3], CultureInfo.InvariantCulture)) is not { } mousePoint) {
                            Write(resources, root, id, Error("no default map"));
                            break;
                        }

                        // (mouse X Y left|right shift|ctrl|alt ...: those keys held down during the click)
                        var input = IoCManager.Resolve<Robust.Client.Input.IInputManager>();
                        var key = parts[4] switch {
                            "right" => Robust.Client.Input.Keyboard.Key.MouseRight,
                            "middle" => Robust.Client.Input.Keyboard.Key.MouseMiddle,
                            _ => Robust.Client.Input.Keyboard.Key.MouseLeft
                        };
                        var held = new List<Robust.Client.Input.Keyboard.Key>();
                        foreach (var mod in parts[5..]) {
                            held.Add(mod switch {
                                "shift" => Robust.Client.Input.Keyboard.Key.Shift,
                                "ctrl" => Robust.Client.Input.Keyboard.Key.Control,
                                _ => Robust.Client.Input.Keyboard.Key.Alt
                            });
                        }

                        input.TestMousePosition = mousePoint.Global;
                        try {
                            foreach (var mod in held)
                                input.KeyDown(new Robust.Client.Input.KeyEventArgs(mod, false, false, false, false, false, 0));
                            input.KeyDown(new Robust.Client.Input.KeyEventArgs(key, false, false, false, false, false, 0));
                            input.KeyUp(new Robust.Client.Input.KeyEventArgs(key, false, false, false, false, false, 0));
                            foreach (var mod in held)
                                input.KeyUp(new Robust.Client.Input.KeyEventArgs(mod, false, false, false, false, false, 0));
                        } finally {
                            input.TestMousePosition = null;
                        }

                        Write(resources, root, id, new() { ["done"] = "mouse" });
                        break;
                    }
                    case "busy": {
                        // busy MS: the game thread works MS ms without a break (a long frame)
                        var busyMs = double.Parse(parts[2], CultureInfo.InvariantCulture);
                        var busyClock = System.Diagnostics.Stopwatch.StartNew();
                        var busySink = 0L;
                        while (busyClock.Elapsed.TotalMilliseconds < busyMs)
                            busySink++;
                        Write(resources, root, id, new() { ["loops"] = busySink });
                        break;
                    }
                    case "cefguards": {
                        // cefguards on|off|get: off = the browser's handlers do their game work on the browser's own
                        // thread (web.cef_thread), as unguarded code would (test of the guards)
                        if (parts.Length > 2 && parts[2] != "get") {
                            var guardsOff = parts[2] == "off";
                            Robust.Client.WebView.WebViewControl.GuardsOffForTests = guardsOff;
                            Controls.ControlBrowser.CefGuardsOff = guardsOff;
                        }

                        Write(resources, root, id, new() {
                            ["threaded"] = Robust.Client.WebView.WebViewControl.BrowserThreaded,
                            ["guards_off"] = Controls.ControlBrowser.CefGuardsOff,
                            ["off_thread"] = Controls.ControlBrowser.OffThreadNavigations +
                                             Robust.Client.WebView.WebViewControl.OffThreadCallsForTests
                        });
                        break;
                    }
                    case "filedialog": {
                        // filedialog PATH|cancel|off|get: a page's file dialog picks PATH, no OS dialog (cancel: each
                        // dialog cancelled, as before; off: the real dialog)
                        if (parts.Length > 2 && parts[2] != "get") {
                            string? dialogPath = parts[2];
                            if (parts[2] == "off")
                                dialogPath = null;
                            else if (parts[2] == "cancel")
                                dialogPath = "";
                            Robust.Client.WebView.WebViewControl.FileDialogPathForTests = dialogPath;
                        }

                        Write(resources, root, id, new() {
                            ["path"] = Robust.Client.WebView.WebViewControl.FileDialogPathForTests ?? "",
                            ["dialogs"] = Robust.Client.WebView.WebViewControl.FileDialogsForTests
                        });
                        break;
                    }
                    case "uploadpick": {
                        // uploadpick FILE[;FILE...]|cancel|off|get [nolimit]
                        // Answers the next file prompts with these files from the client's data folder, then cancels.
                        // "off" brings back the real dialog. "nolimit" skips the client's size check.
                        if (parts.Length > 2 && parts[2] != "get") {
                            FileUploads.TestNoLimit = parts.Length > 3 && parts[3] == "nolimit";
                            _uploadPicks.Clear();
                            if (parts[2] != "cancel" && parts[2] != "off") {
                                foreach (var pick in parts[2].Split(';'))
                                    _uploadPicks.Enqueue(pick);
                            }

                            FileUploads.TestDialog = parts[2] == "off" ? null : filters => {
                                _uploadFilters.Add(filters == null ? "*" : string.Join(' ', filters.Groups[0].Extensions));
                                return _uploadPicks.TryDequeue(out var pick)
                                    ? (resources.UserData.OpenRead(new ResPath(pick).ToRootedPath()), new ResPath(pick).Filename)
                                    : (null, null);
                            };
                        }

                        Write(resources, root, id, new() { ["filters"] = _uploadFilters });
                        break;
                    }
                    case "clipboard": {
                        // clipboard [TEXT]: sets and returns the fake clipboard used with web.engine_clipboard
                        if (parts.Length > 2)
                            Robust.Client.WebView.WebViewControl.ClipboardForTests = parts[2];
                        Write(resources, root, id, new() {
                            ["text"] = Robust.Client.WebView.WebViewControl.ClipboardForTests
                        });
                        break;
                    }
                    case "quit": {
                        // quit: the client shuts down as by its window's close (browsers closed, CEF shut down)
                        Write(resources, root, id, new() { ["done"] = "quit" });
                        IoCManager.Resolve<IGameController>().Shutdown("test probe quit");
                        break;
                    }
                    case "repaint": {
                        // repaint POPUP: asks the popup's browser for a new frame of the page as it is now
                        if (interfaceManager is not DreamInterfaceManager repaintManager ||
                            !repaintManager.TryGetBrowsePopup(parts[2], out var repaintPopup)) {
                            Write(resources, root, id, Error($"no popup '{parts[2]}'"));
                            break;
                        }

                        repaintPopup.Browser.RepaintPage();
                        Write(resources, root, id, new() { ["paints"] = repaintPopup.Browser.PaintCount });
                        break;
                    }
                    case "hoverat": {
                        // hoverat POPUP X Y: a mouse move (no button) to a point of a browse() popup's page
                        if (interfaceManager is not DreamInterfaceManager hoverManager ||
                            !hoverManager.TryGetBrowsePopup(parts[2], out var hoverPopup) ||
                            hoverPopup.Browser.UIElement.Root?.Window is not { } hoverWindow) {
                            Write(resources, root, id, Error($"no shown popup '{parts[2]}'"));
                            break;
                        }

                        var hoverPos = new ScreenCoordinates(hoverPopup.Browser.UIElement.GlobalPixelPosition + new Vector2(
                            float.Parse(parts[3], CultureInfo.InvariantCulture), float.Parse(parts[4], CultureInfo.InvariantCulture)), hoverWindow.Id);
                        var hoverInput = IoCManager.Resolve<Robust.Client.Input.IInputManager>();
                        hoverInput.TestMousePosition = hoverPos;
                        try {
                            IoCManager.Resolve<Robust.Client.UserInterface.IUserInterfaceManager>().TestMouseMove(hoverPos);
                        } finally {
                            hoverInput.TestMousePosition = null;
                        }

                        Write(resources, root, id, new() { ["done"] = "hoverat" });
                        break;
                    }
                    case "mouseat": {
                        // mouseat TARGET X Y left|right [N]: N presses and releases (a double click is 2) at a point
                        // of a control, through the input manager as OS mouse buttons. TARGET: "prompt:<id>"
                        // (an input()/alert() window, id from prompts.json), a browse() popup id, or a skin
                        // element id. X Y in pixels from the control's top left.
                        Robust.Client.UserInterface.Control? target = null;
                        if (parts[2].StartsWith("prompt:", StringComparison.Ordinal))
                            target = Prompts.PromptTestHook.Find(int.Parse(parts[2].Substring(7), CultureInfo.InvariantCulture));
                        else if (interfaceManager is DreamInterfaceManager atManager && atManager.TryGetBrowsePopup(parts[2], out var atPopup))
                            target = atPopup.Browser.UIElement;
                        else if (parts[2] == "completion")
                            target = Controls.ControlInput.OpenList?.TestListControl;
                        else if (parts[2].StartsWith("menubar:", StringComparison.Ordinal)) // the main window bar's Nth menu
                            target = MenuBarButton(interfaceManager.DefaultWindow?.TestMenuBar, int.Parse(parts[2].Substring(8), CultureInfo.InvariantCulture));
                        else if (interfaceManager.FindElementWithId(parts[2]) is Controls.InterfaceControl atElement)
                            target = atElement.UIElement;

                        if (target?.Root?.Window is not { } atWindow) {
                            Write(resources, root, id, Error($"no shown control '{parts[2]}'"));
                            break;
                        }

                        var atPos = new ScreenCoordinates(target.GlobalPixelPosition + new Vector2(
                            float.Parse(parts[3], CultureInfo.InvariantCulture), float.Parse(parts[4], CultureInfo.InvariantCulture)), atWindow.Id);
                        var atInput = IoCManager.Resolve<Robust.Client.Input.IInputManager>();
                        var atKey = parts[5] == "right" ? Robust.Client.Input.Keyboard.Key.MouseRight : Robust.Client.Input.Keyboard.Key.MouseLeft;
                        var presses = parts.Length > 6 ? int.Parse(parts[6], CultureInfo.InvariantCulture) : 1;
                        atInput.TestMousePosition = atPos;
                        try {
                            for (var n = 0; n < presses; n++) {
                                atInput.KeyDown(new Robust.Client.Input.KeyEventArgs(atKey, false, false, false, false, false, 0));
                                atInput.KeyUp(new Robust.Client.Input.KeyEventArgs(atKey, false, false, false, false, false, 0));
                            }
                        } finally {
                            atInput.TestMousePosition = null;
                        }

                        Write(resources, root, id, new() { ["done"] = "mouseat" });
                        break;
                    }
                    case "mousepos": {
                        // mousepos X Y: the mouse stays at that pixel of the main window (no buttons) until "mousepos off"
                        var posInput = IoCManager.Resolve<Robust.Client.Input.IInputManager>();
                        posInput.TestMousePosition = parts[2] == "off" ? null : new ScreenCoordinates(new Vector2(
                            float.Parse(parts[2], CultureInfo.InvariantCulture), float.Parse(parts[3], CultureInfo.InvariantCulture)),
                            IoCManager.Resolve<IClyde>().MainWindow.Id);
                        Write(resources, root, id, new() { ["done"] = "mousepos" });
                        break;
                    }
                    case "mousemove": {
                        // mousemove X Y: moves the mouse to that map point like the OS would, until "mousepos off".
                        // Use keydown/keyup MouseLeft to hold a button.
                        if (MapPoint(interfaceManager, float.Parse(parts[2], CultureInfo.InvariantCulture),
                                float.Parse(parts[3], CultureInfo.InvariantCulture)) is not { } movePoint) {
                            Write(resources, root, id, Error("no default map"));
                            break;
                        }

                        IoCManager.Resolve<Robust.Client.Input.IInputManager>().TestMousePosition = movePoint.Global;
                        IoCManager.Resolve<Robust.Client.UserInterface.IUserInterfaceManager>().TestMouseMove(movePoint.Global);
                        Write(resources, root, id, new() { ["done"] = "mousemove" });
                        break;
                    }
                    case "popupresize": {
                        // popupresize NAME W H: a browse() popup's edge drag to that size (UI units, title bar included)
                        if (interfaceManager is DreamInterfaceManager rsManager && rsManager.TryGetBrowsePopup(parts[2], out var rsPopup)) {
                            rsPopup.TestResize(new Vector2(float.Parse(parts[3], CultureInfo.InvariantCulture), float.Parse(parts[4], CultureInfo.InvariantCulture)));
                            Write(resources, root, id, new() { ["done"] = "popupresize" });
                        } else {
                            Write(resources, root, id, Error($"no popup '{parts[2]}'"));
                        }

                        break;
                    }
                    case "window_focus": {
                        // window_focus true|false: the main window gains or loses focus, as the OS event (next frame)
                        var clyde = IoCManager.Resolve<IClyde>();
                        clyde.TestWindowFocus(clyde.MainWindow, bool.Parse(parts[2]));
                        Write(resources, root, id, new() { ["done"] = "window_focus" });
                        break;
                    }
                    case "oswindows": {
                        // Each OS window: title, OS size (px), shown, the size of its UI root and of the root's children
                        // in_client: skin windows drawn inside the main window (UI-38: main window fullscreen)
                        // title_bars: separate skin windows with the OS's title bar
                        var inClient = new List<object?>();
                        var titleBars = new List<object?>();
                        foreach (var (name, skinWindow) in interfaceManager.Windows) {
                            if (skinWindow.InClient)
                                inClient.Add(name);
                            if (skinWindow.HasOsTitleBar)
                                titleBars.Add(name);
                        }

                        Write(resources, root, id, new() {
                            ["windows"] = ClientStateDump.OsWindows(), ["in_client"] = inClient, ["title_bars"] = titleBars,
                            ["fullscreen"] = (interfaceManager as DreamInterfaceManager)?.MainFullscreen ?? false
                        });
                        break;
                    }
                    case "state":
                        // The bug report's state dump
                        Write(resources, root, id, ClientStateDump.Collect((DreamInterfaceManager)interfaceManager, null, false));
                        break;
                    case "keycombo": {
                        // keycombo KEY [ctrl] [shift] [alt]: modifiers down, the key down and up, modifiers up, through
                        // the input manager as OS key events (KEY: a Keyboard.Key name, "F12")
                        var comboInput = IoCManager.Resolve<Robust.Client.Input.IInputManager>();
                        var comboKey = Enum.Parse<Robust.Client.Input.Keyboard.Key>(parts[2]);
                        var mods = new HashSet<string>(parts[3..]);
                        bool ctrl = mods.Contains("ctrl"), shift = mods.Contains("shift"), alt = mods.Contains("alt");
                        var held = new List<Robust.Client.Input.Keyboard.Key>();
                        if (ctrl)
                            held.Add(Robust.Client.Input.Keyboard.Key.Control);
                        if (shift)
                            held.Add(Robust.Client.Input.Keyboard.Key.Shift);
                        if (alt)
                            held.Add(Robust.Client.Input.Keyboard.Key.Alt);
                        foreach (var mod in held)
                            comboInput.KeyDown(new Robust.Client.Input.KeyEventArgs(mod, false, alt, ctrl, shift, false, 0));
                        var downArgs = new Robust.Client.Input.KeyEventArgs(comboKey, false, alt, ctrl, shift, false, 0);
                        comboInput.KeyDown(downArgs);
                        comboInput.KeyUp(new Robust.Client.Input.KeyEventArgs(comboKey, false, alt, ctrl, shift, false, 0));
                        for (var m = held.Count - 1; m >= 0; m--)
                            comboInput.KeyUp(new Robust.Client.Input.KeyEventArgs(held[m], false, alt, ctrl, shift, false, 0));
                        Write(resources, root, id, new() { ["done"] = "keycombo", ["handled"] = downArgs.Handled });
                        break;
                    }
                    case "keydown":
                    case "keyup": {
                        // keydown|keyup KEY: only the press or only the release, as an OS key event (a held key)
                        var holdInput = IoCManager.Resolve<Robust.Client.Input.IInputManager>();
                        var holdArgs = new Robust.Client.Input.KeyEventArgs(Enum.Parse<Robust.Client.Input.Keyboard.Key>(parts[2]),
                            false, false, false, false, false, 0);
                        if (command == "keydown")
                            holdInput.KeyDown(holdArgs);
                        else
                            holdInput.KeyUp(holdArgs);
                        Write(resources, root, id, new() { ["done"] = command });
                        break;
                    }
                    case "clientinfo": {
                        // Client info messages received, and the values of the last one
                        var info = (DreamInterfaceManager)interfaceManager;
                        Write(resources, root, id, new() {
                            ["received"] = info.ClientInfoReceived, ["cursor"] = info.CursorResource,
                            ["popups"] = info.ShowPopupMenus, ["fps"] = info.ClientFps ?? -1,
                            ["view"] = info.View.Width + "x" + info.View.Height,
                            ["cursor_hotspot"] = info.Cursors?.BaseHotspot is { } hot ? $"{hot.X},{hot.Y}" : null
                        });
                        break;
                    }
                    case "bugreports": {
                        // Bug reports written, refused (sent by the server or a page) and held back (10 s limit)
                        var reporter = ((DreamInterfaceManager)interfaceManager).BugReporter;
                        Write(resources, root, id, new() {
                            ["made"] = reporter.Made, ["refused"] = reporter.Refused, ["held"] = reporter.Held
                        });
                        break;
                    }
                    case "sysmenu":
                        // The main window's system menu entries, as the OS has them (Windows; empty elsewhere)
                        Write(resources, root, id, new() {
                            ["items"] = new List<object?>(IoCManager.Resolve<IClyde>().MainWindow.TestSystemMenuItems())
                        });
                        break;
                    case "sysmenu_select":
                        // sysmenu_select TEXT: the OS message of a pick of that entry (WM_SYSCOMMAND), no mouse
                        Write(resources, root, id, new() {
                            ["sent"] = IoCManager.Resolve<IClyde>().MainWindow.TestSystemMenuSelect(parts[2])
                        });
                        break;
                    case "menubar": {
                        // The main window's menu bar as drawn: each menu "Title" with its entries; a submenu is
                        // "Text>" then its entries one level in ("  "), "-" a separator, "(off) " a disabled entry
                        var bar = interfaceManager.DefaultWindow?.TestMenuBar;
                        var menus = new List<object?>();
                        void AddEntries(List<object?> into, IEnumerable<Robust.Client.UserInterface.Controls.MenuBar.MenuEntry> entries, string indent) {
                            foreach (var entry in entries) {
                                switch (entry) {
                                    case Robust.Client.UserInterface.Controls.MenuBar.MenuButton b:
                                        into.Add(indent + (b.Disabled ? "(off) " : string.Empty) + b.Text);
                                        break;
                                    case Robust.Client.UserInterface.Controls.MenuBar.SubMenu s:
                                        into.Add(indent + s.Text + ">");
                                        AddEntries(into, s.Entries, indent + "  ");
                                        break;
                                    default:
                                        into.Add(indent + "-");
                                        break;
                                }
                            }
                        }

                        if (bar != null) {
                            foreach (var m in bar.Menus) {
                                var entries = new List<object?>();
                                AddEntries(entries, m.Entries, string.Empty);
                                menus.Add(new Dictionary<string, object?> { ["title"] = m.Title, ["entries"] = entries });
                            }
                        }

                        Write(resources, root, id, new() { ["shown"] = bar != null, ["menus"] = menus, ["open"] = bar?.IsMenuOpen ?? false });
                        break;
                    }
                    case "odpopup": {
                        // odpopup [open|close]: the OpenDream dropdown (Ctrl+Shift+F11) is open, its entries as
                        // menubar gives them; insystemmenu: the title bar menu holds the entries
                        // (odpopup nosys|sys: act as on an OS with no title bar menu, or not)
                        var odMenu = ((DreamInterfaceManager)interfaceManager).OpenDreamMenu;
                        if (parts.Length > 2 && parts[2] == "open")
                            odMenu.OpenPopup();
                        else if (parts.Length > 2 && parts[2] == "close")
                            odMenu.ClosePopup();
                        else if (parts.Length > 2 && parts[2] is "nosys" or "sys") {
                            SetSwitch("OpenDreamMenu.TestNoSystemMenu", OpenDreamMenu.TestNoSystemMenu, v => OpenDreamMenu.TestNoSystemMenu = v, parts[2] == "nosys");
                            odMenu.MarkDirty();
                        }
                        var (popupOpen, popupEntries) = odMenu.TestPopup();
                        var listed = new List<object?>();
                        void AddPopupEntries(IEnumerable<Robust.Client.UserInterface.Controls.MenuBar.MenuEntry> entries, string indent) {
                            foreach (var entry in entries) {
                                if (entry is Robust.Client.UserInterface.Controls.MenuBar.MenuButton b)
                                    listed.Add(indent + (b.Disabled ? "(off) " : string.Empty) + b.Text);
                                else if (entry is Robust.Client.UserInterface.Controls.MenuBar.SubMenu s) {
                                    listed.Add(indent + s.Text + ">");
                                    AddPopupEntries(s.Entries, indent + "  ");
                                } else
                                    listed.Add(indent + "-");
                            }
                        }

                        AddPopupEntries(popupEntries, string.Empty);
                        Write(resources, root, id, new() {
                            ["open"] = popupOpen, ["entries"] = listed, ["insystemmenu"] = odMenu.InSystemMenu
                        });
                        break;
                    }
                    case "menupress": {
                        // menupress ID: the user picks that menu element (as a click on it), no mouse
                        if (interfaceManager.FindElementWithId(parts[2]) is InterfaceMenu.MenuElement pressed) {
                            pressed.Press();
                            Write(resources, root, id, new() { ["done"] = "menupress" });
                        } else {
                            Write(resources, root, id, Error("no such menu element"));
                        }

                        break;
                    }
                    case "fullscreen":
                        // The main window's is-fullscreen as the client took it, and the engine's window mode
                        Write(resources, root, id, new() {
                            ["fullscreen"] = ((DreamInterfaceManager)interfaceManager).MainFullscreen,
                            ["windowmode"] = cfg.GetCVar(Robust.Shared.CVars.DisplayWindowMode)
                        });
                        break;
                    case "skinrects": {
                        // Each skin window and control: in the UI tree, shown, place in its OS window and size (px)
                        var rects = new List<object?>();
                        void AddRect(string name, Robust.Client.UserInterface.Control c) {
                            var pos = c.GlobalPixelPosition;
                            rects.Add($"{name} tree={c.IsInsideTree} vis={c.VisibleInTree} at={pos.X},{pos.Y} size={c.PixelWidth}x{c.PixelHeight}");
                        }

                        foreach (var (windowId, window) in interfaceManager.Windows) {
                            AddRect(windowId, window.UIElement);
                            foreach (var control in window.ChildControls) {
                                AddRect($"{windowId}.{control.Id}", control.UIElement);
                                // A map: the box its picture is drawn in, in the control (zoom, letterbox)
                                if (control is Controls.ControlMap { Viewport: { } viewport }) {
                                    var box = viewport.GetDrawBox();
                                    rects.Add($"{windowId}.{control.Id}.draw at={box.Left},{box.Top} size={box.Width}x{box.Height}");
                                }
                            }
                        }

                        Write(resources, root, id, new() { ["rects"] = rects });
                        break;
                    }
                    case "infotabs": {
                        // Each info control's tabs: "title<TAB>missing=U+XXXX,..." (code points with no glyph)
                        var tabs = new List<object?>();
                        foreach (var window in interfaceManager.Windows.Values) {
                            foreach (var control in window.ChildControls) {
                                if (control is Controls.ControlInfo info)
                                    tabs.AddRange(info.TestTabs());
                            }
                        }

                        Write(resources, root, id, new() { ["tabs"] = tabs });
                        break;
                    }
                    case "context_item": {
                        // context_item N: point at entry N of the open menu; gives the verbs of its submenu
                        var verbs = systems.GetEntitySystem<MouseInputSystem>().ContextMenu
                            .ActivateItem(int.Parse(parts[2], CultureInfo.InvariantCulture));
                        Write(resources, root, id, verbs == null
                            ? Error("no such entry")
                            : new() { ["verbs"] = verbs.ConvertAll(n => (object?)n) });
                        break;
                    }
                    case "command":
                        // command TEXT: run a client command as if typed (".winset map.right-click=false")
                        interfaceManager.RunCommand(string.Join('\t', parts[2..]));
                        Write(resources, root, id, new() { ["done"] = "command" });
                        break;
                    case "cvar":
                        // cvar NAME VALUE: set a client cvar (opendream.debug_plane N shows one plane)
                        var cvarType = cfg.GetCVarType(parts[2]);
                        if (!_cvarStart.ContainsKey(parts[2]))
                            _cvarStart[parts[2]] = cfg.GetCVar<object>(parts[2]);
                        cfg.SetCVar(parts[2], cvarType == typeof(int) ? int.Parse(parts[3], CultureInfo.InvariantCulture)
                            : cvarType == typeof(float) ? float.Parse(parts[3], CultureInfo.InvariantCulture)
                            : cvarType == typeof(bool) ? bool.Parse(parts[3]) : parts[3]);
                        Write(resources, root, id, new() { ["done"] = "cvar" });
                        break;
                    case "getcvar":
                        // getcvar NAME: a client cvar's value as text
                        Write(resources, root, id, new() { ["value"] = cfg.GetCVar<object>(parts[2])?.ToString() });
                        break;
                    case "lights":
                        // Every engine light entity and light layer (DreamViewOverlay.ProbeLights)
                        if (!overlayManager.TryGetOverlay<DreamViewOverlay>(out var lightsOverlay)) {
                            Write(resources, root, id, Error("no map overlay"));
                            break;
                        }

                        Write(resources, root, id, new() { ["lines"] = lightsOverlay.ProbeLights() });
                        break;
                    case "tiles":
                        // Tile visibility around the eye, north row first: @ eye, . seen, # seen opaque,
                        // % hidden opaque, space hidden, ? no tile
                        if (!overlayManager.TryGetOverlay<DreamViewOverlay>(out var tilesOverlay)) {
                            Write(resources, root, id, Error("no map overlay"));
                            break;
                        }

                        Write(resources, root, id, new() {
                            ["rows"] = tilesOverlay.ProbeTileRows().ConvertAll(r => (object?)r),
                            ["opaque"] = tilesOverlay.ProbeOpaqueEntities.ConvertAll(r => (object?)r)
                        });
                        break;
                    case "mainmenu": {
                        // mainmenu [ADDRESS [NAME]]: returns the connect screen's state and text boxes.
                        // With ADDRESS it fills them in and connects like the Connect button.
                        var state = IoCManager.Resolve<Robust.Client.State.IStateManager>().CurrentState;
                        if (state is not OpenDreamClient.States.MainMenu.MainMenuState menu) {
                            Write(resources, root, id, new() { ["state"] = state?.GetType().Name });
                            break;
                        }

                        if (parts.Length > 2)
                            menu.TestConnect(parts[2], parts.Length > 3 ? parts[3] : null);
                        Write(resources, root, id, new() { ["state"] = "MainMenuState", ["address"] = menu.TestAddress, ["name"] = menu.TestName });
                        break;
                    }
                    case "disconnect":
                        // One client for many test scenes (odh.py scene --reuse): leave the old scene's server
                        IoCManager.Resolve<IBaseClient>().DisconnectFromServer("next test scene");
                        Write(resources, root, id, new() { ["done"] = "disconnect" });
                        break;
                    case "connect": {
                        // connect PORT: join the next scene's server on this machine
                        var client = IoCManager.Resolve<IBaseClient>();
                        if (client.RunLevel >= ClientRunLevel.Connecting) {
                            Write(resources, root, id, Error($"still {client.RunLevel}"));
                            break;
                        }

                        FramesDrawn = 0;
                        FramesNoScreen = 0;
                        EarlySourceReads = 0;
                        ForeignSourceReads = 0;
                        FramesForeignSource = 0;
                        client.ConnectToServer("127.0.0.1", ushort.Parse(parts[2], CultureInfo.InvariantCulture));
                        Write(resources, root, id, new() { ["done"] = "connect" });
                        break;
                    }
                    case "login": {
                        // login [send USER PASSWORD|trust|logout ADDRESS]: the main menu's login state
                        var logins = IoCManager.Resolve<OpenDreamClient.Login.LoginManager>();
                        var menu = IoCManager.Resolve<Robust.Client.State.IStateManager>().CurrentState as OpenDreamClient.States.MainMenu.MainMenuState;
                        if (parts.Length > 2 && parts[2] == "trust")
                            logins.TrustNewKey();
                        else if (parts.Length > 3 && parts[2] == "logout")
                            logins.LogOut(parts[3]);
                        else if (parts.Length > 4 && menu != null)
                            menu.TestLogin(parts[3], parts[4]);
                        Write(resources, root, id, new() {
                            ["menu"] = menu != null, ["asking"] = logins.Asking, ["key_changed"] = logins.KeyChanged, ["address"] = logins.AskedAddress,
                            ["user"] = logins.AskedUser, ["fingerprint"] = logins.Fingerprint, ["retries"] = logins.Retries,
                            ["overflow"] = menu?.TestOverflow().ConvertAll(s => (object?)s),
                            ["message"] = OpenDreamClient.States.MainMenu.MainMenuState.LastMessage
                        });
                        break;
                    }
                    case "status": {
                        var status = new Dictionary<string, object?> {
                            ["runlevel"] = IoCManager.Resolve<IBaseClient>().RunLevel.ToString(), ["frames"] = FramesDrawn,
                            ["connects"] = Connects,
                            // Why the last join failed or the server let go, as the main menu showed it
                            ["menu_message"] = OpenDreamClient.States.MainMenu.MainMenuState.LastMessage,
                            // Map frames drawn in full and frames that showed the last image again (since start)
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered, ["frames_held"] = DreamViewOverlay.FramesHeld,
                            // The same for second map controls (all of them)
                            ["map_frames_rendered"] = DreamViewOverlay.MapControlFramesRendered, ["map_frames_held"] = DreamViewOverlay.MapControlFramesHeld,
                            // Draw work of map frames (since start): sprites, render target rents, bilinear copies, full renders
                            ["sprites_drawn"] = DreamViewOverlay.SpritesDrawn, ["rt_rents"] = RenderTargetPool.Rents,
                            ["smooth_passes"] = DreamViewOverlay.SmoothPasses, ["full_renders"] = DreamViewOverlay.FullRenders, ["float_order_lists"] = DreamViewOverlay.FloatOrderLists,
                            ["animated_looks"] = DreamIcon.AnimatedLooksMade, ["animated_copies"] = DreamIcon.AnimatedLookCopies, ["animated_looks_kept"] = DreamIcon.AnimatedLooksKept,
                            ["param_shaders_made"] = DreamViewOverlay.ParamShadersMade, ["param_shader_hits"] = DreamViewOverlay.ParamShaderHits,
                            ["icon_updates"] = DreamIcon.IconUpdates, ["overlay_icons_made"] = DreamIcon.OverlayIconsMade,
                            ["kt_lists"] = RendererMetaData.GroupListsMade, ["hold_keys"] = DreamViewOverlay.HoldKeysMade, ["hold_keys_skipped"] = DreamViewOverlay.HoldKeysSkipped,
                            ["sprite_cache_hits"] = DreamViewOverlay.SpriteCacheHits, ["sprite_cache_misses"] = DreamViewOverlay.SpriteCacheMisses, ["sprite_cache_refreshes"] = DreamViewOverlay.SpriteCacheRefreshes,
                            ["sprite_cache_changed_looks"] = DreamViewOverlay.ChangedLooks, ["sprite_cache_changed_roots"] = DreamViewOverlay.ChangedRoots, ["sprite_cache_refreshed_sprites"] = DreamViewOverlay.RefreshedSprites, ["sprite_cache_refresh_ms"] = DreamViewOverlay.RefreshTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency, ["sprite_cache_stores"] = DreamViewOverlay.SpriteCacheStores,
                            ["sprite_cache_skip_images"] = DreamViewOverlay.SpriteCacheSkips[0], ["sprite_cache_skip_particles"] = DreamViewOverlay.SpriteCacheSkips[1],
                            ["sprite_cache_skip_vis"] = DreamViewOverlay.SpriteCacheSkips[2], ["sprite_cache_skip_rt"] = DreamViewOverlay.SpriteCacheSkips[3],
                            ["sprite_cache_skip_made"] = DreamViewOverlay.SpriteCacheSkips[4],
                            ["sprite_cache_drawn_targets"] = DreamViewOverlay.KeptDrawnTargets,
                            ["turf_cache_hits"] = DreamViewOverlay.TurfCacheHits, ["turf_cache_misses"] = DreamViewOverlay.TurfCacheMisses,
                            ["turf_cache_stores"] = DreamViewOverlay.TurfCacheStores,
                            ["kept_sort_frames"] = DreamViewOverlay.KeptSortFrames, ["kept_sort_full"] = DreamViewOverlay.KeptSortFull,
                            ["kept_sort_placed"] = DreamViewOverlay.KeptSortPlaced, ["kept_sort_loose"] = DreamViewOverlay.KeptSortLoose,
                            ["kept_sort_moved"] = DreamViewOverlay.KeptSortMoved,
                            ["kt_draws"] = DreamViewOverlay.KeepTogetherDraws, ["kt_groups"] = DreamViewOverlay.KeepTogetherGroups, ["kt_members"] = DreamViewOverlay.KeepTogetherMembers, ["anim_reads"] = DreamIcon.AnimationReads, ["anim_reads_multi"] = DreamIcon.AnimationReadsMulti,
                            ["sort_ms"] = DreamViewOverlay.SortTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                            ["place_ms"] = DreamViewOverlay.PlaceTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                            ["kt_prep_ms"] = DreamViewOverlay.KtPrepTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                            ["gc0"] = Robust.Shared.Timing.LoopStats.GcCount(0), ["gc1"] = Robust.Shared.Timing.LoopStats.GcCount(1),
                            ["gc2"] = Robust.Shared.Timing.LoopStats.GcCount(2),
                            ["main_alloc_bytes"] = Robust.Shared.Timing.LoopStats.ThreadAllocatedBytes,
                            ["maptext_draws"] = DreamViewOverlay.MaptextDraws,
                            ["vis_turfs"] = DreamViewOverlay.VisTurfsDrawn, ["vis_turf_lists_made"] = DreamViewOverlay.VisTurfListsMade,
                            ["planes_made"] = DreamViewOverlay.PlanesMade,
                            // PERF-11: engine light field builds (since start), sources and ms of the last build
                            ["light_builds"] = DreamViewOverlay.EngineLightBuilds, ["light_sources"] = DreamViewOverlay.EngineLightSources,
                            ["light_build_ms"] = DreamViewOverlay.EngineLightBuildMs, ["light_check_ms"] = DreamViewOverlay.EngineLightCheckMs,
                            ["light_layers"] = DreamViewOverlay.EngineLightLayers,
                            ["light_dynamic"] = DreamViewOverlay.DynamicLightsDrawn, ["light_dynamic_walls"] = DreamViewOverlay.DynamicWallLayers,
                            ["light_scans"] = DreamViewOverlay.LightScans, ["light_part_scans"] = DreamViewOverlay.LightPartScans, ["light_scan_diffs"] = DreamViewOverlay.LightScanDiffs, ["light_pixel_sources"] = DreamViewOverlay.LightPixelSources, ["ray_sight_grids"] = DreamViewOverlay.RaySightGrids, ["ray_pose_lag"] = DreamViewOverlay.RaySightPoseLag, ["byond_cells"] = DreamViewOverlay.ByondCellsLast, ["fov_drawn"] = DreamViewOverlay.FovDrawn, ["fov_eye"] = DreamViewOverlay.FovEyeText, ["lights14"] = DreamViewOverlay.Lights14Drawn, ["light_source_builds"] = DreamViewOverlay.LightSourceBuilds,
                            ["bloom_glows"] = DreamViewOverlay.BloomGlows, ["light_fill_passes"] = DreamViewOverlay.ShadowFillPasses,["light_states"] = ClientEngineLightSystem.StatesApplied,
                            ["light_animated"] = DreamViewOverlay.AnimatedLights,
                            ["light_seen_builds"] = DreamViewOverlay.LightSeenBuilds, ["light_seen_checks"] = DreamViewOverlay.LightSeenChecks,
                            ["light_seen_diffs"] = DreamViewOverlay.LightSeenDiffs, ["light_cross_builds"] = DreamViewOverlay.LightCrossBuilds,
                            ["light_other_lookups"] = DreamViewOverlay.LightOtherLookups, ["light_other_samples"] = DreamViewOverlay.LightOtherSamples,
                            ["light_fades"] = DreamViewOverlay.LightFades, ["light_fading"] = DreamViewOverlay.LightFading,
                            ["light_textures_made"] = DreamViewOverlay.LightTexturesMade, ["light_atlas_blocks"] = DreamViewOverlay.LightAtlasBlocks,
                            // TG-45: frames whose drawn view reached past the tiles taken for sight, and the most px
                            ["edge_gap_frames"] = DreamViewOverlay.EdgeGapFrames, ["edge_gap_max_px"] = DreamViewOverlay.EdgeGapMaxPx,
                            ["glide_pad_frames"] = DreamViewOverlay.GlidePadFrames,
                            ["walk_late_steps"] = AtomGlideSystem.LateSteps,
                            ["area_sprites"] = DreamViewOverlay.ProbeAreaSprites,
                            ["visibility_bounds"] = DMISpriteSystem.VisibilityBounds, ["visibility_quick"] = DMISpriteSystem.VisibilityQuick, ["place_spans"] = DreamViewOverlay.PlaceSpans, ["place_reorders"] = DreamViewOverlay.PlaceReorders, ["place_rows"] = DreamViewOverlay.PlaceRows, ["place_pairs"] = DreamViewOverlay.PlacePairs, ["place_windows"] = DreamViewOverlay.PlaceWindows, ["place_bigs"] = DreamViewOverlay.PlaceBigs, ["place_queries"] = DreamViewOverlay.PlaceQueries, ["place_calls"] = DreamViewOverlay.PlaceCalls, ["place_sprites"] = DreamViewOverlay.PlaceSprites,
                            ["resource_callbacks"] = IoCManager.Resolve<OpenDreamClient.Resources.IDreamResourceManager>().CountUpdateCallbacks(),
                            ["view_overlays"] = CountViewOverlays(),
                            ["frames_waiting_appearance"] = FramesWaitingAppearance,
                            ["frames_no_screen"] = FramesNoScreen, ["last_no_screen"] = LastNoScreen, ["last_map_turn"] = LastMapTurn, ["camera_easing"] = CameraEasing,
                            ["early_source_reads"] = EarlySourceReads, ["foreign_source_reads"] = ForeignSourceReads,
                            ["frames_foreign_source"] = FramesForeignSource, ["last_foreign_source"] = LastForeignSource,
                        };
                        // Frames of the whole window and render targets made (since start), from the engine
                        var clydeStats = IoCManager.Resolve<IClyde>().GetFrameStats(false);
                        status["clyde_frames"] = clydeStats.Frames;
                        status["rt_made"] = clydeStats.RenderTargetsMade;
                        foreach (var (key, value) in ClientStateDump.HeldAnimations(systems))
                            status[key] = value;
                        status["preload"] = PreloadInfo();
                        var (leavesPending, leavesOldest) = PendingLeaves();
                        status["leaves_received"] = _leavesReceived;
                        status["leaves_pending"] = leavesPending;
                        status["leaves_oldest_ticks"] = leavesOldest;
                        Write(resources, root, id, status);
                        if (parts.Length > 2 && parts[2] == "reset")
                            DreamViewOverlay.EdgeGapMaxPx = 0; // status reset: the max starts again
                        break;
                    }
                    case "fetches": {
                        // fetches [FROM]: resource loads that had to wait since connecting
                        // [seconds, id, type, bytes, ms, downloaded, asked the server]
                        var all = IoCManager.Resolve<OpenDreamClient.Resources.IDreamResourceManager>().Fetches;
                        var rows = new List<object?>();
                        for (var i = parts.Length > 2 ? int.Parse(parts[2], CultureInfo.InvariantCulture) : 0; i < all.Count; i++) {
                            var f = all[i];
                            rows.Add(new List<object?> { Math.Round(f.At, 2), f.Id, f.Type, f.Bytes, Math.Round(f.Ms, 1), f.Downloaded, f.Asked });
                        }

                        Write(resources, root, id, new() { ["count"] = all.Count, ["rows"] = rows });
                        break;
                    }
                    case "resetclient": {
                        // A reused scene client between cases: OpenDream menu options back to their start values
                        // (not saved), no bug report note or 10 s wait, no OpenDream dropdown
                        var odManager = (DreamInterfaceManager)interfaceManager;
                        var changed = odManager.OpenDreamMenu.TestResetOptions();
                        var hadNote = odManager.BugReporter.NoteShown;
                        odManager.BugReporter.TestReset();
                        // Cvars a case set through the probe: a test switch left on changed the next cases
                        var cvarsBack = new List<object?>();
                        foreach (var (name, start) in _cvarStart) {
                            if (Equals(cfg.GetCVar<object>(name), start))
                                continue;
                            cfg.SetCVar(name, start);
                            cvarsBack.Add(name);
                        }

                        _cvarStart.Clear();
                        var switchesBack = new List<object?>();
                        foreach (var (name, restore) in _switchStart) {
                            restore();
                            switchesBack.Add(name);
                        }

                        _switchStart.Clear();
                        Write(resources, root, id, new() {
                            ["changed"] = changed, ["note_closed"] = hadNote, ["cvars"] = cvarsBack,
                            ["switches"] = switchesBack
                        });
                        break;
                    }
                    case "clientoptions": {
                        // The OpenDream menu options now, and the bug report note
                        var odManager = (DreamInterfaceManager)interfaceManager;
                        var options = odManager.OpenDreamMenu.TestOptionValues();
                        options["note"] = odManager.BugReporter.NoteShown;
                        Write(resources, root, id, options);
                        break;
                    }
                    case "shortturns":
                        // shortturns on|off: whether short turns also scale up the map with Smooth rotations
                        SetSwitch("DreamViewOverlay.CountShortTurns", DreamViewOverlay.CountShortTurns, v => DreamViewOverlay.CountShortTurns = v, parts[2] == "on");
                        Write(resources, root, id, new() { ["on"] = DreamViewOverlay.CountShortTurns });
                        break;
                    case "mapzoom": {
                        // mapzoom N: the main map's zoom now (0 fits). A winset of zoom shows at the next view change.
                        // MISC-54: a 4K-sized map in a window this PC's screens can hold (the shown part is cut).
                        if (interfaceManager.DefaultMap is not { } zoomMap) {
                            Write(resources, root, id, Error("no map"));
                            break;
                        }

                        zoomMap.Viewport.MapZoom = float.Parse(parts[2], CultureInfo.InvariantCulture);
                        Write(resources, root, id, new() { ["done"] = "mapzoom" });
                        break;
                    }
                    case "perf": {
                        // perf [resetcost]: the performance display (MISC-51): numbers, text, box, its own cost
                        if (PerfDisplay.Instance is not { } perf) {
                            Write(resources, root, id, Error("no performance display"));
                            break;
                        }

                        if (parts.Length > 2 && parts[2] == "resetcost")
                            perf.ProbeResetCost();
                        var perfInfo = perf.ProbeInfo();
                        // Smooth rotations (MISC-54): the main map's scales and plane images drawn at scale
                        perfInfo["viewport_scale"] = DreamViewOverlay.ProbeViewportScale;
                        perfInfo["map_scale"] = DreamViewOverlay.ProbeMapScale;
                        perfInfo["scaled_planes"] = DreamViewOverlay.ProbeScaledPlanes;
                        perfInfo["scaled_frames"] = DreamViewOverlay.ProbeScaledFrames;
                        perfInfo["turned_sprites"] = DreamViewOverlay.ProbeTurnedSprites;
                        perfInfo["turned_example"] = DreamViewOverlay.ProbeTurnedExample;
                        Write(resources, root, id, perfInfo);
                        break;
                    }
                    case "batchbreaks": {
                        // batchbreaks on|detail|off|get: engine draw batches ended by reason, since start (PERF-14)
                        var clyde = IoCManager.Resolve<IClyde>();
                        if (parts.Length > 2 && parts[2] != "get") {
                            SetSwitch("clyde.BatchBreakStats", clyde.BatchBreakStats, v => clyde.BatchBreakStats = v, parts[2] != "off");
                            SetSwitch("clyde.BatchBreakDetail", clyde.BatchBreakDetail, v => clyde.BatchBreakDetail = v, parts[2] == "detail");
                        }

                        var counts = new long[(int)BatchBreakReason.Count];
                        clyde.GetBatchBreaks(counts);
                        var reasons = new Dictionary<string, object?>();
                        for (var i = 0; i < counts.Length; i++)
                            reasons[((BatchBreakReason)i).ToString()] = counts[i];
                        var fs = clyde.GetFrameStats(false);
                        Write(resources, root, id, new() {
                            ["on"] = clyde.BatchBreakStats, ["reasons"] = reasons, ["clyde_frames"] = fs.Frames,
                            ["gl_draws"] = fs.TotalGLDrawCalls, ["batches"] = fs.TotalBatches, ["clyde_draws"] = fs.TotalClydeDrawCalls, ["state_calls"] = fs.TotalBatchStateCalls,
                            ["submit_ms"] = fs.SubmitTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                            ["sprites_drawn"] = DreamViewOverlay.SpritesDrawn, ["frames_rendered"] = DreamViewOverlay.FramesRendered,
                            ["frames_held"] = DreamViewOverlay.FramesHeld
                        });
                        break;
                    }
                    case "rtpass": {
                        // rtpass: render target passes and the GL work they skipped, since start (cvar display.rt_pass_skip)
                        var fs = IoCManager.Resolve<IClyde>().GetFrameStats(false);
                        Write(resources, root, id, new() {
                            ["clyde_frames"] = fs.Frames, ["rt_passes"] = fs.RtPasses, ["ubo_uploads"] = fs.UboUploads,
                            ["ubo_skipped"] = fs.UboSkipped, ["stencil_clears"] = fs.StencilClears,
                            ["stencil_skipped"] = fs.StencilClearsSkipped
                        });
                        break;
                    }
                    case "opmarks": {
                        // opmarks [area on|off] [break on|off]: opaque movables' moves read by area (OpacityMarks, PERF-19)
                        for (var i = 2; i + 1 < parts.Length; i += 2) {
                            if (parts[i] == "area")
                                SetSwitch("OpacityMarks.AreaOff", OpacityMarks.AreaOff, v => OpacityMarks.AreaOff = v, parts[i + 1] == "off");
                            else if (parts[i] == "break")
                                SetSwitch("OpacityMarks.Break", OpacityMarks.Break, v => OpacityMarks.Break = v, parts[i + 1] == "on");
                            else if (parts[i] == "reach")
                                SetSwitch("DreamViewOverlay.MarksByReachOff", DreamViewOverlay.MarksByReachOff, v => DreamViewOverlay.MarksByReachOff = v, parts[i + 1] == "off");
                            else if (parts[i] == "tiles")
                                SetSwitch("OpacityMarks.TilesOff", OpacityMarks.TilesOff, v => OpacityMarks.TilesOff = v, parts[i + 1] == "off");
                            else if (parts[i] == "looks")
                                SetSwitch("OpacityMarks.LooksOff", OpacityMarks.LooksOff, v => OpacityMarks.LooksOff = v, parts[i + 1] == "off");
                            else if (parts[i] == "look")
                                SetSwitch("DMISpriteSystem.LookToMarks", DMISpriteSystem.LookToMarks, v => DMISpriteSystem.LookToMarks = v, parts[i + 1] == "on");
                            else if (parts[i] == "stale")
                                SetSwitch("DreamViewOverlay.MarksStaleBreak", DreamViewOverlay.MarksStaleBreak, v => DreamViewOverlay.MarksStaleBreak = v, parts[i + 1] == "off");
                        }

                        Write(resources, root, id, new() {
                            ["area_off"] = OpacityMarks.AreaOff, ["break"] = OpacityMarks.Break,
                            ["marks"] = OpacityMarks.Added, ["light_scans"] = DreamViewOverlay.LightScans,
                            ["light_builds"] = DreamViewOverlay.EngineLightBuilds,
                            ["sight_calcs"] = DreamViewOverlay.TileVisCalcs,
                            ["recent"] = OpacityMarks.Recent(400).ConvertAll(t => t.X + "," + t.Y)
                        });
                        break;
                    }
                    case "lighttile": {
                        // lighttile Z X Y: the tile kind a level's light layer read (DreamViewOverlay.LightTileKind)
                        var kind = -1;
                        if (parts.Length > 4 && IoCManager.Resolve<IOverlayManager>().TryGetOverlay<DreamViewOverlay>(out var lightView))
                            kind = lightView.LightTileKind(int.Parse(parts[2], CultureInfo.InvariantCulture),
                                int.Parse(parts[3], CultureInfo.InvariantCulture), int.Parse(parts[4], CultureInfo.InvariantCulture));
                        Write(resources, root, id, new() { ["kind"] = kind });
                        break;
                    }
                    case "stenciltest": {
                        // stenciltest run|get: a stencil user after render target passes (DreamViewOverlay.StencilProbe)
                        if (parts.Length > 2 && parts[2] == "run") {
                            DreamViewOverlay.StencilProbeLeftRed = -1;
                            DreamViewOverlay.StencilProbeRightRed = -1;
                            DreamViewOverlay.StencilProbeRequested = true;
                        }

                        Write(resources, root, id, new() {
                            ["runs"] = DreamViewOverlay.StencilProbeRuns, ["left_red"] = DreamViewOverlay.StencilProbeLeftRed,
                            ["right_red"] = DreamViewOverlay.StencilProbeRightRed
                        });
                        break;
                    }
                    case "coloratlas": {
                        // coloratlas on|off|get: colour frames on atlas pages or each in its own target (PERF-14)
                        if (parts.Length > 2 && parts[2] != "get") {
                            SetSwitch("DreamIcon.SharedColorFrames.UseAtlas", DreamIcon.SharedColorFrames.UseAtlas, v => DreamIcon.SharedColorFrames.UseAtlas = v, parts[2] == "on");
                            DreamIcon.SharedColorFrames.Clear();
                            DreamViewOverlay.RequestRedraw();
                        }

                        Write(resources, root, id, new() {
                            ["on"] = DreamIcon.SharedColorFrames.UseAtlas, ["pages_made"] = FrameAtlas.PagesMade,
                            ["frames"] = DreamIcon.SharedColorFrames.Count,
                            ["dmi_pages"] = OpenDreamClient.Resources.ResourceTypes.DmiAtlas.PagesMade,
                            ["dmi_sheets"] = OpenDreamClient.Resources.ResourceTypes.DmiAtlas.SheetsPlaced,
                            ["dmi_texels"] = OpenDreamClient.Resources.ResourceTypes.DmiAtlas.TexelsPlaced, ["dmi_apart"] = OpenDreamClient.Resources.ResourceTypes.DmiAtlas.SheetsApart,
                            ["dmi_upload_ms"] = OpenDreamClient.Resources.ResourceTypes.DMIResource.UploadTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency
                        });
                        break;
                    }
                    case "planepasses": {
                        // planepasses [why on|off]: full-view passes of planes since start, and why planes copy (PERF-16)
                        if (parts.Length > 3 && parts[2] == "why") {
                            SetSwitch("DreamPlane.CountWhy", DreamPlane.CountWhy, v => DreamPlane.CountWhy = v, parts[3] == "on");
                            DreamPlane.CopyWhy.Clear();
                        }

                        var passes = new Dictionary<string, object?>();
                        for (var i = 0; i < DreamPlane.PassNames.Length; i++)
                            passes[DreamPlane.PassNames[i]] = DreamPlane.Passes[i];
                        var why = new Dictionary<string, object?>();
                        foreach (var (k, v) in DreamPlane.CopyWhy)
                            why[k] = v;
                        Write(resources, root, id, new() {
                            ["passes"] = passes, ["copy_why"] = why, ["frames_rendered"] = DreamViewOverlay.FramesRendered,
                            ["frames_held"] = DreamViewOverlay.FramesHeld
                        });
                        break;
                    }
                    case "missreasons": {
                        // missreasons on|off|get [N]: kept sprite list misses by "kind reason | icon_state", top N, and
                        // the map frames drawn since "on" (PERF-47)
                        if (parts.Length > 3 && parts[2] == "empty") {
                            SetSwitch("DreamViewOverlay.KeepEmptyLists", DreamViewOverlay.KeepEmptyLists, v => DreamViewOverlay.KeepEmptyLists = v, parts[3] == "on");
                        } else if (parts.Length > 2 && parts[2] != "get") {
                            SetSwitch("DreamViewOverlay.MissWhyOn", DreamViewOverlay.MissWhyOn, v => DreamViewOverlay.MissWhyOn = v, parts[2] == "on");
                            DreamViewOverlay.MissWhy.Clear();
                            _missWhyFrames = DreamViewOverlay.FramesRendered;
                        }

                        var top = parts.Length > 3 && parts[2] == "get" ? int.Parse(parts[3], CultureInfo.InvariantCulture) : 40;
                        var whyList = new List<KeyValuePair<string, long>>(DreamViewOverlay.MissWhy);
                        whyList.Sort((a, b) => b.Value.CompareTo(a.Value));
                        var whyOut = new List<object?>();
                        for (var i = 0; i < whyList.Count && i < top; i++)
                            whyOut.Add(new List<object?> { whyList[i].Key, whyList[i].Value });
                        Write(resources, root, id, new() {
                            ["on"] = DreamViewOverlay.MissWhyOn, ["frames"] = DreamViewOverlay.FramesRendered - _missWhyFrames,
                            ["top"] = whyOut
                        });
                        break;
                    }
                    case "sightplane": {
                        // sightplane on|off|get: sight shading on od_sight_plane planes, with mask and fade counts
                        if (parts.Length > 2 && parts[2] != "get")
                            SetSwitch("DreamViewOverlay.FadeSightPlane", DreamViewOverlay.FadeSightPlane, v => DreamViewOverlay.FadeSightPlane = v, parts[2] == "on");
                        Write(resources, root, id, new() {
                            ["on"] = DreamViewOverlay.FadeSightPlane, ["masks"] = DreamViewOverlay.FovMasks,
                            ["fades"] = DreamViewOverlay.FovFades, ["frames_rendered"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "levelreaders": {
                        // levelreaders on|off|get: the light readers of a pair of levels kept; sets made and light
                        // field builds since start (PERF-47)
                        if (parts.Length > 2 && parts[2] != "get")
                            SetSwitch("DreamViewOverlay.KeepLevelReaders", DreamViewOverlay.KeepLevelReaders, v => DreamViewOverlay.KeepLevelReaders = v, parts[2] == "on");
                        Write(resources, root, id, new() {
                            ["on"] = DreamViewOverlay.KeepLevelReaders, ["made"] = DreamViewOverlay.LevelReadersMade,
                            ["field_builds"] = DreamViewOverlay.LightStageCounts[3],
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "shipcuts": {
                        // shipcuts [on|off]: see DreamViewOverlay.ShipCuts
                        if (parts.Length > 2)
                            SetSwitch("DreamViewOverlay.ShipCuts", DreamViewOverlay.ShipCuts, v => DreamViewOverlay.ShipCuts = v, parts[2] == "on");
                        Write(resources, root, id, new() { ["on"] = DreamViewOverlay.ShipCuts,
                            ["eye_shifts"] = DreamViewOverlay.EyeShifts, ["eye_frames"] = DreamViewOverlay.EyeShiftFrames });
                        break;
                    }
                    case "levelmemo": {
                        // levelmemo on|off|get: caching of other levels' window bits during a light build
                        if (parts.Length > 2 && parts[2] != "get")
                            SetSwitch("DreamViewOverlay.KeepLevelTiles", DreamViewOverlay.KeepLevelTiles, v => DreamViewOverlay.KeepLevelTiles = v, parts[2] == "on");
                        Write(resources, root, id, new() {
                            ["on"] = DreamViewOverlay.KeepLevelTiles, ["level_tile_reads"] = DreamViewOverlay.LevelTileReads,
                            ["field_builds"] = DreamViewOverlay.LightStageCounts[3],
                            ["level_builds"] = DreamViewOverlay.LightWhy[5],
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "lightlookup": {
                        // lightlookup [keep|verify|order|snap|break on|off]: caching of the light lookups
                        for (var i = 2; i + 1 < parts.Length; i += 2) {
                            var on = parts[i + 1] == "on";
                            if (parts[i] == "keep")
                                SetSwitch("DreamViewOverlay.KeepLookups", DreamViewOverlay.KeepLookups, v => DreamViewOverlay.KeepLookups = v, on);
                            else if (parts[i] == "verify")
                                SetSwitch("DreamViewOverlay.VerifyLookups", DreamViewOverlay.VerifyLookups, v => DreamViewOverlay.VerifyLookups = v, on);
                            else if (parts[i] == "order")
                                SetSwitch("DreamViewOverlay.OrderLookups", DreamViewOverlay.OrderLookups, v => DreamViewOverlay.OrderLookups = v, on);
                            else if (parts[i] == "snap")
                                SetSwitch("DreamViewOverlay.SnapLookupBox", DreamViewOverlay.SnapLookupBox, v => DreamViewOverlay.SnapLookupBox = v, on);
                            else if (parts[i] == "break")
                                SetSwitch("ClientEngineLightSystem.BreakHolderMoves", ClientEngineLightSystem.BreakHolderMoves, v => ClientEngineLightSystem.BreakHolderMoves = v, on);
                        }

                        Write(resources, root, id, new() {
                            ["keep"] = DreamViewOverlay.KeepLookups, ["verify"] = DreamViewOverlay.VerifyLookups,
                            ["order"] = DreamViewOverlay.OrderLookups, ["snap"] = DreamViewOverlay.SnapLookupBox,
                            ["made"] = DreamViewOverlay.LightLookupsMade, ["kept"] = DreamViewOverlay.LightLookupsKept,
                            ["diffs"] = DreamViewOverlay.LightLookupDiffs,
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "lightgather": {
                        // lightgather [keep on|off] [verify on|off]: caching of each light layer's sources
                        for (var i = 2; i + 1 < parts.Length; i += 2) {
                            if (parts[i] == "keep")
                                SetSwitch("DreamViewOverlay.KeepGather", DreamViewOverlay.KeepGather, v => DreamViewOverlay.KeepGather = v, parts[i + 1] == "on");
                            else if (parts[i] == "verify")
                                SetSwitch("DreamViewOverlay.VerifyGather", DreamViewOverlay.VerifyGather, v => DreamViewOverlay.VerifyGather = v, parts[i + 1] == "on");
                        }

                        Write(resources, root, id, new() {
                            ["keep"] = DreamViewOverlay.KeepGather, ["verify"] = DreamViewOverlay.VerifyGather,
                            ["made"] = DreamViewOverlay.LightGatherMade, ["kept"] = DreamViewOverlay.LightGatherKept,
                            ["diffs"] = DreamViewOverlay.LightGatherDiffs,
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "premultcopies": {
                        // premultcopies on|off|get: premultiplied filter shader copies kept / made since start (PERF-47)
                        if (parts.Length > 2 && parts[2] != "get")
                            SetSwitch("ClientAppearanceSystem.KeepPremultCopies", ClientAppearanceSystem.KeepPremultCopies, v => ClientAppearanceSystem.KeepPremultCopies = v, parts[2] == "on");
                        Write(resources, root, id, new() {
                            ["on"] = ClientAppearanceSystem.KeepPremultCopies,
                            ["kept"] = ClientAppearanceSystem.PremultCopiesKept,
                            ["made"] = ClientAppearanceSystem.PremultCopiesMade,
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered,
                            ["main_alloc_bytes"] = Robust.Shared.Timing.LoopStats.ThreadAllocatedBytes
                        });
                        break;
                    }
                    case "shaderboxes": {
                        // shaderboxes on|off|get: shader parameters set again with the same value keep their box
                        // (engine ShaderInstance.KeepEqualBoxes); boxes kept / made since start, and the bytes the
                        // engine light draw allocated (mapsplit lightdraw) since start (PERF-47)
                        if (parts.Length > 2 && parts[2] != "get")
                            SetSwitch("Robust.Client.Graphics.ShaderInstance.KeepEqualBoxes", Robust.Client.Graphics.ShaderInstance.KeepEqualBoxes, v => Robust.Client.Graphics.ShaderInstance.KeepEqualBoxes = v, parts[2] == "on");
                        Write(resources, root, id, new() {
                            ["on"] = Robust.Client.Graphics.ShaderInstance.KeepEqualBoxes,
                            ["kept"] = Robust.Client.Graphics.ShaderInstance.BoxesKept,
                            ["made"] = Robust.Client.Graphics.ShaderInstance.BoxesMade,
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered,
                            ["main_alloc_bytes"] = Robust.Shared.Timing.LoopStats.ThreadAllocatedBytes
                        });
                        break;
                    }
                    case "loopframes": {
                        // loopframes on|off|get: looping frames of the one clock shared between icons in a frame /
                        // worked out, since start (PERF-47)
                        if (parts.Length > 2 && parts[2] != "get")
                            SetSwitch("DreamIcon.ShareLoopFrames", DreamIcon.ShareLoopFrames, v => DreamIcon.ShareLoopFrames = v, parts[2] == "on");
                        Write(resources, root, id, new() {
                            ["on"] = DreamIcon.ShareLoopFrames, ["shared"] = DreamIcon.LoopFramesShared,
                            ["worked"] = DreamIcon.LoopFramesWorked, ["multi_reads"] = DreamIcon.AnimationReadsMulti,
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "drawcuts": {
                        // drawcuts [still|clear on|off]...: toggles the kept sprite fast path and the shared clear
                        // target of empty planes. Counters are since startup.
                        for (var i = 2; i + 1 < parts.Length; i += 2) {
                            if (parts[i] == "still")
                                SetSwitch("DreamViewOverlay.StillDrawOn", DreamViewOverlay.StillDrawOn, v => DreamViewOverlay.StillDrawOn = v, parts[i + 1] == "on");
                            else if (parts[i] == "clear")
                                SetSwitch("DreamViewOverlay.ShareClearOn", DreamViewOverlay.ShareClearOn, v => DreamViewOverlay.ShareClearOn = v, parts[i + 1] == "on");
                        }

                        Write(resources, root, id, new() {
                            ["still"] = DreamViewOverlay.StillDrawOn, ["clear"] = DreamViewOverlay.ShareClearOn,
                            ["still_drawn"] = DreamViewOverlay.StillDrawn, ["empty_clears"] = DreamPlane.Passes[0],
                            ["sprites"] = DreamViewOverlay.SpritesDrawn, ["frames_rendered"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "statememo": {
                        // statememo on|off|get: each icon keeps its parsed icon state (PERF-47); lookups by name since start
                        if (parts.Length > 2 && parts[2] != "get")
                            SetSwitch("DreamIcon.MemoStates", DreamIcon.MemoStates, v => DreamIcon.MemoStates = v, parts[2] == "on");
                        Write(resources, root, id, new() {
                            ["on"] = DreamIcon.MemoStates, ["lookups"] = DreamIcon.StateLookups,
                            ["reads"] = DreamIcon.AnimationReads, ["frames_rendered"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "keptlooks": {
                        // keptlooks on|off|get|eyekey on|off: the map's looks at entities used again / made, frame
                        // input changes, since start (PERF-47; also cvar opendream.kept_looks). eyekey on: an eye move
                        // makes every look again (as before the world-keyed looks)
                        if (parts.Length > 3 && parts[2] == "eyekey")
                            SetSwitch("DreamViewOverlay.LooksKeyEye", DreamViewOverlay.LooksKeyEye, v => DreamViewOverlay.LooksKeyEye = v, parts[3] == "on");
                        else if (parts.Length > 2 && parts[2] != "get")
                            SetSwitch("DreamViewOverlay.KeepLooks", DreamViewOverlay.KeepLooks, v => DreamViewOverlay.KeepLooks = v, parts[2] == "on");
                        Write(resources, root, id, new() {
                            ["on"] = DreamViewOverlay.KeepLooks && cfg.GetCVar(OpenDreamCVars.KeptLooks),
                            ["reused"] = DreamViewOverlay.LooksReused, ["full"] = DreamViewOverlay.LooksFull,
                            ["epochs"] = DreamViewOverlay.LookEpochs, ["box_moves"] = DreamViewOverlay.LookBoxMoves,
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "keptlist": {
                        // keptlist [reset|break on|off|why on|off]: kept sprite list counters, break makes it miss changes
                        if (parts.Length > 3 && parts[2] == "break")
                            SetSwitch("DreamViewOverlay.ListBreak", DreamViewOverlay.ListBreak, v => DreamViewOverlay.ListBreak = v, parts[3] == "on");
                        if (parts.Length > 3 && parts[2] == "drop") {
                            Rendering.SpriteChanges.Dropped = 0;
                            foreach (var name in parts[3].Split(',')) {
                                if (Enum.TryParse<Rendering.SpriteChanges.Source>(name, true, out var dropped))
                                    Rendering.SpriteChanges.Dropped |= 1 << (int)dropped;
                            }
                        }

                        if (parts.Length > 2 && parts[2] == "reset") {
                            DreamViewOverlay.ListVerified = DreamViewOverlay.ListVerifiedSprites = DreamViewOverlay.ListDiffer = 0;
                            DreamViewOverlay.ListLastDiffer = null;
                            DreamViewOverlay.ListFallback.Clear();
                        }

                        if (parts.Length > 3 && parts[2] == "why") {
                            SetSwitch("DreamViewOverlay.ListWhyOn", DreamViewOverlay.ListWhyOn, v => DreamViewOverlay.ListWhyOn = v, parts[3] == "on");
                            if (parts[3] == "on")
                                DreamViewOverlay.ListWhy.Clear();
                        }

                        var loose = new Dictionary<string, object?>();
                        foreach (var (k, v) in System.Linq.Enumerable.Take(System.Linq.Enumerable.OrderByDescending(DreamViewOverlay.ListWhy, x => x.Value), 80))
                            loose[k] = v;
                        var fallback = new Dictionary<string, object?>();
                        foreach (var (k, v) in DreamViewOverlay.ListFallback)
                            fallback[k] = v;
                        var listNow = IoCManager.Resolve<IOverlayManager>().TryGetOverlay<DreamViewOverlay>(out var listView)
                            ? listView.ListStats() : default;
                        var changeNow = listView?.ChangeStats() ?? default;
                        var noted = new Dictionary<string, object?>();
                        foreach (var source in Enum.GetValues<Rendering.SpriteChanges.Source>())
                            noted[source.ToString()] = Rendering.SpriteChanges.Counts[(int)source];
                        Write(resources, root, id, new() {
                            ["change_holds"] = DreamViewOverlay.ChangeHolds, ["change_hold_checks"] = DreamViewOverlay.ChangeHoldChecks,
                            ["screen_kept"] = DreamViewOverlay.ScreenFramesKept, ["screen_checked"] = DreamViewOverlay.ScreenChecked,
                            ["screen_differ"] = DreamViewOverlay.ScreenDiffer,
                            ["sort_ms"] = DreamViewOverlay.SortTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                            ["place_ms"] = DreamViewOverlay.PlaceTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                            ["place_spans"] = DreamViewOverlay.PlaceSpans, ["place_reorders"] = DreamViewOverlay.PlaceReorders,
                            ["change_frames"] = DreamViewOverlay.ChangeFrames, ["change_resets"] = DreamViewOverlay.ChangeResets,
                            ["changed_atoms"] = DreamViewOverlay.ChangedAtoms, ["changed_tiles"] = DreamViewOverlay.ChangedTilesSeen,
                            ["busy_atoms"] = DreamViewOverlay.BusyAtoms, ["busy_tiles"] = DreamViewOverlay.BusyTiles,
                            ["track_lookups"] = DreamViewOverlay.TrackLookups, ["tracks_now"] = changeNow.Tracks,
                            ["watches_now"] = changeNow.Watches, ["noted"] = noted,
                            ["busy_names"] = parts.Length > 2 && parts[2] == "busy" ? listView?.BusyNames() : null,
                            ["on"] = cfg.GetCVar(OpenDreamCVars.KeptList), ["verify"] = cfg.GetCVar(OpenDreamCVars.KeptListVerify),
                            ["verified"] = DreamViewOverlay.ListVerified, ["verified_sprites"] = DreamViewOverlay.ListVerifiedSprites,
                            ["differ"] = DreamViewOverlay.ListDiffer, ["last"] = DreamViewOverlay.ListLastDiffer,
                            ["frames"] = DreamViewOverlay.ListFrames, ["tiles_skipped"] = DreamViewOverlay.ListTilesSkipped,
                            ["list_sprites"] = DreamViewOverlay.ListSprites, ["loose_sprites"] = DreamViewOverlay.ListLooseSprites,
                            ["put_in"] = DreamViewOverlay.ListPutIn, ["taken_out"] = DreamViewOverlay.ListTakenOut,
                            ["chunks_now"] = listNow.Chunks, ["sprites_now"] = listNow.Sprites, ["movables_now"] = listNow.Movables,
                            ["fallback"] = fallback, ["loose_why"] = loose, ["hidden_turfs"] = DreamViewOverlay.HiddenTurfs, ["collects"] = DreamViewOverlay.CollectCalls,
                            ["collect_ms"] = DreamViewOverlay.CollectTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "lazymouse": {
                        // lazymouse [reset|break on|off]: mouse maps drawn with their frame, left for later and drawn later
                        if (parts.Length > 3 && parts[2] == "break")
                            SetSwitch("DreamViewOverlay.MouseMapBreak", DreamViewOverlay.MouseMapBreak, v => DreamViewOverlay.MouseMapBreak = v, parts[3] == "on");
                        if (parts.Length > 2 && parts[2] == "reset") {
                            DreamViewOverlay.MouseMapChecks = DreamViewOverlay.MouseMapDiffer = 0;
                            DreamViewOverlay.MouseMapLastDiffer = null;
                        }

                        Write(resources, root, id, new() {
                            ["drawn"] = DreamViewOverlay.MouseMapsDrawn, ["left"] = DreamViewOverlay.MouseMapsLeft,
                            ["late"] = DreamViewOverlay.MouseMapsLate, ["checks"] = DreamViewOverlay.MouseMapChecks,
                            ["differ"] = DreamViewOverlay.MouseMapDiffer, ["last"] = DreamViewOverlay.MouseMapLastDiffer
                        });
                        break;
                    }
                    case "parallelcollect": {
                        // parallelcollect [reset]: entities looked at on workers / on the main thread, kept lists the
                        // workers found to fit, frames with workers, verify compares and differences (PERF-47; cvars
                        // opendream.parallel_collect, opendream.parallel_collect_verify)
                        if (parts.Length > 2 && parts[2] == "reset") {
                            DreamViewOverlay.PreOnWorkers = DreamViewOverlay.PreOnMain = DreamViewOverlay.PreKeptSame = 0;
                            DreamViewOverlay.PreFrames = DreamViewOverlay.PreVerified = DreamViewOverlay.PreDiffer = 0;
                            DreamViewOverlay.PreLastDiffer = null;
                        }

                        Write(resources, root, id, new() {
                            ["verified"] = DreamViewOverlay.PreVerified, ["differ"] = DreamViewOverlay.PreDiffer,
                            ["last"] = DreamViewOverlay.PreLastDiffer,
                            ["on"] = cfg.GetCVar(OpenDreamCVars.ParallelCollect),
                            ["workers"] = DreamViewOverlay.PreOnWorkers, ["main"] = DreamViewOverlay.PreOnMain,
                            ["kept_same"] = DreamViewOverlay.PreKeptSame, ["frames"] = DreamViewOverlay.PreFrames,
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered,
                            ["sprite_cache_hits"] = DreamViewOverlay.SpriteCacheHits
                        });
                        break;
                    }
                    case "hiddenlights": {
                        // hiddenlights on|off|get: hidden light objects left out before any work, and the view's
                        // entities worked on, since start (PERF-47)
                        if (parts.Length > 2 && parts[2] != "get")
                            SetSwitch("DreamViewOverlay.SkipHiddenLights", DreamViewOverlay.SkipHiddenLights, v => DreamViewOverlay.SkipHiddenLights = v, parts[2] == "on");
                        Write(resources, root, id, new() {
                            ["on"] = DreamViewOverlay.SkipHiddenLights, ["skipped"] = DreamViewOverlay.HiddenLightsSkipped,
                            ["worked"] = DreamViewOverlay.EntitiesWorked, ["frames_rendered"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "chunkbake": {
                        // chunkbake on|off|default|get: turf chunk images (DEV-51); counters since start
                        // chunkbake why: count from now why turfs stay live (looks judged again)
                        var bakeView = IoCManager.Resolve<IOverlayManager>().TryGetOverlay<DreamViewOverlay>(out var bv) ? bv : null;
                        if (parts.Length > 2 && parts[2] == "why") {
                            SetSwitch("DreamViewOverlay.BakeWhy", DreamViewOverlay.BakeWhy, v => DreamViewOverlay.BakeWhy = v, true);
                            DreamViewOverlay.BakeWhyCounts.Clear();
                            bakeView?.ForgetBakeLooks();
                        } else if (parts.Length > 2 && parts[2] != "get") {
                            SetSwitch("DreamViewOverlay.ChunkBakeForced", DreamViewOverlay.ChunkBakeForced, v => DreamViewOverlay.ChunkBakeForced = v, parts[2] == "default" ? null : parts[2] == "on");
                        }

                        var why = new Dictionary<string, object?>();
                        foreach (var (k, v) in DreamViewOverlay.BakeWhyCounts)
                            why[k] = v;
                        Write(resources, root, id, new() {
                            ["forced"] = DreamViewOverlay.ChunkBakeForced, ["frames"] = DreamViewOverlay.BakeFrames,
                            ["tiles_baked"] = DreamViewOverlay.BakeTilesBaked, ["tiles_live"] = DreamViewOverlay.BakeTilesLive,
                            ["chunks_drawn"] = DreamViewOverlay.BakeChunksDrawn, ["rebuilds"] = DreamViewOverlay.BakeRebuilds,
                            ["over_budget"] = DreamViewOverlay.BakeOverBudget, ["layer_draws"] = DreamViewOverlay.BakeLayerDraws,
                            ["partial_draws"] = DreamViewOverlay.BakePartialDraws,
                            ["chunks_kept"] = bakeView?.BakeChunkCount ?? 0, ["bytes"] = bakeView?.BakeBytes() ?? 0,
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered, ["sprites_drawn"] = DreamViewOverlay.SpritesDrawn,
                            ["why"] = why
                        });
                        break;
                    }
                    case "spritecache": {
                        // spritecache verify on|off|get: kept sprite lists compared with lists made again (PERF-16)
                        if (parts.Length > 3 && parts[2] == "verify" && parts[3] is "on" or "off") {
                            SetSwitch("DreamViewOverlay.SpriteCacheVerify", DreamViewOverlay.SpriteCacheVerify, v => DreamViewOverlay.SpriteCacheVerify = v, parts[3] == "on");
                            DreamViewOverlay.VerifyCompared = DreamViewOverlay.VerifyMismatches = 0;
                            DreamViewOverlay.VerifyLastMismatch = null;
                        }

                        var keptStats = IoCManager.Resolve<IOverlayManager>().TryGetOverlay<DreamViewOverlay>(out var keptView)
                            ? keptView.KeptStats() : default;
                        Write(resources, root, id, new() {
                            ["kept_lists"] = keptStats.Lists, ["kept_turf_lists"] = keptStats.TurfLists,
                            ["kept_items"] = keptStats.Items, ["kept_spare"] = keptStats.Spare,
                            ["kept_vis_turfs"] = keptStats.VisTurfs, ["overlays_made"] = DreamViewOverlay.OverlaysMade,
                            ["verify"] = DreamViewOverlay.SpriteCacheVerify, ["compared"] = DreamViewOverlay.VerifyCompared,
                            ["mismatches"] = DreamViewOverlay.VerifyMismatches, ["last"] = DreamViewOverlay.VerifyLastMismatch,
                            ["hits"] = DreamViewOverlay.SpriteCacheHits, ["refreshes"] = DreamViewOverlay.SpriteCacheRefreshes,
                            ["misses"] = DreamViewOverlay.SpriteCacheMisses, ["screen_hits"] = DreamViewOverlay.ScreenCacheHits,
                            ["screen_misses"] = DreamViewOverlay.ScreenCacheMisses, ["screen_stores"] = DreamViewOverlay.ScreenCacheStores
                        });
                        break;
                    }
                    case "keptsort": {
                        // keptsort verify on|off|get: each kept sort compared with a full sort (PERF-16)
                        if (parts.Length > 3 && parts[2] == "verify" && parts[3] is "on" or "off") {
                            SetSwitch("DreamViewOverlay.KeptSortVerify", DreamViewOverlay.KeptSortVerify, v => DreamViewOverlay.KeptSortVerify = v, parts[3] == "on");
                            DreamViewOverlay.KeptSortVerified = DreamViewOverlay.KeptSortDiffer = 0;
                            DreamViewOverlay.KeptSortLastDiffer = null;
                        }

                        Write(resources, root, id, new() {
                            ["verify"] = DreamViewOverlay.KeptSortVerify, ["compared"] = DreamViewOverlay.KeptSortVerified,
                            ["differ"] = DreamViewOverlay.KeptSortDiffer, ["last"] = DreamViewOverlay.KeptSortLastDiffer,
                            ["frames"] = DreamViewOverlay.KeptSortFrames, ["full"] = DreamViewOverlay.KeptSortFull,
                            ["placed"] = DreamViewOverlay.KeptSortPlaced, ["loose"] = DreamViewOverlay.KeptSortLoose,
                            ["moved"] = DreamViewOverlay.KeptSortMoved
                        });
                        break;
                    }
                    case "cover": {
                        // cover verify on|off|get: frames with hidden sprites drawn both ways and compared (TG-43)
                        if (parts.Length > 3 && parts[2] == "verify" && parts[3] is "on" or "off") {
                            SetSwitch("DreamViewOverlay.CoverVerify", DreamViewOverlay.CoverVerify, v => DreamViewOverlay.CoverVerify = v, parts[3] == "on");
                            DreamViewOverlay.CoverVerified = DreamViewOverlay.CoverDiffer = DreamViewOverlay.CoverDifferPixels = 0;
                            DreamViewOverlay.CoverLastDiffer = null;
                        } else if (parts.Length > 3 && parts[2] == "why") {
                            SetSwitch("DreamViewOverlay.CoverWhyOn", DreamViewOverlay.CoverWhyOn, v => DreamViewOverlay.CoverWhyOn = v, parts[3] == "on");
                            DreamViewOverlay.CoverWhy.Clear();
                        }

                        var coverWhy = new Dictionary<string, object?>();
                        foreach (var (k, v) in DreamViewOverlay.CoverWhy)
                            coverWhy[k] = v;

                        Write(resources, root, id, new() {
                            ["verify"] = DreamViewOverlay.CoverVerify, ["compared"] = DreamViewOverlay.CoverVerified,
                            ["differ"] = DreamViewOverlay.CoverDiffer, ["differ_pixels"] = DreamViewOverlay.CoverDifferPixels,
                            ["last"] = DreamViewOverlay.CoverLastDiffer, ["culled"] = DreamViewOverlay.CoverCulled,
                            ["frames"] = DreamViewOverlay.CoverFrames, ["last_culled"] = DreamViewOverlay.CoverLastCulled,
                            ["last_candidates"] = DreamViewOverlay.CoverLastCandidates,
                            ["ticks"] = DreamViewOverlay.CoverTicks, ["calls"] = DreamViewOverlay.CoverCalls,
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered, ["why"] = coverWhy,
                            ["culled_planes"] = DreamViewOverlay.PerfCulledPlanes
                        });
                        break;
                    }
                    case "emptyfx": {
                        // emptyfx on|off|get: an empty plane whose filters make nothing from nothing is skipped (PERF-16)
                        if (parts.Length > 2 && parts[2] != "get")
                            SetSwitch("DreamPlane.EmptyFiltersOn", DreamPlane.EmptyFiltersOn, v => DreamPlane.EmptyFiltersOn = v, parts[2] == "on");
                        Write(resources, root, id, new() {
                            ["on"] = DreamPlane.EmptyFiltersOn, ["empty_clear"] = DreamPlane.Passes[0],
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "planehold": {
                        // planehold verify on|off | break on|off | why on|off | get: planes kept from the last drawn frame (PERF-16)
                        if (parts.Length > 3 && parts[2] == "verify") {
                            SetSwitch("DreamViewOverlay.PlaneHoldVerify", DreamViewOverlay.PlaneHoldVerify, v => DreamViewOverlay.PlaneHoldVerify = v, parts[3] == "on");
                            DreamViewOverlay.PlaneHoldVerified = DreamViewOverlay.PlaneHoldDiffer = DreamViewOverlay.PlaneHoldDifferPixels = 0;
                            DreamViewOverlay.PlaneHoldLastDiffer = null;
                        } else if (parts.Length > 3 && parts[2] == "break") {
                            SetSwitch("DreamViewOverlay.PlaneHoldBreak", DreamViewOverlay.PlaneHoldBreak, v => DreamViewOverlay.PlaneHoldBreak = v, parts[3] == "on");
                        } else if (parts.Length > 3 && parts[2] == "why") {
                            SetSwitch("DreamViewOverlay.PlaneHoldWhyOn", DreamViewOverlay.PlaneHoldWhyOn, v => DreamViewOverlay.PlaneHoldWhyOn = v, parts[3] == "on");
                            DreamViewOverlay.PlaneHoldWhy.Clear();
                        }

                        var holdWhy = new Dictionary<string, object?>();
                        foreach (var (k, v) in DreamViewOverlay.PlaneHoldWhy)
                            holdWhy[k] = v;
                        Write(resources, root, id, new() {
                            ["verify"] = DreamViewOverlay.PlaneHoldVerify, ["compared"] = DreamViewOverlay.PlaneHoldVerified,
                            ["differ"] = DreamViewOverlay.PlaneHoldDiffer, ["differ_pixels"] = DreamViewOverlay.PlaneHoldDifferPixels,
                            ["last"] = DreamViewOverlay.PlaneHoldLastDiffer, ["held"] = DreamViewOverlay.PlanesHeld,
                            ["drawn"] = DreamViewOverlay.PlanesHoldDrawn, ["frames_rendered"] = DreamViewOverlay.FramesRendered,
                            ["frames_held"] = DreamViewOverlay.FramesHeld, ["why"] = holdWhy
                        });
                        break;
                    }
                    case "holdwalk": {
                        // holdwalk [reset|break on|off|dump]: frames held and drawn, and the held ones that hold_verify checked,
                        // dump writes the images of the next one that differs into holdwalk/
                        if (parts.Length > 3 && parts[2] == "break")
                            SetSwitch("DreamViewOverlay.HoldWalkBreak", DreamViewOverlay.HoldWalkBreak, v => DreamViewOverlay.HoldWalkBreak = v, parts[3] == "on");
                        if (parts.Length > 2 && parts[2] == "reset") {
                            DreamViewOverlay.HoldVerified = DreamViewOverlay.HoldDiffer = DreamViewOverlay.HoldDifferPixels = 0;
                            DreamViewOverlay.HoldLastDiffer = null;
                        }

                        if (parts.Length > 2 && parts[2] == "dump") {
                            DreamViewOverlay.HoldDump = (held, drawn) => {
                                resources.UserData.CreateDir(root / "holdwalk");
                                using var a = resources.UserData.Open(root / "holdwalk" / "held.png", FileMode.Create);
                                held.SaveAsPng(a);
                                using var b = resources.UserData.Open(root / "holdwalk" / "drawn.png", FileMode.Create);
                                drawn.SaveAsPng(b);
                            };
                        }

                        Write(resources, root, id, new() {
                            ["verified"] = DreamViewOverlay.HoldVerified, ["differ"] = DreamViewOverlay.HoldDiffer,
                            ["differ_pixels"] = DreamViewOverlay.HoldDifferPixels, ["last"] = DreamViewOverlay.HoldLastDiffer,
                            ["held"] = DreamViewOverlay.FramesHeld, ["drawn"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "atomtargets": {
                        // atomtargets [reset|break on|off]: atom render targets kept and drawn, and the kept ones that were
                        // checked (cvar keep_atom_targets_verify). Also the plane passes, to count what filters cost
                        if (parts.Length > 3 && parts[2] == "break")
                            SetSwitch("DreamViewOverlay.AtomTargetsBreak", DreamViewOverlay.AtomTargetsBreak, v => DreamViewOverlay.AtomTargetsBreak = v, parts[3] == "on");
                        if (parts.Length > 2 && parts[2] == "reset") {
                            DreamViewOverlay.AtomTargetsVerified = DreamViewOverlay.AtomTargetsDiffer = 0;
                            DreamViewOverlay.AtomTargetLastDiffer = null;
                        }

                        Write(resources, root, id, new() {
                            ["kept"] = DreamViewOverlay.AtomTargetsKept, ["drawn"] = DreamViewOverlay.AtomTargetsDrawn,
                            ["verified"] = DreamViewOverlay.AtomTargetsVerified, ["differ"] = DreamViewOverlay.AtomTargetsDiffer,
                            ["last"] = DreamViewOverlay.AtomTargetLastDiffer, ["copies"] = DreamPlane.Passes[3],
                            ["filtered"] = DreamPlane.FilteredDirect, ["frames"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "keptlight": {
                        // keptlight [reset|break lights|walls|off|dump]: kept static light counters, break makes it miss
                        // changes, dump writes the pictures of the next frame that differs into keptlight/
                        if (parts.Length > 3 && parts[2] == "break") {
                            SetSwitch("KeptLightSources.Break", KeptLightSources.Break, v => KeptLightSources.Break = v, parts[3] == "lights");
                            SetSwitch("KeptLightWalls.Break", KeptLightWalls.Break, v => KeptLightWalls.Break = v, parts[3] == "walls");
                        }

                        if (parts.Length > 2 && parts[2] == "reset") {
                            DreamViewOverlay.KeptLightVerified = DreamViewOverlay.KeptLightDiffer = 0;
                            DreamViewOverlay.KeptLightOff1 = DreamViewOverlay.KeptLightOff16 = DreamViewOverlay.KeptLightPixels = 0;
                            DreamViewOverlay.KeptLightWorst = 0;
                            DreamViewOverlay.KeptLightLastDiffer = null;
                            DreamViewOverlay.KeptLightFallback.Clear();
                        }

                        if (parts.Length > 2 && parts[2] == "dump") {
                            DreamViewOverlay.KeptLightDump = (kept, full) => {
                                resources.UserData.CreateDir(root / "keptlight");
                                using var a = resources.UserData.Open(root / "keptlight" / "kept.png", FileMode.Create);
                                kept.SaveAsPng(a);
                                using var b = resources.UserData.Open(root / "keptlight" / "full.png", FileMode.Create);
                                full.SaveAsPng(b);
                            };
                        }

                        var keptLightFallback = new Dictionary<string, object?>();
                        foreach (var (k, v) in DreamViewOverlay.KeptLightFallback)
                            keptLightFallback[k] = v;
                        Write(resources, root, id, new() {
                            ["on"] = cfg.GetCVar(OpenDreamCVars.LightKeep), ["verify"] = cfg.GetCVar(OpenDreamCVars.LightKeepVerify),
                            ["verified"] = DreamViewOverlay.KeptLightVerified, ["differ"] = DreamViewOverlay.KeptLightDiffer,
                            ["worst"] = DreamViewOverlay.KeptLightWorst, ["last"] = DreamViewOverlay.KeptLightLastDiffer,
                            ["live_now"] = DreamViewOverlay.KeptLightLiveNow, ["turned"] = DreamViewOverlay.KeptLightTurned, ["pixels_over_16"] = DreamViewOverlay.KeptLightOff16,
                            ["pixels_off"] = DreamViewOverlay.KeptLightOff1, ["pixels"] = DreamViewOverlay.KeptLightPixels,
                            ["frames"] = DreamViewOverlay.KeptLightFrames, ["cells"] = DreamViewOverlay.KeptLightCellsDrawn,
                            ["quads"] = DreamViewOverlay.KeptLightQuads, ["live"] = DreamViewOverlay.KeptLightLive,
                            ["lights"] = DreamViewOverlay.Lights14Drawn, ["fallback"] = keptLightFallback,
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered
                        });
                        break;
                    }
                    case "holdskip": {
                        // holdskip on|off|get: hold keys skipped while the view moves (PERF-16; off: keys each frame)
                        if (parts.Length > 2 && parts[2] != "get")
                            SetSwitch("DreamViewOverlay.HoldKeysSkipOn", DreamViewOverlay.HoldKeysSkipOn, v => DreamViewOverlay.HoldKeysSkipOn = v, parts[2] == "on");
                        Write(resources, root, id, new() {
                            ["on"] = DreamViewOverlay.HoldKeysSkipOn, ["skipped"] = DreamViewOverlay.HoldKeysSkipped,
                            ["keys"] = DreamViewOverlay.HoldKeysMade
                        });
                        break;
                    }
                    case "audioserial": {
                        // audioserial on|off: the engine's audio stream update on the main thread, or on the pool
                        if (parts.Length > 2)
                            SetSwitch("Robust.Client.Audio.AudioSystem.SerialUpdate", Robust.Client.Audio.AudioSystem.SerialUpdate, v => Robust.Client.Audio.AudioSystem.SerialUpdate = v, parts[2] == "on");
                        Write(resources, root, id, new() { ["serial"] = Robust.Client.Audio.AudioSystem.SerialUpdate });
                        break;
                    }
                    case "dips": {
                        // dips on [MIN_MS FACTOR] | off | get [FROM_DIP] | intervals FROM: the dip recorder (engine
                        // LoopStats.Dips); on also starts the map split (its parts go into each frame's counters)
                        var what = parts.Length > 2 ? parts[2] : "get";
                        var result = new Dictionary<string, object?>();
                        if (what == "on") {
                            if (parts.Length > 4) {
                                Robust.Shared.Timing.LoopStats.DipMinMs = double.Parse(parts[3], CultureInfo.InvariantCulture);
                                Robust.Shared.Timing.LoopStats.DipFactor = double.Parse(parts[4], CultureInfo.InvariantCulture);
                            }

                            Robust.Shared.Timing.LoopStats.DipReset();
                            SetSwitch("Robust.Shared.Timing.LoopStats.DipOn", Robust.Shared.Timing.LoopStats.DipOn, v => Robust.Shared.Timing.LoopStats.DipOn = v, true);
                            SetSwitch("DreamViewOverlay.SplitOn", DreamViewOverlay.SplitOn, v => DreamViewOverlay.SplitOn = v, true);
                        } else if (what == "gcmode" && parts.Length > 3) {
                            Robust.Shared.Timing.LoopStats.GcLatencyMode = parts[3];
                        } else if (what == "off") {
                            SetSwitch("Robust.Shared.Timing.LoopStats.DipOn", Robust.Shared.Timing.LoopStats.DipOn, v => Robust.Shared.Timing.LoopStats.DipOn = v, false);
                            SetSwitch("DreamViewOverlay.SplitOn", DreamViewOverlay.SplitOn, v => DreamViewOverlay.SplitOn = v, false);
                        } else if (what == "intervals") {
                            var count = Robust.Shared.Timing.LoopStats.IntervalCount;
                            var start = parts.Length > 3 ? long.Parse(parts[3], CultureInfo.InvariantCulture) : 0;
                            start = Math.Max(start, count - Robust.Shared.Timing.LoopStats.IntervalRing + 1);
                            var iv = new List<object?>();
                            var wk = new List<object?>();
                            for (var f = Math.Max(0, start); f < count; f++) {
                                var i = (int)(f % Robust.Shared.Timing.LoopStats.IntervalRing);
                                iv.Add(Math.Round(Robust.Shared.Timing.LoopStats.Intervals[i], 3));
                                wk.Add(Math.Round(Robust.Shared.Timing.LoopStats.WorkMs[i], 3));
                            }

                            result["from"] = Math.Max(0, start);
                            result["intervals"] = iv;
                            result["work"] = wk;
                        }

                        var from = what == "get" && parts.Length > 3 ? int.Parse(parts[3], CultureInfo.InvariantCulture) : 0;
                        var dips = new List<object?>();
                        if (what == "get") {
                            var all = Robust.Shared.Timing.LoopStats.Dips;
                            for (var i = Math.Max(0, from); i < all.Count; i++) {
                                var d = all[i];
                                var counters = new Dictionary<string, object?>();
                                foreach (var (k, v) in d.Counters)
                                    counters[k] = v;
                                var before = new Dictionary<string, object?>();
                                foreach (var (k, v) in d.Before)
                                    before[k] = v;
                                dips.Add(new Dictionary<string, object?> {
                                    ["frame"] = d.Frame, ["t"] = Math.Round(d.Seconds, 3),
                                    ["interval"] = Math.Round(d.IntervalMs, 3), ["median"] = Math.Round(d.MedianMs, 2),
                                    ["work"] = Math.Round(d.WorkMs, 3), ["input"] = Math.Round(d.InputMs, 3),
                                    ["tick"] = Math.Round(d.TickMs, 3), ["update"] = Math.Round(d.UpdateMs, 3),
                                    ["render"] = Math.Round(d.RenderMs, 3), ["ticks"] = d.Ticks,
                                    ["gc"] = new List<object?> { d.Gc0, d.Gc1, d.Gc2 },
                                    ["gc_pause"] = Math.Round(d.GcPauseMs, 3), ["jit"] = d.JitMethods,
                                    ["jit_ms"] = Math.Round(d.JitMs, 3), ["alloc"] = d.AllocBytes,
                                    ["gc_blocking"] = d.GcFullBlocking, ["gc_background"] = d.GcBackground,
                                    ["mem_load"] = d.MemoryLoadPct,
                                    ["c"] = counters, ["before"] = before
                                });
                            }
                        }

                        result["on"] = Robust.Shared.Timing.LoopStats.DipOn;
                        result["gc_mode"] = Robust.Shared.Timing.LoopStats.GcLatencyMode;
                        var cefFreqMs = System.Diagnostics.Stopwatch.Frequency / 1000.0;
                        result["cef_calls"] = Robust.Shared.Timing.LoopStats.CefCalls;
                        result["cef_ms"] = Robust.Shared.Timing.LoopStats.CefTicks / cefFreqMs;
                        result["cef_long_calls"] = Robust.Shared.Timing.LoopStats.CefLongCalls;
                        result["cef_long_ms"] = Robust.Shared.Timing.LoopStats.CefLongTicks / cefFreqMs;
                        result["frames"] = Robust.Shared.Timing.LoopStats.IntervalCount;
                        result["dip_count"] = Robust.Shared.Timing.LoopStats.Dips.Count;
                        result["dips"] = dips;
                        Write(resources, root, id, result);
                        break;
                    }
                    case "states": {
                        // states on [kinds] | off | get [FROM]: the game state recorder (engine LoopStats.States):
                        // each applied state's entities, bytes and apply ms by phase; kinds also times component
                        // states and entity starts by kind
                        var what = parts.Length > 2 ? parts[2] : "get";
                        if (what == "on") {
                            Robust.Shared.Timing.LoopStats.StateReset();
                            SetSwitch("Robust.Shared.Timing.LoopStats.StateKindsOn", Robust.Shared.Timing.LoopStats.StateKindsOn, v => Robust.Shared.Timing.LoopStats.StateKindsOn = v, parts.Length > 3 && parts[3] == "kinds");
                            SetSwitch("Robust.Shared.Timing.LoopStats.StateOn", Robust.Shared.Timing.LoopStats.StateOn, v => Robust.Shared.Timing.LoopStats.StateOn = v, true);
                        } else if (what == "off") {
                            SetSwitch("Robust.Shared.Timing.LoopStats.StateOn", Robust.Shared.Timing.LoopStats.StateOn, v => Robust.Shared.Timing.LoopStats.StateOn = v, false);
                        }

                        var result = new Dictionary<string, object?>();
                        var recs = new List<object?>();
                        // FROM counts all states since on; the list keeps the last ones
                        var all = Robust.Shared.Timing.LoopStats.States;
                        var applied = Robust.Shared.Timing.LoopStats.StatesApplied;
                        var from = what == "get" && parts.Length > 3 ? long.Parse(parts[3], CultureInfo.InvariantCulture) : applied;
                        for (var i = (int)Math.Max(0, from - (applied - all.Count)); i < all.Count; i++) {
                            var s = all[i];
                            recs.Add(new List<object?> {
                                s.Tick, Math.Round(s.Seconds, 3), s.Entities, s.Created, s.Entered, s.Updated, s.Detached,
                                s.Deleted, s.Bytes, s.TileChunks, s.TilesChanged, Math.Round(s.ApplyMs, 3),
                                Math.Round(s.CreateMs, 3), Math.Round(s.DepartMs, 3), Math.Round(s.SortMs, 3),
                                Math.Round(s.HandleMs, 3), Math.Round(s.InitMs, 3), Math.Round(s.BroadphaseMs, 3),
                                Math.Round(s.DeleteMs, 3), Math.Round(s.GcMs, 3), Math.Round(s.JitMs, 3), s.Alloc,
                                s.AllocCreate, s.AllocHandle, s.AllocInit, s.JitMethods, Math.Round(s.WaitMs, 2)
                            });
                        }

                        var kinds = new Dictionary<string, object?>();
                        var usTick = 1_000_000.0 / System.Diagnostics.Stopwatch.Frequency;
                        foreach (var (k, v) in Robust.Shared.Timing.LoopStats.StateKinds) {
                            kinds[k] = new List<object?> {
                                v.Count, Math.Round(v.Ticks * usTick), Math.Round(v.Worst * usTick, 1), v.Bytes
                            };
                        }

                        result["on"] = Robust.Shared.Timing.LoopStats.StateOn;
                        result["jit_warm"] = new Dictionary<string, object?> {
                            ["methods"] = Robust.Shared.Timing.LoopStats.JitWarmMethods,
                            ["failed"] = Robust.Shared.Timing.LoopStats.JitWarmFailed,
                            ["ms"] = Math.Round(Robust.Shared.Timing.LoopStats.JitWarmMs),
                            ["done"] = Robust.Shared.Timing.LoopStats.JitWarmDone
                        };
                        result["count"] = applied;
                        result["fields"] = "tick t entities created entered updated detached deleted bytes tile_chunks " +
                                           "tiles_changed apply_ms create_ms depart_ms sort_ms handle_ms init_ms broadphase_ms delete_ms gc_ms " +
                                           "jit_ms alloc alloc_create alloc_handle alloc_init jit_methods wait_ms";
                        result["states"] = recs;
                        result["totals"] = new Dictionary<string, object?> {
                            ["states"] = Robust.Shared.Timing.LoopStats.StatesApplied,
                            ["created"] = Robust.Shared.Timing.LoopStats.EntCreated,
                            ["entered"] = Robust.Shared.Timing.LoopStats.EntEntered,
                            ["detached"] = Robust.Shared.Timing.LoopStats.EntDetached,
                            ["deleted"] = Robust.Shared.Timing.LoopStats.EntDeleted,
                            ["bytes"] = Robust.Shared.Timing.LoopStats.StateBytes,
                            ["tile_chunks"] = Robust.Shared.Timing.LoopStats.TileChunks,
                            ["tiles_changed"] = Robust.Shared.Timing.LoopStats.TilesChanged
                        };
                        result["kinds"] = kinds;
                        Write(resources, root, id, result);
                        break;
                    }
                    case "tilevis": {
                        // tilevis [verify|key|seevis|force on|off | get]: the tiles of sight kept while the eye stays on
                        // its tile; verify compares the kept tiles' inputs with ones gathered again
                        if (parts.Length > 3) {
                            var on = parts[3] == "on";
                            if (parts[2] == "verify") {
                                SetSwitch("DreamViewOverlay.TileVerifyOn", DreamViewOverlay.TileVerifyOn, v => DreamViewOverlay.TileVerifyOn = v, on);
                                DreamViewOverlay.TileVerified = 0;
                                DreamViewOverlay.TileDiffer = 0;
                                DreamViewOverlay.TileDifferFirst = null;
                            } else if (parts[2] == "key") {
                                SetSwitch("DreamViewOverlay.TileKeyOn", DreamViewOverlay.TileKeyOn, v => DreamViewOverlay.TileKeyOn = v, on);
                            } else if (parts[2] == "force") {
                                SetSwitch("DreamViewOverlay.TileForceOn", DreamViewOverlay.TileForceOn, v => DreamViewOverlay.TileForceOn = v, on);
                            } else if (parts[2] == "seevis") {
                                SetSwitch("DreamViewOverlay.TileSeeVisOn", DreamViewOverlay.TileSeeVisOn, v => DreamViewOverlay.TileSeeVisOn = v, on);
                            } else if (parts[2] == "state") {
                                SetSwitch("DreamViewOverlay.TileStateDirtyOn", DreamViewOverlay.TileStateDirtyOn, v => DreamViewOverlay.TileStateDirtyOn = v, on);
                            } else if (parts[2] == "samelook") {
                                SetSwitch("DMISpriteSystem.SameLookSkip", DMISpriteSystem.SameLookSkip, v => DMISpriteSystem.SameLookSkip = v, on);
                            } else if (parts[2] == "samelookbreak") {
                                SetSwitch("DMISpriteSystem.SameLookBreak", DMISpriteSystem.SameLookBreak, v => DMISpriteSystem.SameLookBreak = v, on);
                            } else if (parts[2] == "cacheread") {
                                SetSwitch("OpenDreamClient.Resources.DreamResourceManager.AsyncCacheRead", OpenDreamClient.Resources.DreamResourceManager.AsyncCacheRead, v => OpenDreamClient.Resources.DreamResourceManager.AsyncCacheRead = v, on);
                            } else if (parts[2] == "nolook") {
                                SetSwitch("DMISpriteSystem.NoLookOld", DMISpriteSystem.NoLookOld, v => DMISpriteSystem.NoLookOld = v, on);
                            } else if (parts[2] == "drawnmove") {
                                SetSwitch("AtomGlideSystem.DrawnMoveSkip", AtomGlideSystem.DrawnMoveSkip, v => AtomGlideSystem.DrawnMoveSkip = v, on);
                            } else if (parts[2] == "drawnmovebreak") {
                                SetSwitch("AtomGlideSystem.DrawnMoveBreak", AtomGlideSystem.DrawnMoveBreak, v => AtomGlideSystem.DrawnMoveBreak = v, on);
                            } else if (parts[2] == "sounddecode") {
                                SetSwitch("OpenDreamClient.Resources.ResourceTypes.ResourceSound.AsyncDecode", OpenDreamClient.Resources.ResourceTypes.ResourceSound.AsyncDecode, v => OpenDreamClient.Resources.ResourceTypes.ResourceSound.AsyncDecode = v, on);
                            }
                        }

                        Write(resources, root, id, new() {
                            ["dmi_decodes_main"] = OpenDreamClient.Resources.ResourceTypes.DMIResource.DecodesMain,
                            ["dmi_decodes_worker"] = OpenDreamClient.Resources.ResourceTypes.DMIResource.DecodesWorker,
                            ["res_loading"] = (IoCManager.Resolve<OpenDreamClient.Resources.IDreamResourceManager>()
                                as OpenDreamClient.Resources.DreamResourceManager)?.LoadingCount,
                            ["prefetch_used"] = OpenDreamClient.Resources.DreamResourceManager.PrefetchUsed,
                            ["prefetch_wait_ms"] = Math.Round(OpenDreamClient.Resources.DreamResourceManager.PrefetchWaitTicks
                                * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 2),
                            ["dmi_decoded_waiting"] = (IoCManager.Resolve<OpenDreamClient.Resources.IDreamResourceManager>()
                                as OpenDreamClient.Resources.DreamResourceManager)?.DecodedWaiting,
                            ["verify"] = DreamViewOverlay.TileVerifyOn, ["key"] = DreamViewOverlay.TileKeyOn,
                            ["verified"] = DreamViewOverlay.TileVerified,
                            ["differ"] = DreamViewOverlay.TileDiffer, ["first"] = DreamViewOverlay.TileDifferFirst,
                            ["worked_out"] = DreamViewOverlay.TileWorkedOut, ["ray_runs"] = DreamViewOverlay.RayRuns,
                            ["frames"] = DreamViewOverlay.FramesRendered + DreamViewOverlay.FramesHeld
                        });
                        break;
                    }
                    case "keepcount": {
                        // keepcount on|off|get: entities in view (and their sprites) that could keep their sprites
                        // from the last frame, by reason (PERF-16 item 1, measure only)
                        if (parts.Length > 2 && parts[2] != "get") {
                            SetSwitch("DreamViewOverlay.KeepCountOn", DreamViewOverlay.KeepCountOn, v => DreamViewOverlay.KeepCountOn = v, parts[2] == "on");
                            DreamViewOverlay.KeepReset();
                        }

                        var entities = new Dictionary<string, object?>();
                        var sprites = new Dictionary<string, object?>();
                        for (var i = 0; i < DreamViewOverlay.KeepReasons.Length; i++) {
                            entities[DreamViewOverlay.KeepReasons[i]] = DreamViewOverlay.KeepEntities[i];
                            sprites[DreamViewOverlay.KeepReasons[i]] = DreamViewOverlay.KeepSprites[i];
                        }

                        Write(resources, root, id, new() {
                            ["on"] = DreamViewOverlay.KeepCountOn, ["entities"] = entities, ["sprites"] = sprites,
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered, ["frames_held"] = DreamViewOverlay.FramesHeld
                        });
                        break;
                    }
                    case "iconinfo": {
                        // iconinfo ICON_STATE: each map entity with that icon_state (in its server look): animate()
                        // steps running, the drawn look's transform, place, glide, and the visibility test (ANIM-29)
                        var infoEntities = IoCManager.Resolve<IEntityManager>();
                        var infoSprites = infoEntities.System<DMISpriteSystem>();
                        var infoXforms = infoEntities.System<SharedTransformSystem>();
                        var infos = new List<object?>();
                        overlayManager.TryGetOverlay<DreamViewOverlay>(out var infoView);
                        var infoLookup = infoEntities.System<EntityLookupSystem>();
                        var infoQuery =infoEntities.AllEntityQueryEnumerator<DMISpriteComponent, TransformComponent>();
                        while (infoQuery.MoveNext(out var infoUid, out var infoSprite, out var infoXform)) {
                            var infoLook = infoSprite.Icon.Appearance;
                            if (infoLook?.IconState != parts[2] && infoSprite.Icon.IconState != parts[2])
                                continue;
                            var infoPos = infoXforms.GetWorldPosition(infoXform);
                            infos.Add(new Dictionary<string, object?> {
                                ["uid"] = infoUid.Id, ["net"] = infoEntities.GetNetEntity(infoUid).Id,
                                ["parent"] = infoXform.ParentUid.Id, ["look"] = infoLook != null, ["animating"] = infoSprite.Icon.Animating,
                                ["transform"] = infoLook?.Transform, ["x"] = infoPos.X, ["y"] = infoPos.Y,
                                ["visible"] = infoSprite.Icon.Appearance != null &&
                                              infoSprites.IsVisible(infoSprite, infoXform, 100, null),
                                // In the map's last view query, its lookup box, its map and grid (DEV-50)
                                ["inview"] = infoView?.EntitiesInView.Contains(infoUid),
                                ["aabb"] = infoLookup.GetWorldAABB(infoUid).ToString(),
                                ["map"] = infoXform.MapID.ToString(), ["grid"] = infoXform.GridUid?.Id
                            });
                        }

                        Write(resources, root, id, new() { ["icons"] = infos });
                        break;
                    }
                    case "lightrule": {
                        // lightrule hold on|off: the light tile box kept while it holds the tiles needed (PERF-19)
                        if (parts.Length > 3 && parts[2] == "hold")
                            SetSwitch("DreamViewOverlay.LightBoxHold", DreamViewOverlay.LightBoxHold, v => DreamViewOverlay.LightBoxHold = v, parts[3] == "on");
                        Write(resources, root, id, new() { ["hold"] = DreamViewOverlay.LightBoxHold });
                        break;
                    }
                    case "lightparts": {
                        // lightparts: engine light field builds by part, since start (DreamViewOverlay.LightPartTicks)
                        var lpFreq = System.Diagnostics.Stopwatch.Frequency / 1000.0;
                        var lpMs = new List<object?>();
                        foreach (var t in DreamViewOverlay.LightPartTicks)
                            lpMs.Add(Math.Round(t / lpFreq, 3));
                        var lpCounts = new List<object?>();
                        foreach (var c in DreamViewOverlay.LightPartCounts)
                            lpCounts.Add(c);
                        var lpWhy = new List<object?>();
                        foreach (var c in DreamViewOverlay.LightWhy)
                            lpWhy.Add(c);
                        var lpStages = new List<object?>();
                        foreach (var t in DreamViewOverlay.LightStageTicks)
                            lpStages.Add(Math.Round(t / lpFreq, 3));
                        var lpStageCounts = new List<object?>();
                        foreach (var c in DreamViewOverlay.LightStageCounts)
                            lpStageCounts.Add(c);
                        var lpGather = new List<object?>();
                        foreach (var t in DreamViewOverlay.LightGatherTicks)
                            lpGather.Add(Math.Round(t / lpFreq, 3));
                        Write(resources, root, id, new() {
                            ["ms"] = lpMs, ["counts"] = lpCounts, ["why"] = lpWhy,
                            ["builds"] = DreamViewOverlay.EngineLightBuilds, ["scans"] = DreamViewOverlay.LightScans,
                            ["stage_ms"] = lpStages, ["stage_counts"] = lpStageCounts, ["gather_ms"] = lpGather,
                            ["epoch_by"] = new List<object?> {
                                DMISpriteSystem.LightEpochBy[0], DMISpriteSystem.LightEpochBy[1],
                                DMISpriteSystem.LightEpochBy[2], DMISpriteSystem.LightEpochBy[3]
                            },
                            ["marks_by_look"] = DMISpriteSystem.LightMarksByLook
                        });
                        break;
                    }
                    case "mapsplit": {
                        // mapsplit on|off|get: map draw ms by part since "on", and engine batch submit ms in each
                        if (parts.Length > 2 && parts[2] != "get") {
                            SetSwitch("DreamViewOverlay.SplitOn", DreamViewOverlay.SplitOn, v => DreamViewOverlay.SplitOn = v, parts[2] == "on");
                            DreamViewOverlay.SplitReset();
                        }

                        var ms = new Dictionary<string, object?>();
                        var submit = new Dictionary<string, object?>();
                        var alloc = new Dictionary<string, object?>();
                        var freq = System.Diagnostics.Stopwatch.Frequency / 1000.0;
                        for (var i = 0; i < DreamViewOverlay.SplitNames.Length; i++) {
                            ms[DreamViewOverlay.SplitNames[i]] = DreamViewOverlay.SplitTicks[i] / freq;
                            submit[DreamViewOverlay.SplitNames[i]] = DreamViewOverlay.SplitSubmit[i] / freq;
                            alloc[DreamViewOverlay.SplitNames[i]] = DreamViewOverlay.SplitAlloc[i];
                        }

                        Write(resources, root, id, new() {
                            ["on"] = DreamViewOverlay.SplitOn, ["ms"] = ms, ["submit_ms"] = submit, ["alloc_bytes"] = alloc,
                            ["frames_rendered"] = DreamViewOverlay.FramesRendered, ["frames_held"] = DreamViewOverlay.FramesHeld
                        });
                        break;
                    }
                    case "texkinds": {
                        // texkinds on|off|get: drawn sprites by texture kind, and changes of texture to each kind
                        if (parts.Length > 2 && parts[2] != "get") {
                            SetSwitch("DreamViewOverlay.TexKindWanted", DreamViewOverlay.TexKindWanted, v => DreamViewOverlay.TexKindWanted = v, parts[2] == "on");
                            DreamViewOverlay.ResetTexKinds();
                        }

                        var kinds = new Dictionary<string, object?>();
                        foreach (var (key, value) in DreamViewOverlay.TexKinds)
                            kinds[key] = value;
                        kinds["frames_rendered"] = DreamViewOverlay.FramesRendered;
                        Write(resources, root, id, kinds);
                        break;
                    }
                    case "holdmiss": {
                        // holdmiss on|off|get: count why map frames were not held (first changed sprite key)
                        if (parts.Length > 2 && parts[2] != "get") {
                            SetSwitch("DreamViewOverlay.HoldMissWanted", DreamViewOverlay.HoldMissWanted, v => DreamViewOverlay.HoldMissWanted = v, parts[2] == "on");
                            DreamViewOverlay.HoldMisses.Clear();
                        }

                        var misses = new Dictionary<string, object?>();
                        foreach (var (key, value) in DreamViewOverlay.HoldMisses)
                            misses[key] = value;
                        Write(resources, root, id, misses);
                        break;
                    }
                    case "holdwhy": {
                        // holdwhy on|off|get: what changed in the frames that were not held, by kind and by sprite, and
                        // the animated icon states in view. "on" starts the counts again
                        if (parts.Length > 2 && parts[2] != "get") {
                            SetSwitch("DreamViewOverlay.HoldWhyOn", DreamViewOverlay.HoldWhyOn, v => DreamViewOverlay.HoldWhyOn = v, parts[2] == "on");
                            if (parts[2] == "on")
                                DreamViewOverlay.ResetHoldWhy();
                        }

                        static Dictionary<string, object?> Most(Dictionary<string, int> counts) {
                            var most = new Dictionary<string, object?>();
                            foreach (var (k, v) in System.Linq.Enumerable.Take(System.Linq.Enumerable.OrderByDescending(counts, x => x.Value), 80))
                                most[k] = v;
                            return most;
                        }

                        var animated = IoCManager.Resolve<IOverlayManager>().TryGetOverlay<DreamViewOverlay>(out var whyView)
                            ? whyView.AnimatedStates() : new Dictionary<string, int>();
                        Write(resources, root, id, new() {
                            ["frames"] = DreamViewOverlay.HoldWhyFrames, ["held"] = DreamViewOverlay.HoldWhyHeld,
                            ["kinds"] = Most(DreamViewOverlay.HoldWhyKinds), ["alone"] = Most(DreamViewOverlay.HoldWhyAlone),
                            ["sets"] = Most(DreamViewOverlay.HoldWhySets), ["what"] = Most(DreamViewOverlay.HoldWhyWhat),
                            ["animated"] = Most(animated), ["animated_lights"] = DreamViewOverlay.AnimatedLights
                        });
                        break;
                    }
                    case "planestats": {
                        // planestats on|off|get: the planes of the last drawn map frame
                        if (parts.Length > 2 && parts[2] != "get")
                            SetSwitch("DreamViewOverlay.PlaneStatsWanted", DreamViewOverlay.PlaneStatsWanted, v => DreamViewOverlay.PlaneStatsWanted = v, parts[2] == "on");
                        Write(resources, root, id, new() { ["planes"] = DreamViewOverlay.PlaneStats.ConvertAll(s => (object?)s) });
                        break;
                    }
                    case "planereuse": {
                        // planereuse on|off|get: what a scrolling kept image of each plane could keep (PERF-16 part 5);
                        // "on" starts the counts again
                        if (parts.Length > 2 && parts[2] != "get") {
                            SetSwitch("DreamViewOverlay.PlaneReuseWanted", DreamViewOverlay.PlaneReuseWanted, v => DreamViewOverlay.PlaneReuseWanted = v, parts[2] == "on");
                            DreamViewOverlay.PlaneReuse.Clear();
                        }

                        Write(resources, root, id, DreamViewOverlay.PlaneReuseReport());
                        break;
                    }
                    case "turfbake": {
                        // turfbake on|off|get: still turfs a chunk bake could draw; "on" starts the counts again.
                        // turfbake skip 0|1|2: leave such turfs out of the frame (wrong picture, measure only)
                        if (parts.Length > 3 && parts[2] == "skip") {
                            DreamViewOverlay.TurfBakeSkip = int.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture);
                        } else if (parts.Length > 2 && parts[2] != "get") {
                            SetSwitch("DreamViewOverlay.TurfBakeWanted", DreamViewOverlay.TurfBakeWanted, v => DreamViewOverlay.TurfBakeWanted = v, parts[2] == "on");
                            DreamViewOverlay.TurfBake = new DreamViewOverlay.TurfBakeStats();
                        }

                        Write(resources, root, id, DreamViewOverlay.TurfBakeReport());
                        break;
                    }
                    case "particles": {
                        // Each particle system: live particles, mean and highest y (pixels, y up, from the atom centre)
                        Write(resources, root, id, ClientStateDump.Particles());
                        break;
                    }
                    case "ui": {
                        // The UI tree of the main window, three levels: type name visible size
                        var lines = new List<object?>();
                        void Walk(Robust.Client.UserInterface.Control c, int depth) {
                            lines.Add($"{new string(' ', depth * 2)}{c.GetType().Name} {c.Name} vis={c.Visible} {c.Size}");
                            if (depth < 3)
                                foreach (var child in c.Children)
                                    Walk(child, depth + 1);
                        }

                        Walk(IoCManager.Resolve<Robust.Client.UserInterface.IUserInterfaceManager>().RootControl, 0);
                        Write(resources, root, id, new() { ["tree"] = lines });
                        break;
                    }
                    case "size": {
                        // size W H: the main window's client area in pixels
                        IoCManager.Resolve<IClyde>().MainWindow.Size = new Vector2i(
                            int.Parse(parts[2], CultureInfo.InvariantCulture), int.Parse(parts[3], CultureInfo.InvariantCulture));
                        Write(resources, root, id, new() { ["done"] = "size" });
                        break;
                    }
                    case "focus":
                        // The skin control ("window.control") that has keyboard focus, or the UI type, or null
                        // text_input: the OS sends typed text to the focused control's window (SDL text input on)
                        Write(resources, root, id, new() {
                            ["focus"] = FocusedControl(interfaceManager),
                            ["text_input"] = IoCManager.Resolve<Robust.Client.UserInterface.IUserInterfaceManager>().KeyboardFocused?.Root?.Window?.TextInputActive ?? false,
                            // The OS focus of the main window (a test window in the background has none)
                            ["window_focused"] = IoCManager.Resolve<IClyde>().MainWindow.IsFocused
                        });
                        break;
                    case "context_close":
                        systems.GetEntitySystem<MouseInputSystem>().ContextMenu.CloseAll();
                        Write(resources, root, id, new() { ["done"] = "context_close" });
                        break;
                    case "menuhover": {
                        // menuhover LEVEL INDEX: the mouse stays on that entry of the right-click menu (0) or of its
                        // open verbs (1), as a real cursor: the UI finds the control under it each frame.
                        // menuhover off: the real cursor again.
                        var hoverInput = IoCManager.Resolve<Robust.Client.Input.IInputManager>();
                        var ui = IoCManager.Resolve<Robust.Client.UserInterface.IUserInterfaceManager>();
                        if (parts[2] == "off") {
                            hoverInput.TestMousePosition = null;
                            ui.UpdateHovered();
                            Write(resources, root, id, new() { ["done"] = "menuhover" });
                            break;
                        }

                        var row = systems.GetEntitySystem<MouseInputSystem>().ContextMenu.TestRow(
                            int.Parse(parts[2], CultureInfo.InvariantCulture), int.Parse(parts[3], CultureInfo.InvariantCulture));
                        if (row?.Root?.Window is not { } rowWindow) {
                            Write(resources, root, id, Error("no such menu entry"));
                            break;
                        }

                        // A menu opened this frame has no layout yet: the caller asks again
                        if (row.PixelSize.X == 0) {
                            Write(resources, root, id, Error("entry not laid out yet"));
                            break;
                        }

                        hoverInput.TestMousePosition = new ScreenCoordinates(new Vector2(
                            row.GlobalPixelPosition.X + row.PixelSize.X / 2f, row.GlobalPixelPosition.Y + row.PixelSize.Y / 2f), rowWindow.Id);
                        ui.UpdateHovered();
                        Write(resources, root, id, new() {
                            ["done"] = "menuhover",
                            ["hovered"] = (ui.CurrentlyHovered as Input.ContextMenu.MenuRow)?.Text
                        });
                        break;
                    }
                    case "completion": {
                        // The command bar's open completion list: entries and the highlighted one (-1: none)
                        var list = Controls.ControlInput.OpenList?.TestList();
                        Write(resources, root, id, new() {
                            ["items"] = list?.Items.ConvertAll(s => (object?)s), ["hilite"] = list?.Hilite ?? -1,
                            ["rows_y"] = list?.RowsY.ConvertAll(y => (object?)y)
                        });
                        break;
                    }
                    case "menus": {
                        // The open right-click menus, top menu first: entries and the one the keys highlight
                        var top = systems.GetEntitySystem<MouseInputSystem>().ContextMenu;
                        var open = new List<object?>();
                        if (top.Visible) {
                            open.Add(new Dictionary<string, object?> {
                                ["items"] = top.ItemNames().ConvertAll(s => (object?)s), ["hilite"] = top.Hilite
                            });
                            if (top.OpenVerbMenu is { } sub) {
                                open.Add(new Dictionary<string, object?> {
                                    ["items"] = sub.VerbNames().ConvertAll(s => (object?)s), ["hilite"] = sub.Hilite
                                });
                            }
                        }

                        Write(resources, root, id, new() { ["menus"] = open });
                        break;
                    }
                    case "wiggle": {
                        // wiggle x0 y0 x1 y1 frames [px py]: moves go on after the reply; frames 0 stops them. With
                        // px py: a press there right after the last move, and the reply then (the press's reply)
                        float W(int i) => float.Parse(parts[i], CultureInfo.InvariantCulture);
                        _wiggleA = new Vector2(W(2), W(3));
                        _wiggleB = new Vector2(W(4), W(5));
                        var before = _wiggleDone;
                        _wiggleLeft = int.Parse(parts[6], CultureInfo.InvariantCulture);
                        _wiggleDone = 0;
                        if (parts.Length > 8 && _wiggleLeft > 0) {
                            _wigglePress = new Vector2(W(7), W(8));
                            _wigglePressId = id;
                        } else {
                            Write(resources, root, id, new() { ["done"] = before });
                        }

                        break;
                    }
                    case "press":
                    case "release":
                        Write(resources, root, id, Button(interfaceManager,
                            float.Parse(parts[2], CultureInfo.InvariantCulture), float.Parse(parts[3], CultureInfo.InvariantCulture),
                            command == "press"));
                        break;
                    case "images": {
                        // Client images by holder: each image entity, whether it is here and has an appearance
                        var entities = IoCManager.Resolve<IEntityManager>();
                        var list = new List<object?>();
                        foreach (var (holder, images) in systems.GetEntitySystem<ClientImagesSystem>().TestDescribe()) {
                            var each = new List<object?>();
                            foreach (var net in images) {
                                var uid = entities.GetEntity(net);
                                entities.TryGetComponent<DMISpriteComponent>(uid, out var sprite);
                                each.Add(new Dictionary<string, object?> {
                                    ["net"] = net.Id, ["entity"] = uid.IsValid(),
                                    ["appearance"] = sprite?.Icon.Appearance != null,
                                    ["vis_contents"] = sprite?.Icon.Appearance?.VisContents.Length
                                });
                            }

                            list.Add(new Dictionary<string, object?> { ["holder"] = holder, ["images"] = each });
                        }

                        Write(resources, root, id, new() { ["images"] = list });
                        break;
                    }
                    case "acttime": {
                        // acttime move|screen|output keydown KEY | command TEXT | click X Y
                        // Performs the action and returns the ms until our mob's drawn position or client.screen changes,
                        // or an output() arrives.
                        _actWatch = parts[2];
                        _actBefore = ActState(interfaceManager);
                        _pendingActId = id;
                        _actClock.Restart();
                        if (parts[3] == "command") {
                            interfaceManager.RunCommand(parts[4]);
                            break;
                        }

                        var actInput = IoCManager.Resolve<Robust.Client.Input.IInputManager>();
                        var actKey = Robust.Client.Input.Keyboard.Key.MouseLeft;
                        if (parts[3] == "keydown")
                            actKey = Enum.Parse<Robust.Client.Input.Keyboard.Key>(parts[4]);
                        else if (MapPoint(interfaceManager, float.Parse(parts[4], CultureInfo.InvariantCulture),
                                     float.Parse(parts[5], CultureInfo.InvariantCulture)) is { } actPoint)
                            actInput.TestMousePosition = actPoint.Global;
                        try {
                            actInput.KeyDown(new Robust.Client.Input.KeyEventArgs(actKey, false, false, false, false, false, 0));
                            if (parts[3] == "click")
                                actInput.KeyUp(new Robust.Client.Input.KeyEventArgs(actKey, false, false, false, false, false, 0));
                        } finally {
                            actInput.TestMousePosition = null;
                        }

                        break;
                    }
                    case "movetime": {
                        // movetime ICON_STATE COMMAND: run the command, answer with the ms to the first frame the
                        // map entity with that icon_state has moved (key-to-move time, no probe round trips in it)
                        var entities = IoCManager.Resolve<IEntityManager>();
                        var query = entities.AllEntityQueryEnumerator<DMISpriteComponent, TransformComponent>();
                        _moveUid = EntityUid.Invalid;
                        while (query.MoveNext(out var uid, out var sprite, out var xform)) {
                            if (sprite.Icon.Appearance?.IconState == parts[2] && xform.GridUid != null) {
                                _moveUid = uid;
                                _moveFrom = xform.LocalPosition;
                                break;
                            }
                        }

                        if (!_moveUid.IsValid()) {
                            Write(resources, root, id, Error($"no map entity with icon_state '{parts[2]}'"));
                            break;
                        }

                        _pendingMoveId = id;
                        _moveClock.Restart();
                        interfaceManager.RunCommand(parts[3]);
                        break;
                    }
                    case "track":
                        // track ICON_STATE MS: each frame for MS ms, [ms, pixel_y of each map entity with that
                        // icon_state, left to right], as drawn (animations included); one reply at the end
                        // track ICON_STATE MS xy: each frame all such entities, found again each frame (new ones
                        // too): [ms, [net id, world x, world y, pixel_x, pixel_y] ...], position in tiles, as drawn;
                        // also "times": for each row [game time (CurTime) ms, map frames drawn, frame clock ms]
                        // (xy: ICON_STATE may be "a|b|pre*": more states in one film)
                        _trackState = parts[2];
                        _trackMs = double.Parse(parts[3], CultureInfo.InvariantCulture);
                        // xys: as xy, and the icon_state as a sixth value of each entity
                        _trackXY = parts.Length > 4 && parts[4] is "xy" or "xys";
                        _trackState6 = parts.Length > 4 && parts[4] == "xys";
                        // track ICON_STATE MS img: each frame [ms, eye x, eye y, mean x, mean y, count] of the
                        // client images on turfs with that icon_state (in tiles)
                        _trackImg = parts.Length > 4 && parts[4] == "img";
                        // track - MS eye: each frame [ms, game time ms, frames drawn, eye x, eye y, mob x, mob y,
                        // mob end x, mob end y, glide size, last server tick, mob world x, mob world y, eye turn
                        // degrees, main map up, frame clock ms] (mob: the attached entity; end: its glide end; x/y
                        // local to its grid; frame clock: FrameClockSystem.FrameStart, what the frame is drawn for)
                        _trackEye = parts.Length > 4 && parts[4] == "eye";
                        // track - MS sight: the names of the drawn turfs; rows [ms, frame, added, removed] for frames
                        // that changed (the first row: all), "frames": frames looked at
                        _trackSight = parts.Length > 4 && parts[4] == "sight";
                        _sightLast.Clear();
                        _sightFrames = 0;
                        _trackUids = null;
                        _trackRows.Clear();
                        _trackTimes.Clear();
                        _trackClock.Restart();
                        _pendingTrackId = id;
                        break;
                    case "js":
                        // js CONTROL SCRIPT: run a script in a browser control's page (it can report with odlog)
                        // (a browse() popup by its window id too). A script reports back with
                        // byond://odlog?text=probe:<text>; "jsreplies" gives those texts.
                        if (interfaceManager.FindElementWithId(parts[2]) is Controls.ControlBrowser browser) {
                            browser.TestRunScript(parts[3]);
                            Write(resources, root, id, new() { ["done"] = "js" });
                        } else if (interfaceManager is DreamInterfaceManager jsManager &&
                                   jsManager.TryGetBrowsePopup(parts[2], out var jsPopup)) {
                            jsPopup.Browser.TestRunScript(parts[3]);
                            Write(resources, root, id, new() { ["done"] = "js" });
                        } else {
                            Write(resources, root, id, Error($"no browser '{parts[2]}'"));
                        }

                        break;
                    case "findbar": {
                        // findbar CONTROL: the find in page bar of a browser (or browse() popup): open, matches, active
                        Controls.ControlBrowser? findBrowser = interfaceManager.FindElementWithId(parts[2]) as Controls.ControlBrowser;
                        if (findBrowser == null && interfaceManager is DreamInterfaceManager findManager &&
                            findManager.TryGetBrowsePopup(parts[2], out var findPopup))
                            findBrowser = findPopup.Browser;
                        if (findBrowser == null) {
                            Write(resources, root, id, Error($"no browser '{parts[2]}'"));
                            break;
                        }

                        Write(resources, root, id, new() {
                            ["open"] = findBrowser.FindBarOpen, ["count"] = findBrowser.LastFindResult.Count,
                            ["active"] = findBrowser.LastFindResult.ActiveMatch, ["final"] = findBrowser.LastFindResult.Final
                        });
                        break;
                    }
                    case "zoom": {
                        // zoom CONTROL [LEVEL]: a browser's page zoom level (CEF scale); LEVEL sets it first
                        Controls.ControlBrowser? zoomBrowser = interfaceManager.FindElementWithId(parts[2]) as Controls.ControlBrowser;
                        if (zoomBrowser == null && interfaceManager is DreamInterfaceManager zoomManager &&
                            zoomManager.TryGetBrowsePopup(parts[2], out var zoomPopup))
                            zoomBrowser = zoomPopup.Browser;
                        if (zoomBrowser == null) {
                            Write(resources, root, id, Error($"no browser '{parts[2]}'"));
                            break;
                        }

                        if (parts.Length > 4 && parts[3] == "wheel") {
                            // zoom CONTROL wheel DY: a wheel turn with Ctrl held, as a player zooms a page
                            if (zoomBrowser.TestPageMiddle is not { } middle) {
                                Write(resources, root, id, Error("browser has no window"));
                                break;
                            }

                            // A focused browser takes the Ctrl key itself: then the input manager does not see it held
                            var zoomUi = IoCManager.Resolve<Robust.Client.UserInterface.IUserInterfaceManager>();
                            zoomUi.KeyboardFocused?.ReleaseKeyboardFocus();
                            var zoomInput = IoCManager.Resolve<Robust.Client.Input.IInputManager>();
                            var ctrl = Robust.Client.Input.Keyboard.Key.Control;
                            zoomInput.KeyDown(new Robust.Client.Input.KeyEventArgs(ctrl, false, false, true, false, false, 0));
                            zoomUi.TestMouseWheel(
                                new Robust.Client.Input.MouseWheelEventArgs(
                                    new Vector2(0, float.Parse(parts[4], CultureInfo.InvariantCulture)), middle));
                            zoomInput.KeyUp(new Robust.Client.Input.KeyEventArgs(ctrl, false, false, true, false, false, 0));
                        } else if (parts.Length > 3) {
                            zoomBrowser.TestZoomLevel = double.Parse(parts[3], CultureInfo.InvariantCulture);
                        }
                        Write(resources, root, id, new() {
                            ["level"] = zoomBrowser.TestZoomLevel,
                            ["under"] = zoomBrowser.TestPageMiddle is { } at
                                ? IoCManager.Resolve<Robust.Client.UserInterface.IUserInterfaceManager>().MouseGetControl(at)?.GetType().Name
                                : null
                        });
                        break;
                    }
                    case "jsreplies": {
                        var replies = new List<object?>();
                        while (JsReplies.TryDequeue(out var reply))
                            replies.Add(reply);
                        Write(resources, root, id, new() { ["replies"] = replies });
                        break;
                    }
                    case "framering": {
                        // framering get FROM | finish on|off | spin MS (-1: spin all; 0: off) | cap FPS: drawn frames since index
                        // FROM as rows [render start, map, swap start, swap end, GL finish, compositor wait] (ms;
                        // needs perf display 2), PERF-17
                        var freqMs = System.Diagnostics.Stopwatch.Frequency / 1000.0;
                        var what = parts.Length > 2 ? parts[2] : "get";
                        if (what == "finish")
                            SetSwitch("Robust.Shared.Timing.LoopStats.FinishBeforeFrame", Robust.Shared.Timing.LoopStats.FinishBeforeFrame, v => Robust.Shared.Timing.LoopStats.FinishBeforeFrame = v, parts.Length > 3 && parts[3] == "on");
                        else if (what == "calibrate")
                            SetSwitch("Robust.Shared.Timing.LoopStats.Calibrate", Robust.Shared.Timing.LoopStats.Calibrate, v => Robust.Shared.Timing.LoopStats.Calibrate = v, parts.Length > 3 && parts[3] == "on");
                        else if (what == "spin") {
                            var spinMs = parts.Length > 3 ? double.Parse(parts[3], CultureInfo.InvariantCulture) : 0;
                            Robust.Shared.Timing.LoopStats.LimitSpinTicks = spinMs < 0 ? long.MaxValue / 4 : (long)(spinMs * freqMs);
                        } else if (what == "cap") // as client.fps, till the next client info
                            IoCManager.Resolve<IGameController>().ContentMaxFps = int.Parse(parts[3], CultureInfo.InvariantCulture);

                        var count = Robust.Shared.Timing.LoopStats.FramesInRing;
                        var from = what == "get" && parts.Length > 3 ? long.Parse(parts[3], CultureInfo.InvariantCulture) : count;
                        from = Math.Max(from, count - Robust.Shared.Timing.LoopStats.FrameRing + 1);
                        var rows = new List<object?>();
                        for (var f = from; f < count; f++) {
                            var i = (int)(f % Robust.Shared.Timing.LoopStats.FrameRing);
                            rows.Add(new List<object?> {
                                Math.Round(Robust.Shared.Timing.LoopStats.FrameRenderStart[i] / freqMs, 4),
                                Math.Round(Robust.Shared.Timing.LoopStats.FrameMap[i] / freqMs, 4),
                                Math.Round(Robust.Shared.Timing.LoopStats.FrameSwapStart[i] / freqMs, 4),
                                Math.Round(Robust.Shared.Timing.LoopStats.FrameSwapEnd[i] / freqMs, 4),
                                Math.Round(Robust.Shared.Timing.LoopStats.FrameFinish[i] / freqMs, 4),
                                Math.Round(Robust.Shared.Timing.LoopStats.FrameFlush[i] / freqMs, 4),
                                Robust.Shared.Timing.LoopStats.FrameCpu[i],
                                Math.Round(Robust.Shared.Timing.LoopStats.FrameCalAlu[i] / freqMs, 4),
                                Math.Round(Robust.Shared.Timing.LoopStats.FrameCalMem[i] / freqMs, 4),
                                Math.Round(Robust.Shared.Timing.LoopStats.FrameSetInterval[i] / freqMs, 4),
                                Math.Round(Robust.Shared.Timing.LoopStats.FrameSwapWindow[i] / freqMs, 4)
                            });
                        }

                        Write(resources, root, id, new() {
                            ["next"] = count, ["rows"] = rows, ["finish"] = Robust.Shared.Timing.LoopStats.FinishBeforeFrame,
                            ["spin_ms"] = Robust.Shared.Timing.LoopStats.LimitSpinTicks / freqMs,
                            ["interval_sets"] = Robust.Shared.Timing.LoopStats.SwapIntervalSets,
                            ["frames"] = IoCManager.Resolve<IClyde>().GetFrameStats(false).Frames,
                            ["now_ms"] = System.Diagnostics.Stopwatch.GetTimestamp() / freqMs
                        });
                        break;
                    }
                    case "loopstats": {
                        // loopstats: the main loop's parts since start, cumulative (Stopwatch ms; needs the perf
                        // display on: LoopStats.On), GC counts and pause, main thread bytes allocated (PERF-16 part 3)
                        var freqMs = System.Diagnostics.Stopwatch.Frequency / 1000.0;
                        var fs = IoCManager.Resolve<IClyde>().GetFrameStats(false);
                        Write(resources, root, id, new() {
                            ["on"] = Robust.Shared.Timing.LoopStats.On, ["passes"] = Robust.Shared.Timing.LoopStats.Passes,
                            ["frames"] = fs.Frames,
                            ["input_ms"] = Robust.Shared.Timing.LoopStats.InputTicks / freqMs,
                            ["tick_ms"] = Robust.Shared.Timing.LoopStats.TickTicks / freqMs,
                            ["update_ms"] = Robust.Shared.Timing.LoopStats.UpdateTicks / freqMs,
                            ["render_ms"] = Robust.Shared.Timing.LoopStats.RenderTicks / freqMs,
                            ["ui_ms"] = fs.UiTicks / freqMs, ["swap_ms"] = fs.SwapTicks / freqMs,
                            ["submit_ms"] = fs.SubmitTicks / freqMs,
                            ["map_ms"] = (PerfDisplay.Instance?.MapTicksTotal ?? 0) / freqMs,
                            ["states"] = PerfDisplay.Instance?.StatesApplied ?? 0,
                            ["alloc_bytes"] = Robust.Shared.Timing.LoopStats.ThreadAllocatedBytes,
                            ["gc0"] = Robust.Shared.Timing.LoopStats.GcCount(0), ["gc1"] = Robust.Shared.Timing.LoopStats.GcCount(1),
                            ["gc2"] = Robust.Shared.Timing.LoopStats.GcCount(2),
                            ["gc_pause_ms"] = Robust.Shared.Timing.LoopStats.GcPauseTotal.TotalMilliseconds,
                            ["gpu_frames"] = fs.GpuFrames, ["gpu_ms"] = fs.GpuMsTotal
                        });
                        break;
                    }
                    case "browsers": {
                        // browsers: each browser control of the skin and each browse() popup: page frames painted
                        // since start, and if it shows (PERF-16 part 3)
                        var list = new List<object?>();
                        if (interfaceManager is DreamInterfaceManager manager) {
                            foreach (var window in manager.Windows.Values) {
                                foreach (var control in window.ChildControls) {
                                    if (control is OpenDreamClient.Interface.Controls.ControlBrowser skinBrowser)
                                        list.Add(new Dictionary<string, object?> {
                                            ["name"] = control.UIElement.Name, ["window"] = window.UIElement.Name,
                                            ["paints"] = skinBrowser.PaintCount, ["visible"] = control.UIElement.VisibleInTree,
                                            ["in_tree"] = control.UIElement.IsInsideTree, ["window_shown"] = skinBrowser.WindowShown
                                        });
                                }
                            }

                            foreach (var (name, popup) in manager.TestBrowsePopups)
                                list.Add(new Dictionary<string, object?> {
                                    ["name"] = name, ["window"] = "popup", ["paints"] = popup.Browser.PaintCount,
                                    ["visible"] = popup.IsShown
                                });
                        }

                        Write(resources, root, id, new() { ["browsers"] = list });
                        break;
                    }
                    case "popups": {
                        // browse() popups: title bar text, close button and mark sizes
                        var list = new List<object?>();
                        if (interfaceManager is DreamInterfaceManager manager) {
                            foreach (var (name, popup) in manager.TestBrowsePopups) {
                                var (button, mark) = popup.CloseSizes;
                                list.Add(new Dictionary<string, object?> {
                                    ["name"] = name, ["title"] = popup.TitleText, ["title_shown"] = popup.TitleShown,
                                    ["close_w"] = button.X, ["close_h"] = button.Y, ["mark_w"] = mark.X, ["mark_h"] = mark.Y,
                                    // Frames drawn since the page was sent, and those with a page frame of another size
                                    ["drawn"] = popup.Browser.DrawnFrames, ["stale"] = popup.Browser.StaleFrames,
                                    ["first_frame"] = popup.Browser.FirstFrame, ["sizes"] = popup.Browser.DrawnSizes,
                                    // Shows after a wait, and those that ended with no page frame at the window's size
                                    ["shows"] = popup.Shows, ["show_timeouts"] = popup.ShowTimeouts,
                                    // Page frames the browser painted, and if the window is shown
                                    ["paints"] = popup.Browser.PaintCount, ["visible"] = popup.IsShown,
                                    // Size changes with no page frame at the new size for 250 ms, and the longest wait
                                    ["paint_stalls"] = popup.Browser.PaintStalls, ["paint_lag_max"] = popup.Browser.PaintLagMaxMs,
                                    // Place in pixels in the game window, its size, and if it is over all other windows
                                    ["x"] = popup.PixelRect.Left, ["y"] = popup.PixelRect.Top,
                                    ["w"] = popup.PixelRect.Width, ["h"] = popup.PixelRect.Height,
                                    ["room_w"] = popup.RoomPixels.X, ["room_h"] = popup.RoomPixels.Y, ["front"] = popup.IsAtFront
                                });
                            }
                        }

                        Write(resources, root, id, new() { ["popups"] = list });
                        break;
                    }
                    case "sounds":
                        // sounds [clear]: each sound message, how it was played and its OpenAL values; the listener
                        if (IoCManager.Resolve<OpenDreamClient.Audio.IDreamSoundEngine>() is OpenDreamClient.Audio.DreamSoundEngine soundEngine)
                            Write(resources, root, id, soundEngine.DescribeLog(parts.Length > 2 && parts[2] == "clear"));
                        else
                            Write(resources, root, id, Error("no sound engine"));
                        break;
                    case "keys":
                        // keys TEXT: SendKeys syntax, to whatever has keyboard focus (as the OS window's key events)
                        Write(resources, root, id, new() { ["done"] = Prompts.PromptTestHook.SendKeys(parts[2]) });
                        break;
                    case "viewports":
                        // Map control viewports (render targets) made and not disposed yet
                        Write(resources, root, id, new() { ["live"] = OpenDreamClient.Interface.Controls.UI.ScalingViewport.LiveViewports });
                        break;
                    case "winget":
                        // As DM's winget() gets it (true/false, not 1/0)
                        Write(resources, root, id, new() { ["value"] = interfaceManager.WinGet(parts[2], parts[3], forceSnowflake: true) });
                        break;
                    case "wheel": {
                        // wheel X Y DY [shift|ctrl|alt ...]: DY in notches, + is up
                        if (MapPoint(interfaceManager, float.Parse(parts[2], CultureInfo.InvariantCulture),
                                float.Parse(parts[3], CultureInfo.InvariantCulture)) is not { } point) {
                            Write(resources, root, id, Error("no default map"));
                            break;
                        }

                        var mods = new HashSet<string>(parts[5..]);
                        interfaceManager.DefaultMap!.MouseWheelAt(point.Relative, point.Global,
                            new Vector2(0, float.Parse(parts[4], CultureInfo.InvariantCulture)),
                            mods.Contains("shift"), mods.Contains("ctrl"), mods.Contains("alt"));
                        Write(resources, root, id, new() { ["done"] = "wheel" });
                        break;
                    }
                    case "pick":
                    case "hover":
                        Write(resources, root, id, Point(interfaceManager, systems,
                            float.Parse(parts[2], CultureInfo.InvariantCulture), float.Parse(parts[3], CultureInfo.InvariantCulture),
                            command == "hover"));
                        break;
                    case "pointer": {
                        // pointer: read only. The real pointer as the UI has it, the map's last hover and its place
                        // in render pixels, and the map's box (window pixels)
                        var ui = IoCManager.Resolve<Robust.Client.UserInterface.IUserInterfaceManager>();
                        var pointerMap = interfaceManager.DefaultMap;
                        if (pointerMap == null) {
                            Write(resources, root, id, Error("no default map"));
                            break;
                        }

                        var pointerVp = pointerMap.Viewport;
                        var pointerBox = pointerVp.GetDrawBox();
                        var mouse = ui.MousePositionScaled;
                        var hovered = pointerMap.TestAtomUnderMouse;
                        Write(resources, root, id, new() {
                            ["mouse"] = $"{mouse.Position.X:0.#},{mouse.Position.Y:0.#} window {mouse.Window}",
                            ["ui_scale"] = pointerVp.UIScale,
                            ["map_global"] = $"{pointerVp.GlobalPixelPosition.X},{pointerVp.GlobalPixelPosition.Y}",
                            ["map_size"] = $"{pointerVp.PixelSize.X}x{pointerVp.PixelSize.Y}",
                            ["draw_box"] = $"{pointerBox.Left},{pointerBox.Top} {pointerBox.Width}x{pointerBox.Height}",
                            ["viewport"] = $"{pointerVp.ViewportSize.X}x{pointerVp.ViewportSize.Y}",
                            ["hover_rel"] = $"{pointerMap.TestLastMouseRelative.X:0.#},{pointerMap.TestLastMouseRelative.Y:0.#}",
                            ["hover"] = hovered == null ? null : Describe(hovered.Value),
                            ["hover_name"] = hovered == null ? null
                                : systems.GetEntitySystem<ClientAppearanceSystem>().GetNameUnformatted(hovered.Value),
                            ["main_window"] = $"{IoCManager.Resolve<IClyde>().MainWindow.Size.X}x{IoCManager.Resolve<IClyde>().MainWindow.Size.Y}"
                        });
                        break;
                    }
                    case "viewcount": {
                        // viewcount: PERF-28, what a smaller sent area would hold. The client's entities: all, those on
                        // the eye's map, and those whose place is in the view (client.view) widened by 0, 1, 2, 4, 8 tiles
                        var em = IoCManager.Resolve<IEntityManager>();
                        var eyePos = IoCManager.Resolve<IEyeManager>().CurrentEye.Position;
                        var viewport = interfaceManager.DefaultMap?.Viewport;
                        var iconSize = Math.Max(interfaceManager.IconSize, 1);
                        var half = viewport != null ? (Vector2)viewport.ViewportSize / iconSize / 2 : new Vector2(7.5f, 7.5f);
                        var margins = new[] { 0, 1, 2, 4, 8 };
                        var within = new int[margins.Length];
                        int all = 0, onMap = 0;
                        var xformSys = em.System<SharedTransformSystem>();
                        var q = em.AllEntityQueryEnumerator<TransformComponent>();
                        while (q.MoveNext(out var xform)) {
                            all++;
                            if (xform.MapID != eyePos.MapId)
                                continue;
                            onMap++;
                            var d = xformSys.GetWorldPosition(xform) - eyePos.Position;
                            for (var m = 0; m < margins.Length; m++) {
                                if (Math.Abs(d.X) <= half.X + margins[m] && Math.Abs(d.Y) <= half.Y + margins[m])
                                    within[m]++;
                            }
                        }

                        var withinList = new List<object?>();
                        foreach (var v in within)
                            withinList.Add(v);
                        Write(resources, root, id, new() {
                            ["all"] = all, ["on_map"] = onMap, ["view_tiles"] = $"{half.X * 2}x{half.Y * 2}",
                            ["within"] = withinList, ["margins"] = "0 1 2 4 8"
                        });
                        break;
                    }
                    case "statethrow": {
                        // statethrow [NET N]: the next N sprite states of entity NET throw in the handler (-1: until
                        // "statethrow 0 0"); gives the counts and the entities the client has
                        // (statethrow full: ask the server for a full state, as the engine does on a missing entity)
                        if (parts.Length > 2 && parts[2] == "full")
                            IoCManager.Resolve<Robust.Client.GameStates.IClientGameStateManager>().RequestFullState();
                        else if (parts.Length > 3) {
                            Rendering.DMISpriteSystem.TestThrowEntity = int.Parse(parts[2], CultureInfo.InvariantCulture);
                            Rendering.DMISpriteSystem.TestThrowsLeft = int.Parse(parts[3], CultureInfo.InvariantCulture);
                        }

                        Write(resources, root, id, new() {
                            ["thrown"] = Rendering.DMISpriteSystem.TestThrown,
                            ["left"] = Rendering.DMISpriteSystem.TestThrowsLeft,
                            ["sprites_removed"] = Rendering.DMISpriteSystem.SpritesRemoved,
                            ["entities"] = IoCManager.Resolve<IEntityManager>().EntityCount,
                            ["state_exceptions"] = Robust.Client.GameStates.ClientGameStateManager.StateExceptions,
                            ["resends_asked"] = Robust.Client.GameStates.ClientGameStateManager.ResendsAsked,
                            ["resends_held"] = Robust.Client.GameStates.ClientGameStateManager.ResendsHeld,
                            ["full_requests"] = Robust.Client.GameStates.ClientGameStateManager.FullRequests,
                            ["full_cut"] = Robust.Client.GameStates.ClientGameStateManager.FullStatesCut,
                            ["full_deleted"] = Robust.Client.GameStates.ClientGameStateManager.FullStateDeleted
                        });
                        break;
                    }
                    case "pickgrid": {
                        // left top right bottom step: the name under each point, rows top to bottom, in one command
                        var g = new int[5];
                        for (var i = 0; i < 5; i++)
                            g[i] = int.Parse(parts[2 + i], CultureInfo.InvariantCulture);
                        var names = new List<object?>();
                        for (var py = g[1]; py < g[3]; py += g[4]) {
                            for (var px = g[0]; px < g[2]; px += g[4])
                                names.Add(Point(interfaceManager, systems, px + 0.5f, py + 0.5f, false).GetValueOrDefault("name"));
                        }

                        Write(resources, root, id, new() { ["names"] = names });
                        break;
                    }
                    case "contextgrid": {
                        // left top right bottom step: the right-click menu's entries at each point, rows top to bottom
                        var g = new int[5];
                        for (var i = 0; i < 5; i++)
                            g[i] = int.Parse(parts[2 + i], CultureInfo.InvariantCulture);
                        var gridMenu = systems.GetEntitySystem<MouseInputSystem>().ContextMenu;
                        var menus = new List<object?>();
                        for (var py = g[1]; py < g[3]; py += g[4]) {
                            for (var px = g[0]; px < g[2]; px += g[4]) {
                                if (MapPoint(interfaceManager, px + 0.5f, py + 0.5f) is not { } gridPoint)
                                    continue;
                                gridMenu.RepopulateEntities(interfaceManager.DefaultMap!.Viewport, gridPoint.Relative, gridPoint.Global);
                                menus.Add(gridMenu.ItemNames().ConvertAll(n => (object?)n));
                            }
                        }

                        Write(resources, root, id, new() { ["menus"] = menus });
                        break;
                    }
                    default:
                        Write(resources, root, id, Error($"unknown command '{command}'"));
                        break;
                }
            } catch (Exception e) {
                Write(resources, root, id, Error(e.Message));
            }
        }
    }

    /// <summary>The Nth top button of a menu bar, in order, or null</summary>
    private static Robust.Client.UserInterface.Control? MenuBarButton(Robust.Client.UserInterface.Controls.MenuBar? bar, int index) {
        if (bar == null)
            return null;

        var found = new List<Robust.Client.UserInterface.Control>();
        void Walk(Robust.Client.UserInterface.Control c) {
            foreach (var child in c.Children) {
                if (child is Robust.Client.UserInterface.Controls.MenuBar.MenuTopButton)
                    found.Add(child);
                else
                    Walk(child);
            }
        }

        Walk(bar);
        return index < found.Count ? found[index] : null;
    }

    private static void DumpFrame(IResourceManager resources, ResPath root) {
        if (_dumpQueued < _dumpAsked) {
            var frame = _dumpQueued++;
            var ms = _dumpClock.Elapsed.TotalMilliseconds;
            IoCManager.Resolve<IClyde>().Screenshot(ScreenshotType.Final, image => {
                _dumpGot++;
                var last = _dumpKept.Count > 0 ? _dumpKept[^1].Image : null;
                if (last != null && last.Width == image.Width && last.Height == image.Height &&
                    last.GetPixelSpan().SequenceEqual(image.GetPixelSpan())) {
                    _dumpIndex.Add($"{frame} {ms:F1} same");
                    image.Dispose();
                } else if (_dumpKept.Count >= _dumpMaxKept) {
                    _dumpIndex.Add($"{frame} {ms:F1} dropped");
                    image.Dispose();
                } else {
                    _dumpIndex.Add($"{frame} {ms:F1} kept");
                    _dumpKept.Add((image, frame, ms));
                }
            });
            return;
        }

        if (_dumpGot < _dumpAsked)
            return;

        var dir = root / "framedump";
        if (resources.UserData.Exists(dir)) {
            foreach (var file in resources.UserData.DirectoryEntries(dir))
                resources.UserData.Delete(dir / file);
        }

        resources.UserData.CreateDir(dir);
        foreach (var (image, frame, ms) in _dumpKept) {
            using (var stream = resources.UserData.OpenWrite(dir / $"{frame:D4}_{(int)ms:D6}.png"))
                image.SaveAsPng(stream);
            image.Dispose();
        }

        using (var writer = resources.UserData.OpenWriteText(dir / "index.txt"))
            writer.Write(string.Join('\n', _dumpIndex) + "\n");
        Write(resources, root, _pendingDumpId!, new() {
            ["frames"] = _dumpAsked, ["kept"] = _dumpKept.Count, ["ms"] = _dumpClock.Elapsed.TotalMilliseconds
        });
        _dumpKept.Clear();
        _pendingDumpId = null;
    }

    private static void TrackFrame(IResourceManager resources, ResPath root) {
        var entities = IoCManager.Resolve<IEntityManager>();
        if (_trackSight) {
            if (IoCManager.Resolve<IOverlayManager>().TryGetOverlay<DreamViewOverlay>(out var sightView)) {
                sightView.ProbeDrawnTurfs(_sightNow);
                var added = new List<string>();
                var removed = new List<string>();
                foreach (var n in _sightNow) {
                    if (!_sightLast.Contains(n))
                        added.Add(n);
                }

                foreach (var n in _sightLast) {
                    if (!_sightNow.Contains(n))
                        removed.Add(n);
                }

                if (added.Count > 0 || removed.Count > 0) {
                    _trackRows.Add(new List<object?> { Math.Round(_trackClock.Elapsed.TotalMilliseconds, 1), _sightFrames,
                        string.Join(",", added), string.Join(",", removed) });
                }

                _sightLast.Clear();
                _sightLast.UnionWith(_sightNow);
                _sightFrames++;
            }

            if (_trackClock.Elapsed.TotalMilliseconds < _trackMs)
                return;
            Write(resources, root, _pendingTrackId!, new() { ["rows"] = new List<object?>(_trackRows), ["frames"] = _sightFrames });
            _trackRows.Clear();
            _pendingTrackId = null;
            return;
        }

        if (_trackEye) {
            var timing = IoCManager.Resolve<Robust.Client.Timing.IClientGameTiming>();
            var eyePos = IoCManager.Resolve<IEyeManager>().CurrentEye.Position.Position;
            var eyeRow = new List<object?> { Math.Round(_trackClock.Elapsed.TotalMilliseconds, 2),
                Math.Round(timing.CurTime.TotalMilliseconds, 2), FramesDrawn, Math.Round(eyePos.X, 4), Math.Round(eyePos.Y, 4) };
            var mob = IoCManager.Resolve<Robust.Client.Player.IPlayerManager>().LocalSession?.AttachedEntity;
            if (mob is { } m && entities.TryGetComponent<TransformComponent>(m, out var mx)) {
                var drawn = mx.LocalPosition;
                var end = entities.System<AtomGlideSystem>().TryGetLogicalPosition(m, mx, out var e) ? e : drawn;
                entities.TryGetComponent<DMISpriteComponent>(m, out var mobSprite);
                eyeRow.Add(Math.Round(drawn.X, 4));
                eyeRow.Add(Math.Round(drawn.Y, 4));
                eyeRow.Add(Math.Round(end.X, 4));
                eyeRow.Add(Math.Round(end.Y, 4));
                eyeRow.Add(mobSprite?.Icon.GlideSize);
            } else {
                for (var i = 0; i < 5; i++)
                    eyeRow.Add(null);
            }

            eyeRow.Add(timing.LastRealTick.Value);
            // The mob as drawn on the engine map (world place: across grids), and the eye's drawn turn
            if (mob is { } wm && entities.TryGetComponent<TransformComponent>(wm, out var wx)) {
                var world = entities.System<SharedTransformSystem>().GetWorldPosition(wx);
                eyeRow.Add(Math.Round(world.X, 4));
                eyeRow.Add(Math.Round(world.Y, 4));
            } else {
                eyeRow.Add(null);
                eyeRow.Add(null);
            }

            eyeRow.Add(Math.Round(IoCManager.Resolve<IEyeManager>().CurrentEye.Rotation.Degrees, 3));
            eyeRow.Add(Math.Round(DrawnUp, 3)); // The main map's up as a world angle, degrees (SHUTTLE-12 ease)
            eyeRow.Add(Math.Round(FrameClockSystem.FrameStart.TotalMilliseconds, 3)); // The frame's clock (drawn for it)
            _trackRows.Add(eyeRow);
            if (_trackClock.Elapsed.TotalMilliseconds < _trackMs)
                return;

            Write(resources, root, _pendingTrackId!, new() { ["rows"] = new List<object?>(_trackRows) });
            _trackRows.Clear();
            _pendingTrackId = null;
            return;
        }

        if (_trackImg) {
            var eye = IoCManager.Resolve<IEyeManager>().CurrentEye.Position.Position;
            double sx = 0, sy = 0;
            int n = 0;
            foreach (var (holder, images) in entities.System<ClientImagesSystem>().TestDescribe()) {
                if (!holder.StartsWith("turf:"))
                    continue;
                var xyz = holder.Substring(5).Split(',');
                foreach (var net in images) {
                    if (!entities.TryGetComponent<DMISpriteComponent>(entities.GetEntity(net), out var sprite) ||
                        sprite.Icon.Appearance?.IconState != _trackState)
                        continue;
                    sx += double.Parse(xyz[0], CultureInfo.InvariantCulture);
                    sy += double.Parse(xyz[1], CultureInfo.InvariantCulture);
                    n++;
                }
            }

            var imgRow = new List<object?> { (float)Math.Round(_trackClock.Elapsed.TotalMilliseconds, 1),
                (float)Math.Round(eye.X, 3), (float)Math.Round(eye.Y, 3),
                n > 0 ? (float)Math.Round(sx / n, 3) : null, n > 0 ? (float)Math.Round(sy / n, 3) : null, n };
            _trackRows.Add(imgRow);
            if (_trackClock.Elapsed.TotalMilliseconds < _trackMs)
                return;

            Write(resources, root, _pendingTrackId!, new() { ["rows"] = new List<object?>(_trackRows) });
            _trackRows.Clear();
            _pendingTrackId = null;
            return;
        }

        if (_trackXY) {
            var xformSystem = entities.System<SharedTransformSystem>();
            var xyRow = new List<object?> { (float)Math.Round(_trackClock.Elapsed.TotalMilliseconds, 1) };
            var all = entities.AllEntityQueryEnumerator<DMISpriteComponent, TransformComponent>();
            while (all.MoveNext(out var uid, out var sprite, out var xform)) {
                if (sprite.Icon.Appearance is not { } look || !TrackMatches(look.IconState) || xform.GridUid == null)
                    continue;
                var (px, py) = (look.PixelOffset.X, look.PixelOffset.Y);
                var world = xformSystem.GetWorldPosition(xform);
                var entry = new List<object?> { entities.GetNetEntity(uid).Id, (float)Math.Round(world.X, 3),
                    (float)Math.Round(world.Y, 3), px, py };
                if (_trackState6)
                    entry.Add(look.IconState);
                xyRow.Add(entry);
            }

            _trackRows.Add(xyRow);
            // The time animations and glides use in this frame (MISC-18: it went back now and then)
            // and the frame's clock (FrameClockSystem: glides and drifts are drawn for it; the probe's own clock is read
            // late in the frame)
            _trackTimes.Add(new List<object?> { Math.Round(IoCManager.Resolve<IGameTiming>().CurTime.TotalMilliseconds, 3),
                FramesDrawn, Math.Round(FrameClockSystem.FrameStart.TotalMilliseconds, 3) });
            if (_trackClock.Elapsed.TotalMilliseconds < _trackMs)
                return;

            Write(resources, root, _pendingTrackId!, new() { ["rows"] = new List<object?>(_trackRows),
                ["times"] = new List<object?>(_trackTimes) });
            _trackRows.Clear();
            _trackTimes.Clear();
            _pendingTrackId = null;
            return;
        }

        if (_trackUids == null) {
            var found = new List<(float X, EntityUid Uid)>();
            var query = entities.AllEntityQueryEnumerator<DMISpriteComponent, TransformComponent>();
            while (query.MoveNext(out var uid, out var sprite, out var xform)) {
                if (sprite.Icon.Appearance?.IconState == _trackState && xform.GridUid != null)
                    found.Add((xform.LocalPosition.X, uid));
            }

            found.Sort((a, b) => a.X.CompareTo(b.X));
            _trackUids = new List<EntityUid>();
            foreach (var f in found)
                _trackUids.Add(f.Uid);
        }

        var ms = _trackClock.Elapsed.TotalMilliseconds;
        var row = new List<object?> { (float)Math.Round(ms, 1) };
        foreach (var uid in _trackUids) {
            row.Add(entities.TryGetComponent<DMISpriteComponent>(uid, out var sprite) && sprite.Icon.Appearance is { } look
                ? look.PixelOffset.Y
                : null);
        }

        _trackRows.Add(row);
        if (ms < _trackMs)
            return;

        Write(resources, root, _pendingTrackId!, new() { ["rows"] = new List<object?>(_trackRows) });
        _trackRows.Clear();
        _pendingTrackId = null;
    }

    private static Dictionary<string, object?> Error(string message) => new() { ["error"] = message };

    /// <summary>Same lines in a row as one entry: "N x line"</summary>
    private static List<object?> InfoRuns(List<string> lines) {
        var runs = new List<object?>();
        for (var i = 0; i < lines.Count;) {
            var j = i;
            while (j < lines.Count && lines[j] == lines[i])
                j++;
            runs.Add($"{j - i} x {lines[i]}");
            i = j;
        }

        return runs;
    }

    private static string? FocusedControl(IDreamInterfaceManager interfaceManager) {
        var focused = IoCManager.Resolve<Robust.Client.UserInterface.IUserInterfaceManager>().KeyboardFocused;
        if (focused == null)
            return null;

        foreach (var (windowId, window) in interfaceManager.Windows) {
            foreach (var control in window.ChildControls) {
                for (var c = focused; c != null; c = c.Parent) {
                    if (c == control.UIElement)
                        return $"{windowId}.{control.Id.Value}";
                }
            }
        }

        return focused.GetType().Name;
    }

    private static (Vector2 Relative, ScreenCoordinates Global)? MapPoint(IDreamInterfaceManager interfaceManager, float x, float y) {
        var map = interfaceManager.DefaultMap;
        if (map == null)
            return null;

        var viewport = map.Viewport;
        var box = viewport.GetDrawBox();
        var size = viewport.ViewportSize;
        var relative = box.TopLeft + new Vector2(x / size.X * box.Width, y / size.Y * box.Height);
        return (relative, new ScreenCoordinates(viewport.GlobalPixelPosition + relative, viewport.Window?.Id ?? WindowId.Invalid));
    }

    private static Dictionary<string, object?> Button(IDreamInterfaceManager interfaceManager, float x, float y, bool down) {
        if (MapPoint(interfaceManager, x, y) is not { } point)
            return Error("no default map");

        interfaceManager.DefaultMap!.MouseButtonAt(point.Relative, point.Global, down);
        // Wall clock of the send, for latency taken against the server side's time of the same event
        return new() { ["done"] = down ? "press" : "release", ["t"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
    }

    /// <summary>The background download of resource files: files and bytes left, done, seconds since it started</summary>
    private static Dictionary<string, object?> PreloadInfo() {
        var res = IoCManager.Resolve<OpenDreamClient.Resources.IDreamResourceManager>();
        return new() {
            ["files_left"] = res.PreloadFilesLeft, ["bytes_left"] = res.PreloadBytesLeft,
            ["files_done"] = res.PreloadFilesDone, ["bytes_done"] = res.PreloadBytesDone,
            ["seconds"] = (float)Math.Round(res.PreloadSeconds, 2),
            ["main_ms"] = Math.Round(res.PreloadMainMs, 1), ["main_max_ms"] = Math.Round(res.PreloadMainMaxMs, 2)
        };
    }

    private static int CountViewOverlays() {
        var count = 0;
        foreach (var overlay in IoCManager.Resolve<IOverlayManager>().AllOverlays)
            if (overlay is DreamViewOverlay)
                count++;
        return count;
    }

    private static Dictionary<string, object?> Point(IDreamInterfaceManager interfaceManager, IEntitySystemManager systems,
        float x, float y, bool move) {
        var map = interfaceManager.DefaultMap;
        if (map == null)
            return Error("no default map");

        var viewport = map.Viewport;
        var box = viewport.GetDrawBox();
        var size = viewport.ViewportSize;
        var relative = box.TopLeft + new Vector2(x / size.X * box.Width, y / size.Y * box.Height);
        var global = new ScreenCoordinates(viewport.GlobalPixelPosition + relative, viewport.Window?.Id ?? WindowId.Invalid);
        if (move)
            map.MouseMoveTo(relative, global);

        var under = systems.GetEntitySystem<MouseInputSystem>().GetAtomUnderMouse(viewport, relative, global);
        if (under == null) {
            // Why nothing: the mouse map and where the point falls in it
            var overlay = IoCManager.Resolve<IOverlayManager>().GetOverlay<DreamViewOverlay>();
            var mouseMap = overlay.MouseMap;
            var mousePos = (relative - box.TopLeft) / box.Size * size;
            return new() {
                ["atom"] = null,
                ["why"] = $"mousemap {(mouseMap == null ? "none" : mouseMap.Size.ToString())} box {box} viewport {size} " +
                          $"at {mousePos} lookup {overlay.MouseMapLookup.Count} " +
                          (mouseMap != null && mousePos.X < mouseMap.Size.X && mousePos.Y < mouseMap.Size.Y && mousePos.X >= 0 && mousePos.Y >= 0
                              ? $"pixel {mouseMap.GetPixel((int)mousePos.X, (int)mousePos.Y)}" : "")
            };
        }

        return new() {
            ["atom"] = Describe(under.Value.Atom),
            ["name"] = systems.GetEntitySystem<ClientAppearanceSystem>().GetNameUnformatted(under.Value.Atom),
            ["icon_x"] = under.Value.IconPosition.X,
            ["icon_y"] = under.Value.IconPosition.Y,
            ["screen"] = under.Value.IsScreen,
            ["cursor"] = systems.GetEntitySystem<MouseInputSystem>().CursorName,
            ["host_hidden"] = DebugHidden(viewport, relative, global)
        };
    }

    private static string DebugHidden(OpenDreamClient.Interface.Controls.UI.ScalingViewport viewport, Vector2 relative, ScreenCoordinates global) {
        var view = IoCManager.Resolve<IOverlayManager>().GetOverlay<DreamViewOverlay>();
        var box = viewport.GetDrawBox();
        var pixel = (relative - box.TopLeft) / box.Size * viewport.ViewportSize;
        var hidden = view.HostHiddenAt(view.EngineToView(viewport.ScreenToMap(global.Position).Position),
            new Vector2i((int)pixel.X, (int)pixel.Y), out _, out var local, out var ship);
        return $"{hidden} local {local.X:F2},{local.Y:F2} ship {ship?.ClickUid} pos {ship?.Position} rank {ship?.GridRank}";
    }

    private static string Describe(ClientObjectReference atom) {
        return atom.Type switch {
            ClientObjectReference.RefType.Entity => $"entity:{atom.Entity.Id}",
            ClientObjectReference.RefType.Turf => $"turf:{atom.TurfX},{atom.TurfY},{atom.TurfZ}",
            _ => "client"
        };
    }

    private static Dictionary<string, object?> DescribeScreen(List<DreamViewOverlay.ProbeSprite> snapshot, Vector2i size) {
        var entities = IoCManager.Resolve<IEntityManager>();
        var height = size.Y;
        var sprites = new List<object?>();
        foreach (var s in snapshot) {
            sprites.Add(new Dictionary<string, object?> {
                ["entity"] = entities.TryGetNetEntity(s.ClickUid, out var net) ? net.Value.Id : 0,
                ["name"] = s.Name,
                ["icon_state"] = s.IconState,
                ["screen"] = s.IsScreen,
                ["maptext"] = s.IsMaptext,
                ["maptext_text"] = s.MaptextText,
                ["filters"] = s.FiltersText,
                // Bottom-left origin in the render target; flip to top left like the mouse map
                ["x"] = s.X,
                ["y"] = height - s.Y - s.Height,
                ["w"] = s.Width,
                ["h"] = s.Height,
                ["plane"] = s.Plane,
                ["layer"] = s.Layer,
                ["dir"] = s.Dir,
                ["mouse_opacity"] = s.MouseOpacity.ToString(),
                ["transform"] = s.Transform,
                ["color"] = s.Color,
                ["alpha"] = s.Alpha,
                ["sort_row"] = s.SortRow,
                ["spans"] = s.Spans
            });
        }

        return new() { ["width"] = size.X, ["height"] = height, ["sprites"] = sprites };
    }

    private static void Write(IResourceManager resources, ResPath root, string id, Dictionary<string, object?> result) {
        ClientStateDump.Json(PendingOut, new Dictionary<string, object?> { ["id"] = id, ["result"] = result });
        PendingOut.Append('\n');
        FlushOut(resources, root);
    }

    /// <summary>Appends the pending replies to probe_out.txt; on a sharing error they wait for the next frame.</summary>
    private static void FlushOut(IResourceManager resources, ResPath root) {
        if (PendingOut.Length == 0)
            return;

        try {
            resources.UserData.CreateDir(root);
            var outPath = root / "probe_out.txt";
            var old = string.Empty;
            if (resources.UserData.Exists(outPath)) {
                using var reader = resources.UserData.OpenText(outPath);
                old = reader.ReadToEnd();
            }

            using (var writer = resources.UserData.OpenWriteText(outPath))
                writer.Write(old + PendingOut);
            PendingOut.Clear();
        } catch (IOException) {
            // The tool has the file open; try again next frame
        }
    }

}
