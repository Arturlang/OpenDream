using System.Globalization;
using System.IO;
using System.Text;
using OpenDreamShared;
using Robust.Client;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.Input;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using SixLabors.ImageSharp;
using Color = Robust.Shared.Maths.Color;
using SixLabors.ImageSharp.PixelFormats;

namespace OpenDreamClient.Interface;

/// <summary>
/// In-game bug report: a screenshot of the main window and the client state go into a new folder under the user
/// data, then the GitHub new-issue page opens in the browser with the title and a short body in the URL.
/// Ways in: the .bugreport command, Ctrl+Shift+F12, "Report a bug..." in the OpenDream menu (OpenDreamMenu).
/// No token and no GitHub call: the reporter sends the issue in the browser.
/// </summary>
public sealed class BugReporter {
    public const string MenuText = "Report a bug...";
    /// <summary>GitHub and browsers cut long URLs</summary>
    public const int MaxUrlLength = 6000;
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(10);

    private readonly DreamInterfaceManager _manager;
    private readonly IConfigurationManager _cfg;
    private readonly IClyde _clyde;
    private readonly IResourceManager _resources;
    private readonly IUriOpener _uriOpener;
    private readonly IClipboardManager _clipboard;
    private readonly IGameTiming _timing;
    private readonly IUserInterfaceManager _ui;
    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.bugreport");

    private TimeSpan? _lastRun, _connectedAt;
    /// <summary>Test probe: reports written, refused (from the server or a page), held back by the 10 s limit</summary>
    public int Made, Refused, Held;
    private bool _busy;
    private Control? _note;

    /// <summary>Test probe: a note is shown at the top of the window</summary>
    public bool NoteShown => _note != null;

    /// <summary>Test probe, a reused test client: no note, no 10 s wait from the last case's report</summary>
    public void TestReset() {
        _note?.Orphan();
        _note = null;
        _lastRun = null;
    }

    internal BugReporter(DreamInterfaceManager manager) {
        _manager = manager;
        _cfg = IoCManager.Resolve<IConfigurationManager>();
        _clyde = IoCManager.Resolve<IClyde>();
        _resources = IoCManager.Resolve<IResourceManager>();
        _uriOpener = IoCManager.Resolve<IUriOpener>();
        _clipboard = IoCManager.Resolve<IClipboardManager>();
        _timing = IoCManager.Resolve<IGameTiming>();
        _ui = IoCManager.Resolve<IUserInterfaceManager>();

        IoCManager.Resolve<IBaseClient>().RunLevelChanged += (_, args) => {
            if (args.NewLevel == ClientRunLevel.Connected)
                _connectedAt = _timing.RealTime;
            else if (args.NewLevel < ClientRunLevel.Connected)
                _connectedAt = null;
        };

        IoCManager.Resolve<IInputManager>().FirstChanceOnKeyEvent += OnKeyEvent;
    }

    /// <summary>
    /// Ctrl+Shift+F12. A macro of the game's active macro set on the same key wins (it is the game's key then);
    /// Any macros still get the key, as they get every key.
    /// </summary>
    private void OnKeyEvent(KeyEventArgs args, KeyEventType type) {
        if (args.Key != Keyboard.Key.F12 || !args.Control || !args.Shift || args.Alt || type == KeyEventType.Up)
            return;

        foreach (var macroSet in _manager.MacroSets.Values) {
            if (macroSet.IsActive && macroSet.HasMacroOn(Keyboard.Key.F12, true, true, false))
                return;
        }

        args.Handle();
        if (type == KeyEventType.Down)
            Run(string.Empty, false);
    }

    /// <param name="title">The issue title, or empty</param>
    /// <param name="fromServer">The server or a page sent the command: refused, the report is the user's act</param>
    public void Run(string title, bool fromServer) {
        if (fromServer) {
            Refused++;
            _sawmill.Warning("Refused .bugreport from the server or a page: only the user starts a bug report");
            return;
        }

        var now = _timing.RealTime;
        if (_busy || _lastRun is { } last && now - last < MinInterval) {
            Held++;
            var wait = _lastRun == null ? 0 : (int)Math.Ceiling((MinInterval - (now - _lastRun.Value)).TotalSeconds);
            Note($"A bug report was made a moment ago. Wait {Math.Max(wait, 1)} s and try again.");
            return;
        }

        _lastRun = now;
        _busy = true;
        // The screenshot first, so it shows the game and not a note or a browser
        _clyde.Screenshot(ScreenshotType.Final, image => {
            try {
                Write(image, title);
                Made++;
            } catch (Exception e) {
                _sawmill.Error($"Bug report failed: {e}");
                Note("The bug report failed. See the client log.");
            } finally {
                image.Dispose();
                _busy = false;
            }
        });
    }

    private void Write(Image<Rgb24> image, string title) {
        var userData = _resources.UserData;
        var reportsDir = new ResPath(_cfg.GetCVar(OpenDreamCVars.BugReportDir)).ToRootedPath();
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var dir = reportsDir / stamp;
        for (var n = 2; userData.Exists(dir); n++)
            dir = reportsDir / $"{stamp}_{n}";
        userData.CreateDir(dir);

        byte[] png;
        using (var memory = new MemoryStream()) {
            image.SaveAsPng(memory);
            png = memory.ToArray();
        }

        using (var file = userData.OpenWrite(dir / "screenshot.png"))
            file.Write(png);

        var sinceConnect = _connectedAt is { } at ? _timing.RealTime - at : (TimeSpan?)null;
        var state = ClientStateDump.Collect(_manager, sinceConnect, _cfg.GetCVar(OpenDreamCVars.BugReportOutputLines));
        state["title"] = title;
        state["screenshot"] = $"{image.Width}x{image.Height}";
        var json = new StringBuilder();
        ClientStateDump.Json(json, state, 2);
        json.Append('\n');
        using (var writer = userData.OpenWriteText(dir / "state.txt"))
            writer.Write(json.ToString());

        var folderName = dir.ToRelativePath().ToString();
        var repo = _cfg.GetCVar(OpenDreamCVars.BugReportRepo).Trim();
        var useClipboard = _cfg.GetCVar(OpenDreamCVars.BugReportClipboard);
        var url = ValidRepo(repo) ? IssueUrl(repo, title, state, folderName, useClipboard) : null;

        if (_cfg.GetCVar(OpenDreamCVars.BugReportTest)) {
            // Tests: no browser, no folder window, no clipboard
            using (var writer = userData.OpenWriteText(dir / "url.txt"))
                writer.Write(url ?? string.Empty);
            Note($"Bug report saved to {folderName} (test: no browser).");
            return;
        }

        var copied = false;
        if (useClipboard && userData.RootDir is { } rootDir) {
            var full = $"{rootDir}/{folderName}";
            copied = _clipboard.SetFiles(new[] { $"{full}/screenshot.png", $"{full}/state.txt" }, png);
        }

        userData.OpenOsWindow(dir);
        if (url != null)
            _uriOpener.OpenUri(url);

        Note(url == null
            ? $"Bug report saved to {folderName}."
            : copied
                ? $"Bug report saved to {folderName}. Files copied: press Ctrl+V in the issue text box, or drag them from the folder."
                : $"Bug report saved to {folderName}. Drag screenshot.png and state.txt from the folder into the issue page.");
    }

    private static bool ValidRepo(string repo) {
        var slash = repo.IndexOf('/');
        if (slash <= 0 || slash != repo.LastIndexOf('/') || slash == repo.Length - 1)
            return false;
        foreach (var c in repo) {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or '/'))
                return false;
        }

        return true;
    }

    /// <summary>The new-issue URL with title and a short body; under <see cref="MaxUrlLength"/></summary>
    public static string IssueUrl(string repo, string title, Dictionary<string, object?> state, string folder,
        bool clipboard) {
        var game = state.GetValueOrDefault("game") as string;
        if (string.IsNullOrWhiteSpace(title))
            title = string.IsNullOrEmpty(game) ? "Bug report" : $"Bug report: {game}";

        var facts = Facts(state);
        var attach = clipboard
            ? "Press Ctrl+V here to attach the screenshot and state file"
            : $"Attach screenshot.png and state.txt from the folder that opened ({folder})";
        string url;
        // Facts go from the end while the URL is too long; then the body is cut
        for (var keep = facts.Count; ; keep--) {
            var body = new StringBuilder();
            body.Append("### What happened\n\n").Append(attach).Append("\n\n\n");
            body.Append("### What did you expect\n\n\n");
            body.Append("### Steps to reproduce\n\n\n");
            body.Append("### Client report\n");
            for (var i = 0; i < keep; i++)
                body.Append("- ").Append(facts[i]).Append('\n');
            body.Append("\nFull state: state.txt in ").Append(folder).Append(" (attach it with screenshot.png).\n");

            url = $"https://github.com/{repo}/issues/new?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body.ToString())}";
            if (url.Length <= MaxUrlLength || keep == 0)
                break;
        }

        if (url.Length > MaxUrlLength) {
            // A very long title: cut it
            var cut = title.Length;
            while (url.Length > MaxUrlLength && cut > 10) {
                cut = cut * 3 / 4;
                url = $"https://github.com/{repo}/issues/new?title={Uri.EscapeDataString(title[..cut])}&body=";
            }
        }

        return url;
    }

    private static List<string> Facts(Dictionary<string, object?> state) {
        string Get(params string[] path) {
            object? at = state;
            foreach (var key in path)
                at = (at as Dictionary<string, object?>)?.GetValueOrDefault(key);
            return at switch {
                null => "?",
                float f => f.ToString(CultureInfo.InvariantCulture),
                _ => at.ToString() ?? "?"
            };
        }

        string Place(string who) => Get(who, "place") == "?" ? "none"
            : $"{Get(who, "place", "x")},{Get(who, "place", "y")},{Get(who, "place", "z")}";

        return new List<string> {
            $"OpenDream client {Get("od_version")} (`{Get("od_commit")}`), server {Get("server_od_version")} (`{Get("server_od_commit")}`)",
            $"Game: {Get("game")}",
            $"Mob: `{Get("mob", "type")}` at {Place("mob")}; eye at {Place("eye")}",
            $"View {Get("view")}, icon size {Get("icon_size")}, {Get("map_format")}, client pixel offset {Get("client_pixel_offset_tiles")} tiles",
            $"Window {Get("window", "size")}, map {Get("window", "map_viewport")} at render scale {Get("window", "map_render_scale")}, UI scale {Get("window", "ui_scale")}",
            $"FPS: client.fps {Get("fps", "client_fps")}, world {Get("fps", "world_fps")}, measured {Get("fps", "measured")}, vsync {Get("fps", "vsync")}",
            $"Counts: {Get("counts", "entities")} entities, {Get("counts", "sprites")} sprites, {Get("counts", "screen_objects")} screen objects, {Get("counts", "plane_masters")} plane masters, {Get("counts", "particles")} particles",
            $"Connected {Get("seconds_since_connect")} s",
            $"System: {Get("system")}"
        };
    }

    /// <summary>A short line for the user: in the output control, and a note at the top of the window for 15 s</summary>
    private void Note(string text) {
        _sawmill.Info(text);
        if (_manager.DefaultOutput != null)
            _manager.Output(null, text);

        _note?.Orphan();
        var label = new Label {
            Text = text, FontColorOverride = Color.White, MouseFilter = Control.MouseFilterMode.Ignore
        };
        var panel = new PanelContainer {
            PanelOverride = new StyleBoxFlat { BackgroundColor = Color.Black.WithAlpha(0.8f), ContentMarginLeftOverride = 8,
                ContentMarginRightOverride = 8, ContentMarginTopOverride = 4, ContentMarginBottomOverride = 4 },
            MouseFilter = Control.MouseFilterMode.Ignore
        };
        panel.AddChild(label);
        _ui.PopupRoot.AddChild(panel);
        LayoutContainer.SetAnchorPreset(panel, LayoutContainer.LayoutPreset.CenterTop);
        LayoutContainer.SetGrowHorizontal(panel, LayoutContainer.GrowDirection.Both);
        LayoutContainer.SetMarginTop(panel, 8);
        _note = panel;
        Robust.Shared.Timing.Timer.Spawn(TimeSpan.FromSeconds(15), () => {
            if (_note == panel) {
                panel.Orphan();
                _note = null;
            }
        });
    }
}
