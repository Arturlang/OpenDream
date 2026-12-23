using OpenDreamShared;
using OpenDreamShared.Interface.Descriptors;
using OpenDreamShared.Interface.DMF;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Configuration;
using Robust.Shared.Input;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Mapping;

namespace OpenDreamClient.Interface;

/// <summary>
/// The "OpenDream" menu: the client's own commands and options, in every game. Its parts are normal menu elements
/// with fixed ids ("opendream", "opendream_..."): a game can winget and winset them (name, is-checked, is-disabled,
/// index, parent=none), and a skin element with one of these ids is used in place of the client's copy.
/// It goes in the main window's menu. A main window with no menu gets no bar (BYOND shows none there): the parts go
/// in menu "opendream_menu", which a game can show with winset(mainwindow, "menu=opendream_menu"), and while no bar
/// shows them they are in the title bar menu (Windows: the window icon, as BYOND's); where the OS has none (Linux,
/// macOS), in a bar of their own (UI-40). Ctrl+Shift+F11 opens them as a
/// dropdown at the window's top left on every OS.
/// The user's own picks are saved (cvars, the client config); a change by the game or a page is for this session.
/// To add an entry: one Add... call in Register().
/// </summary>
public sealed class OpenDreamMenu {
    public const string MenuId = "opendream_menu";
    public const string TopId = "opendream";
    private const string Command = ".opendream";

    private abstract class Entry(string id, string name, string parent) {
        public readonly string Id = id, Name = name, Parent = parent;
    }

    private sealed class CommandEntry(string id, string name, string parent, string command) : Entry(id, name, parent) {
        public readonly string Command = command;
    }

    /// <summary>An option: its value as an object, to put the user's value back while the config is saved</summary>
    private abstract class OptionEntry(string id, string name, string parent, Func<object> value, Action<object> setValue) : Entry(id, name, parent) {
        public readonly Func<object> Value = value;
        public readonly Action<object> SetValue = setValue;

        /// <summary>Entries with the same key are one option (a choice's entries: its submenu)</summary>
        public abstract string Key { get; }
    }

    /// <summary>value / setValue: what is saved and put back, when that is not the mark (default: the mark)</summary>
    private sealed class ToggleEntry(string id, string name, string parent, Func<bool> get, Action<bool> set,
        Func<object>? value = null, Action<object>? setValue = null)
        : OptionEntry(id, name, parent, value ?? (() => get()), setValue ?? (v => set((bool)v))) {
        public readonly Func<bool> Get = get;
        public readonly Action<bool> Set = set;
        public override string Key => Id;
    }

    private sealed class ChoiceEntry(string id, string name, string parent, Func<bool> isSelected, Action select, Func<object> value, Action<object> setValue)
        : OptionEntry(id, name, parent, value, setValue) {
        public readonly Func<bool> IsSelected = isSelected;
        public readonly Action Select = select;
        public override string Key => Parent;
    }

    private sealed class SubmenuEntry(string id, string name, string parent) : Entry(id, name, parent);

    private readonly DreamInterfaceManager _manager;
    private readonly IConfigurationManager _cfg;
    private readonly ISerializationManager _serialization;
    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.menu");
    private readonly List<Entry> _entries = new();
    private readonly Dictionary<string, Entry> _byId = new();

    internal OpenDreamMenu(DreamInterfaceManager manager) {
        _manager = manager;
        _cfg = IoCManager.Resolve<IConfigurationManager>();
        _serialization = IoCManager.Resolve<ISerializationManager>();
        _clyde = IoCManager.Resolve<IClyde>();
        IoCManager.Resolve<IInputManager>().FirstChanceOnKeyEvent += OnKeyEvent;
        Register();
        foreach (var entry in _entries) {
            if (entry is OptionEntry option)
                _startValues.TryAdd(option.Key, (option, option.Value()));
        }
    }

    /// <summary>Each option's value at client start (config and command line), by key</summary>
    private readonly Dictionary<string, (OptionEntry Option, object Value)> _startValues = new();

    /// <summary>Each option (by its first entry's id) and its value now (test probe)</summary>
    public Dictionary<string, object?> TestOptionValues() {
        var values = new Dictionary<string, object?>();
        foreach (var (key, (option, _)) in _startValues)
            values[key] = option.Value().ToString();
        return values;
    }

    /// <summary>
    /// Test probe, a reused test client: every option back to its value at client start, not saved. Gives the keys
    /// it changed.
    /// </summary>
    public List<object?> TestResetOptions() {
        var changed = new List<object?>();
        foreach (var (key, (option, value)) in _startValues) {
            if (Equals(option.Value(), value))
                continue;

            option.SetValue(value);
            changed.Add(key);
        }

        _userValues.Clear();
        SyncMarks();
        ClosePopup();
        return changed;
    }

    private readonly IClyde _clyde;
    private bool _dirty = true;
    private int _skinLoads;
    private string? _systemMenuShown;
    private MenuBar? _popupBar;

    /// <summary>Test probe: the title bar menu would hold the entries (also where the OS has no such menu)</summary>
    public bool InSystemMenu { get; private set; }

    /// <summary>Test probe: act as on an OS with no title bar menu (Linux, macOS)</summary>
    public static bool TestNoSystemMenu;

    /// <summary>The menus changed: the title bar menu is made again next frame</summary>
    internal void MarkDirty() {
        _dirty = true;
    }

    internal void SkinGone() {
        _skinLoads++;
        _dirty = true;
        _popupBar?.CloseMenu();
    }

    internal void FrameUpdate() {
        if (!_dirty)
            return;

        _dirty = false;
        UpdateSystemMenu();
    }

    /// <summary>The "opendream" element of any menu</summary>
    private InterfaceMenu.MenuElement? FindTop() {
        foreach (var menu in _manager.Menus.Values) {
            if (menu.MenuElementsById.TryGetValue(TopId, out var top))
                return top;
        }

        return null;
    }

    /// <summary>
    /// A main window with no bar that shows the OpenDream menu (no skin menu, or the game set menu=) has it in the
    /// title bar menu, as BYOND's window icon menu: one submenu with the same elements, marks and handlers.
    /// </summary>
    private void UpdateSystemMenu() {
        var top = FindTop();
        var window = _manager.DefaultWindow;
        var inBar = top != null && window?.TestMenuBar != null && window.WindowDescriptor.Menu.Value == top.Menu.Id.Value;
        var entries = new List<SystemMenuEntry>();
        if (top != null && !inBar)
            entries.Add(ToSystemMenuEntry(top));

        InSystemMenu = entries.Count > 0;
        var shown = new System.Text.StringBuilder();
        shown.Append(_skinLoads).Append('|');
        foreach (var entry in entries)
            Describe(entry, shown);
        var changed = shown.ToString() != _systemMenuShown;
        if (changed) {
            _systemMenuShown = shown.ToString();
            // False where the OS has no such menu (Linux, macOS)
            _hasSystemMenu = _clyde.MainWindow.SetSystemMenuItems(entries);
        }

        // No title bar menu: the window shows a bar with ours (UI-40)
        if (top == null || inBar || !(TestNoSystemMenu || !_hasSystemMenu)) {
            window?.SetMenuFallback(null);
            return;
        }

        if (changed || _fallbackBar == null)
            _fallbackBar = BarOf(top);
        window?.SetMenuFallback(_fallbackBar);
    }

    private bool _hasSystemMenu;
    private MenuBar? _fallbackBar;

    /// <summary>A menu bar with one menu: the element's entries</summary>
    private static MenuBar BarOf(InterfaceMenu.MenuElement top) {
        var menu = new MenuBar.Menu { Title = top.MenuElementDescriptor.Name.AsRaw().Replace("&", string.Empty) };
        foreach (var child in InterfaceMenu.Ordered(top.Children))
            menu.Entries.Add(child.CreateMenuEntry());

        var bar = new MenuBar();
        bar.Menus.Add(menu);
        return bar;
    }

    private static SystemMenuEntry ToSystemMenuEntry(InterfaceMenu.MenuElement element) {
        var descriptor = element.MenuElementDescriptor;
        var entry = new SystemMenuEntry {
            Text = descriptor.Name.AsRaw().Replace("&", string.Empty),
            Disabled = descriptor.IsDisabled.Value
        };

        if (element.Children.Count > 0) {
            entry.Children = new List<SystemMenuEntry>();
            foreach (var child in InterfaceMenu.Ordered(element.Children))
                entry.Children.Add(ToSystemMenuEntry(child));
        } else if (entry.Text.Length > 0) {
            entry.Checked = descriptor.CanCheck.Value && descriptor.IsChecked.Value;
            entry.OnSelected = element.Press;
        }

        return entry;
    }

    private static void Describe(SystemMenuEntry entry, System.Text.StringBuilder into) {
        into.Append(entry.Text).Append(entry.Checked ? "+" : "-").Append(entry.Disabled ? "x" : "o");
        if (entry.Children == null)
            return;

        into.Append('[');
        foreach (var child in entry.Children)
            Describe(child, into);
        into.Append(']');
    }

    /// <summary>
    /// Ctrl+Shift+F12 is the bug report; Ctrl+Shift+F11 opens the OpenDream menu at the window's top left, on every
    /// OS: on Linux the title bar is the window manager's, and a fullscreen window has none. A game macro on the key wins.
    /// </summary>
    private void OnKeyEvent(KeyEventArgs args, KeyEventType type) {
        if (args.Key != Keyboard.Key.F11 || !args.Control || !args.Shift || args.Alt || type == KeyEventType.Up)
            return;

        foreach (var macroSet in _manager.MacroSets.Values) {
            if (macroSet.IsActive && macroSet.HasMacroOn(Keyboard.Key.F11, true, true, false))
                return;
        }

        args.Handle();
        if (type == KeyEventType.Down)
            OpenPopup();
    }

    /// <summary>The OpenDream menu as a dropdown at the main window's top left</summary>
    public void OpenPopup() {
        if (FindTop() is not { } top)
            return;

        var menu = new MenuBar.Menu { Title = top.MenuElementDescriptor.Name.AsRaw() };
        foreach (var child in InterfaceMenu.Ordered(top.Children))
            menu.Entries.Add(child.CreateMenuEntry());

        _popupBar ??= new MenuBar();
        _popupBar.Menus.Clear();
        _popupBar.Menus.Add(menu);
        _popupBar.OpenMenu(0);
    }

    /// <summary>Test probe: the dropdown is open, and its entries</summary>
    public (bool Open, IReadOnlyList<MenuBar.MenuEntry> Entries) TestPopup() {
        if (_popupBar is not { IsMenuOpen: true } bar)
            return (false, Array.Empty<MenuBar.MenuEntry>());
        return (true, bar.Menus[0].Entries);
    }

    public void ClosePopup() {
        _popupBar?.CloseMenu();
    }

    /// <summary>The engine lighting choice (PERF-11): off by default; fixed on while the server forces it</summary>
    public const string EngineLightId = "opendream_enginelight";

    /// <summary>The SS14 vision mode: this player's picture rule when the server lets players pick, else the server's
    /// rule shown, disabled</summary>
    public const string SightRaysId = "opendream_sightrays";

    /// <summary>Browser pages rasterized on the CPU (web.software_raster, saved; read at client start)</summary>
    public const string SoftwarePagesId = "opendream_softwarepages";

    /// <summary>Zero-g pixel movement: this player's pick (saved, off by default) when the game offers it</summary>
    public const string ZeroGWalkId = "opendream_zerogwalk";

    /// <summary>Pixel movement with gravity: this player's pick (saved, off by default) when the game offers it</summary>
    public const string GravWalkId = "opendream_gravwalk";

    private void Register() {
        AddSubmenu(TopId, "OpenDream", string.Empty);
        AddCommand("opendream_bugreport", BugReporter.MenuText, ".bugreport");
        AddCommand("opendream_reconnect", "Reconnect", ".reconnect");
        AddCommand("opendream_screenshot", "Screenshot...", ".screenshot");
        AddSeparator("opendream_sep1");
        AddToggle("opendream_vsync", "VSync", Robust.Shared.CVars.DisplayVSync);
        AddToggle("opendream_smoothrotate", "Smooth rotations", OpenDreamCVars.SmoothRotate);
        // UI-43: wrong letters from the GPU glyph cache on some drivers (an AMD card); the engine's web cvar, by name.
        // The official engine has no such cvar.
        if (_cfg.IsCVarRegistered("web.software_raster")) {
            AddToggle(SoftwarePagesId, "Draw pages without GPU (after restart)",
                () => _cfg.GetCVar<bool>("web.software_raster"), on => {
                    _cfg.SetCVar("web.software_raster", on);
                    _cfg.SaveToFile();
                });
        }
        AddToggle(EngineLightId, "Engine lighting", OpenDreamCVars.EngineLightClient);
        _cfg.OnValueChanged(OpenDreamCVars.EngineLightForced, _ => SyncMarks());
        // The rule this player's picture is drawn by: a pick only when the server lets players pick
        // (od_sight_picture_choice), else the server's rule shown, disabled
        AddToggle(SightRaysId, "Line of sight", () => OpenDreamClient.Rendering.DreamViewOverlay.PictureRays(_cfg), on => {
            if (_cfg.GetCVar(OpenDreamCVars.SightPictureChoice))
                _cfg.SetCVar(OpenDreamCVars.SightPicture, on);
            SyncMarks();
        });
        _cfg.OnValueChanged(OpenDreamCVars.SightRays, _ => SyncMarks());
        _cfg.OnValueChanged(OpenDreamCVars.SightPictureChoice, _ => SyncMarks());
        _cfg.OnValueChanged(OpenDreamCVars.SightPicture, _ => SyncMarks());
        // Line of sight: the hidden map drawn dim, not black (saved)
        AddToggle(SightHiddenId, "Dim hidden map", OpenDreamCVars.SightHiddenOn);
        // How this client draws the engine's static light (saved): checked is the SS14 look. Only the engine's light
        // has it: with engine lighting off the mark shows tg's (what is drawn), and checking it turns engine lighting
        // on. Disabled while the server gives no engine light. Saved and reset by the cvar's value, not the mark.
        Add(new ToggleEntry(LightLookId, "Cast shadows", TopId, () => LightLookShown == 1, on => {
            _cfg.SetCVar(OpenDreamCVars.LightLook, on ? 1 : 0);
            if (on && !EngineLightChosen)
                _cfg.SetCVar(OpenDreamCVars.EngineLightClient, true);
        }, () => _cfg.GetCVar(OpenDreamCVars.LightLook), v => _cfg.SetCVar(OpenDreamCVars.LightLook, (int)v)));
        _cfg.OnValueChanged(OpenDreamCVars.LightLook, _ => SyncMarks());
        _cfg.OnValueChanged(OpenDreamCVars.EngineLightOn, _ => SyncMarks());
        // Effects of the engine's light (saved). Disabled while this player has engine lighting off or the game gives
        // no light plane; the mark keeps the pick.
        AddSubmenu(LightFxId, "Light effects");
        AddToggle(BloomId, "Bloom", OpenDreamCVars.LightBloom, LightFxId);
        AddToggle(AnimId, "Animated lights", OpenDreamCVars.LightAnim, LightFxId);
        AddToggle(FillId, "Shadow fill", OpenDreamCVars.LightShadowFillOn, LightFxId);
        AddToggle(FeatherId, "Feathering", OpenDreamCVars.LightFeatherOn, LightFxId);
        AddToggle(WallFadeId, "Walls fade", OpenDreamCVars.LightWallFade, LightFxId);
        _cfg.OnValueChanged(OpenDreamCVars.EngineLightClient, _ => SyncMarks());
        _cfg.OnValueChanged(OpenDreamCVars.EngineDynamicLightOn, _ => SyncMarks());
        // Zero-g pixel movement: a pick only in games that offer it (od_zerog_walk_choice), else shown off, disabled.
        // Saved and reset by the cvar, not the mark: the mark is off while the game gives no choice.
        Add(new ToggleEntry(ZeroGWalkId, "Zero-g pixel movement", TopId,
            () => _cfg.GetCVar(OpenDreamCVars.ZeroGWalkChoice) && _cfg.GetCVar(OpenDreamCVars.ZeroGWalk), on => {
                if (_cfg.GetCVar(OpenDreamCVars.ZeroGWalkChoice))
                    _cfg.SetCVar(OpenDreamCVars.ZeroGWalk, on);
                SyncMarks();
            }, () => _cfg.GetCVar(OpenDreamCVars.ZeroGWalk), v => _cfg.SetCVar(OpenDreamCVars.ZeroGWalk, (bool)v)));
        _cfg.OnValueChanged(OpenDreamCVars.ZeroGWalkChoice, _ => SyncMarks());
        _cfg.OnValueChanged(OpenDreamCVars.ZeroGWalk, _ => SyncMarks());
        // Pixel movement with gravity: the same, its own pick (off by default)
        Add(new ToggleEntry(GravWalkId, "Pixel movement with gravity", TopId,
            () => _cfg.GetCVar(OpenDreamCVars.GravWalkChoice) && _cfg.GetCVar(OpenDreamCVars.GravWalk), on => {
                if (_cfg.GetCVar(OpenDreamCVars.GravWalkChoice))
                    _cfg.SetCVar(OpenDreamCVars.GravWalk, on);
                SyncMarks();
            }, () => _cfg.GetCVar(OpenDreamCVars.GravWalk), v => _cfg.SetCVar(OpenDreamCVars.GravWalk, (bool)v)));
        _cfg.OnValueChanged(OpenDreamCVars.GravWalkChoice, _ => SyncMarks());
        _cfg.OnValueChanged(OpenDreamCVars.GravWalk, _ => SyncMarks());
        AddChoice("opendream_shuttlecam", "Shuttle camera", OpenDreamCVars.ShuttleCamera, TopId,
            ("opendream_shuttlecam_ship", "Ship up", 0), ("opendream_shuttlecam_world", "World up", 1));
        AddChoice(PerfDisplay.MenuId, "Performance display", OpenDreamCVars.PerfDisplay, TopId,
            (PerfDisplay.LevelId(0), "Off", 0), (PerfDisplay.LevelId(1), "Small", 1), (PerfDisplay.LevelId(2), "Full", 2));
        AddChoice("opendream_volume", "Volume", Robust.Shared.CVars.AudioMasterVolume, TopId,
            ("opendream_volume_100", "100%", 1f), ("opendream_volume_75", "75%", 0.75f),
            ("opendream_volume_50", "50%", 0.5f), ("opendream_volume_25", "25%", 0.25f),
            ("opendream_volume_0", "Mute", 0f));
        AddSubmenu("opendream_bugreports", "Bug reports");
        AddToggle("opendream_bugreport_chat", "Add the last chat lines", OpenDreamCVars.BugReportOutputLines, "opendream_bugreports");
        AddToggle("opendream_bugreport_clipboard", "Copy the files to the clipboard", OpenDreamCVars.BugReportClipboard, "opendream_bugreports");
        // Debug views are for this session only (their cvars are not saved)
        AddSubmenu("opendream_debug", "Debug");
        AddToggle("opendream_debug_renderperf", "Log frame times", OpenDreamCVars.DebugRenderPerf, "opendream_debug");
        AddToggle("opendream_debug_census", "Log entity census", OpenDreamCVars.DebugCensus, "opendream_debug");
        AddToggle("opendream_debug_mousemap", "Log mouse map", OpenDreamCVars.DebugMouseMap, "opendream_debug");
        AddToggle("opendream_debug_contextmenu", "Debug entries in right-click menu", OpenDreamCVars.DebugContextMenu, "opendream_debug");
    }

    public const string LightLookId = "opendream_lightlook";
    public const string SightHiddenId = "opendream_sighthidden";

    /// <summary>Submenu "Light effects" and its entries</summary>
    public const string LightFxId = "opendream_lightfx", BloomId = "opendream_lightfx_bloom", AnimId = "opendream_lightfx_anim",
        FillId = "opendream_lightfx_fill", FeatherId = "opendream_lightfx_feather",
        WallFadeId = "opendream_lightfx_wallfade";

    /// <summary>This player has engine lighting on, or the server gives no choice</summary>
    private bool EngineLightChosen =>
        _cfg.GetCVar(OpenDreamCVars.EngineLightClient) || _cfg.GetCVar(OpenDreamCVars.EngineLightForced);

    /// <summary>The light look drawn now: tg's unless this player has engine lighting</summary>
    private int LightLookShown => EngineLightChosen ? _cfg.GetCVar(OpenDreamCVars.LightLook) : 0;

    private void Add(Entry entry) {
        if (!_byId.TryAdd(entry.Id, entry))
            throw new ArgumentException($"OpenDream menu id {entry.Id} is used twice");
        _entries.Add(entry);
    }

    public void AddCommand(string id, string name, string command, string parent = TopId) {
        Add(new CommandEntry(id, name, parent, command));
    }

    public void AddSeparator(string id, string parent = TopId) {
        Add(new SubmenuEntry(id, string.Empty, parent));
    }

    public void AddSubmenu(string id, string name, string parent = TopId) {
        Add(new SubmenuEntry(id, name, parent));
    }

    /// <summary>A check mark entry</summary>
    public void AddToggle(string id, string name, Func<bool> get, Action<bool> set, string parent = TopId) {
        Add(new ToggleEntry(id, name, parent, get, set));
    }

    /// <summary>A check mark entry for a bool cvar</summary>
    public void AddToggle(string id, string name, CVarDef<bool> cvar, string parent = TopId) {
        AddToggle(id, name, () => _cfg.GetCVar(cvar), value => _cfg.SetCVar(cvar, value), parent);
        _cfg.OnValueChanged(cvar, _ => SyncMarks());
    }

    /// <summary>A submenu with one entry (id, name, value) for each value of the cvar; the one in use is checked</summary>
    public void AddChoice<T>(string id, string name, CVarDef<T> cvar, string parent, params (string Id, string Name, T Value)[] choices) where T : notnull {
        AddSubmenu(id, name, parent);
        foreach (var (choiceId, choiceName, value) in choices)
            Add(new ChoiceEntry(choiceId, choiceName, id, () => Equals(_cfg.GetCVar(cvar), value), () => _cfg.SetCVar(cvar, value),
                () => _cfg.GetCVar(cvar), v => _cfg.SetCVar(cvar, (T)v)));
        _cfg.OnValueChanged(cvar, _ => SyncMarks());
    }

    /// <summary>The command a skin's own copy of an entry runs when it has none</summary>
    public string? DefaultCommand(string id) {
        return _byId.GetValueOrDefault(id) switch {
            CommandEntry c => c.Command,
            OptionEntry => $"{Command} {id}",
            _ => null
        };
    }

    private static bool InMenus(DreamInterfaceManager manager, string id) {
        foreach (var menu in manager.Menus.Values) {
            if (menu.MenuElementsById.ContainsKey(id))
                return true;
        }

        return false;
    }

    /// <summary>After a skin loads: the entries the skin does not have go in the main window's menu</summary>
    internal void Attach() {
        var menuId = _manager.DefaultWindow?.WindowDescriptor.Menu.Value;
        if (string.IsNullOrEmpty(menuId) || !_manager.Menus.TryGetValue(menuId, out var menu))
            menu = _manager.GetOrMakeMenu(MenuId);

        foreach (var entry in _entries) {
            if (InMenus(_manager, entry.Id))
                continue;

            var attributes = new MappingDataNode {
                { "id", entry.Id },
                { "name", entry.Name }
            };
            if (entry.Parent.Length > 0)
                attributes.Add("category", entry.Parent);
            if (DefaultCommand(entry.Id) is { } command)
                attributes.Add("command", command);
            if (entry is OptionEntry)
                attributes.Add("can-check", "true");
            if (entry is ChoiceEntry)
                attributes.Add("group", entry.Parent);

            menu.AddChild(menu.ElementDescriptor.CreateChildDescriptor(_serialization, attributes)!);
        }

        SyncMarks();
    }

    /// <summary>.opendream ID: the user (or, for this session only, the game) picks an option entry</summary>
    internal void Run(string id, bool fromServer) {
        if (_byId.GetValueOrDefault(id) is not OptionEntry option) {
            _sawmill.Warning($"{Command}: no option \"{id}\"");
            return;
        }

        if (fromServer) {
            NoteGameChange(option);
        } else {
            _userValues.Remove(option.Key);
            if (option.Key == LightLookId)
                _userValues.Remove(EngineLightId);
        }

        if (option is ToggleEntry toggle)
            toggle.Set(!toggle.Get());
        else if (option is ChoiceEntry choice)
            choice.Select();

        if (!fromServer)
            Save();
        SyncMarks();
    }

    /// <summary>A winset of an entry: a check mark the game sets changes the option, for this session</summary>
    internal void ElementChanged(InterfaceMenu.MenuElement element) {
        var isChecked = element.MenuElementDescriptor.IsChecked.Value;
        switch (_byId.GetValueOrDefault(element.Id.AsRaw())) {
            case ToggleEntry toggle when toggle.Get() != isChecked:
                NoteGameChange(toggle);
                toggle.Set(isChecked);
                break;
            case ChoiceEntry choice when isChecked && !choice.IsSelected():
                NoteGameChange(choice);
                choice.Select();
                break;
            default:
                return;
        }

        SyncMarks();
    }

    /// <summary>The user's value of each option the game changed (by key)</summary>
    private readonly Dictionary<string, (OptionEntry Option, object Value)> _userValues = new();

    private void NoteGameChange(OptionEntry option) {
        _userValues.TryAdd(option.Key, (option, option.Value()));
        // A game's pick of the SS14 look may turn engine lighting on: that is for this session too
        if (option.Key == LightLookId && _byId.GetValueOrDefault(EngineLightId) is OptionEntry light)
            _userValues.TryAdd(light.Key, (light, light.Value()));
    }

    /// <summary>The client config, with the user's values of the options the game changed</summary>
    private void Save() {
        var now = new List<(OptionEntry, object)>();
        foreach (var (option, userValue) in _userValues.Values) {
            var value = option.Value();
            if (Equals(value, userValue))
                continue;

            now.Add((option, value));
            option.SetValue(userValue);
        }

        _cfg.SaveToFile();
        foreach (var (option, value) in now)
            option.SetValue(value);
    }

    /// <summary>Check marks as the options are</summary>
    private void SyncMarks() {
        var changed = new HashSet<InterfaceMenu>();
        foreach (var menu in _manager.Menus.Values) {
            foreach (var entry in _entries) {
                bool value;
                if (entry is ToggleEntry toggle)
                    value = toggle.Get();
                else if (entry is ChoiceEntry choice)
                    value = choice.IsSelected();
                else
                    continue;

                if (!menu.MenuElementsById.TryGetValue(entry.Id, out var element))
                    continue;

                // PERF-11: a round with only the engine's light shows Engine lighting fixed on
                if (entry.Id == EngineLightId) {
                    var forced = _cfg.GetCVar(OpenDreamCVars.EngineLightForced);
                    value |= forced;
                    if (element.MenuElementDescriptor.IsDisabled.Value != forced) {
                        element.MenuElementDescriptor.IsDisabled = new DMFPropertyBool(forced);
                        changed.Add(menu);
                    }
                }

                if (entry.Id == LightLookId) {
                    var noLight = !_cfg.GetCVar(OpenDreamCVars.EngineLightOn);
                    if (element.MenuElementDescriptor.IsDisabled.Value != noLight) {
                        element.MenuElementDescriptor.IsDisabled = new DMFPropertyBool(noLight);
                        changed.Add(menu);
                    }
                }

                if (entry.Id == BloomId || entry.Id == AnimId || entry.Id == FillId || entry.Id == FeatherId ||
                    entry.Id == WallFadeId) {
                    var noLight = !EngineLightChosen || (!_cfg.GetCVar(OpenDreamCVars.EngineLightOn) &&
                                                         !_cfg.GetCVar(OpenDreamCVars.EngineDynamicLightOn));
                    if (element.MenuElementDescriptor.IsDisabled.Value != noLight) {
                        element.MenuElementDescriptor.IsDisabled = new DMFPropertyBool(noLight);
                        changed.Add(menu);
                    }
                }

                if (entry.Id == SightRaysId || entry.Id == ZeroGWalkId || entry.Id == GravWalkId) {
                    var choice = OpenDreamCVars.SightPictureChoice;
                    if (entry.Id == ZeroGWalkId)
                        choice = OpenDreamCVars.ZeroGWalkChoice;
                    else if (entry.Id == GravWalkId)
                        choice = OpenDreamCVars.GravWalkChoice;
                    var fixedRule = !_cfg.GetCVar(choice);
                    if (element.MenuElementDescriptor.IsDisabled.Value != fixedRule) {
                        element.MenuElementDescriptor.IsDisabled = new DMFPropertyBool(fixedRule);
                        changed.Add(menu);
                    }
                }

                if (element.MenuElementDescriptor.IsChecked.Value == value)
                    continue;

                element.MenuElementDescriptor.IsChecked = new DMFPropertyBool(value);
                changed.Add(menu);
            }
        }

        foreach (var menu in changed)
            menu.CreateMenu();
    }
}
