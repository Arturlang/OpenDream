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
/// To add an entry: one Add... call in Register(). That's only for what works in every game.
/// Options that need the game's help come from the game: menu elements in "opendream_game" whose command is
/// ".opendream SETTING [VALUE]", from its skin or a winset (see docs/game-menu-options.md).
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

    private sealed class ToggleEntry(string id, string name, string parent, Func<bool> get, Action<bool> set)
        : OptionEntry(id, name, parent, () => get(), v => set((bool)v)) {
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

    /// <summary>A client setting a game can offer. Its value is what's saved, Shown is what the check mark says.</summary>
    private sealed class Setting(string name, Func<object> value, Action<object> setValue) : OptionEntry(name, name, GameId, value, setValue) {
        public required Func<int> Shown;
        public required Action<int> Pick;
        /// <summary>False hides the game's entries for it</summary>
        public Func<bool> Available = () => true;
        /// <summary>True greys them out</summary>
        public Func<bool> Locked = () => false;
        public override string Key => Id;
    }

    private readonly DreamInterfaceManager _manager;
    private readonly IConfigurationManager _cfg;
    private readonly ISerializationManager _serialization;
    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.menu");
    private readonly List<Entry> _entries = new();
    private readonly Dictionary<string, Entry> _byId = new();
    private readonly Dictionary<string, Setting> _settings = new();
    private readonly HashSet<string> _warnedSettings = new();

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

        foreach (var setting in _settings.Values)
            _startValues.Add(setting.Key, (setting, setting.Value()));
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
            Disabled = descriptor.IsDisabled.Value || element.Locked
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

    /// <summary>The submenu for what the game adds, only shown when there's something in it. The game can rename it.</summary>
    public const string GameId = "opendream_game";
    private const string GameName = "Game";

    /// <summary>Browser pages rasterized on the CPU (web.software_raster, saved; read at client start)</summary>
    public const string SoftwarePagesId = "opendream_softwarepages";

    private void Register() {
        AddSubmenu(TopId, "OpenDream", string.Empty);
        AddCommand("opendream_bugreport", BugReporter.MenuText, ".bugreport");
        AddCommand("opendream_reconnect", "Reconnect", ".reconnect");
        AddCommand("opendream_screenshot", "Screenshot...", ".screenshot");
        AddSeparator("opendream_sep1");
        AddToggle("opendream_vsync", "VSync", Robust.Shared.CVars.DisplayVSync);
        AddToggle("opendream_smoothrotate", "Smooth rotations", OpenDreamCVars.SmoothRotate);
        // Screen pixels for each map pixel at most, never more than the window has
        AddChoice("opendream_smoothquality", "Smooth rotation quality", OpenDreamCVars.SmoothRotateMaxScale, TopId,
            ("opendream_smoothquality_1", "1x resolution", 1), ("opendream_smoothquality_2", "2x resolution", 2),
            ("opendream_smoothquality_4", "4x resolution", 4));
        AddToggle("opendream_lightfx_bloom", "Bloom", OpenDreamCVars.LightBloom);
        // UI-43: wrong letters from the GPU glyph cache on some drivers (an AMD card); the engine's web cvar, by name.
        // The official engine has no such cvar.
        if (_cfg.IsCVarRegistered("web.software_raster")) {
            AddToggle(SoftwarePagesId, "Draw pages without GPU (after restart)",
                () => _cfg.GetCVar<bool>("web.software_raster"), on => {
                    _cfg.SetCVar("web.software_raster", on);
                    _cfg.SaveToFile();
                });
        }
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
        AddSubmenu(GameId, GameName);
        RegisterSettings();
    }

    /// <summary>The settings a game can offer, named as their cvars without "opendream."</summary>
    private void RegisterSettings() {
        AddSetting(OpenDreamCVars.EngineLightClient, GameGivesLight, () => _cfg.GetCVar(OpenDreamCVars.EngineLightForced),
            shown: () => EngineLightChosen);
        // "Cast shadows" only exists in the engine's light, so picking it turns that on
        AddSetting(OpenDreamCVars.LightLook, () => _cfg.GetCVar(OpenDreamCVars.EngineLightOn),
            shown: () => LightLookShown, pick: value => {
                _cfg.SetCVar(OpenDreamCVars.LightLook, value);
                if (value != 0 && !EngineLightChosen)
                    _cfg.SetCVar(OpenDreamCVars.EngineLightClient, true);
            });
        AddSetting(OpenDreamCVars.LightAnim, GameGivesLight, () => !EngineLightChosen);
        AddSetting(OpenDreamCVars.LightShadowFillOn, GameGivesLight, () => !EngineLightChosen);
        AddSetting(OpenDreamCVars.LightWallFade, GameGivesLight, () => !EngineLightChosen);
        // Also softens the line of sight shading
        AddSetting(OpenDreamCVars.LightFeatherOn,
            () => GameGivesLight() || PictureRays || _cfg.GetCVar(OpenDreamCVars.SightPictureChoice),
            () => !PictureRays && !(EngineLightChosen && GameGivesLight()));
        AddSetting(OpenDreamCVars.SightPicture, () => _cfg.GetCVar(OpenDreamCVars.SightPictureChoice));
        AddSetting(OpenDreamCVars.ZeroGWalk, () => _cfg.GetCVar(OpenDreamCVars.ZeroGWalkChoice));
        AddSetting(OpenDreamCVars.GravWalk, () => _cfg.GetCVar(OpenDreamCVars.GravWalkChoice));
        AddSetting(OpenDreamCVars.ShuttleCamera);

        // What decides whether those are shown or greyed out
        _cfg.OnValueChanged(OpenDreamCVars.EngineLightForced, _ => SyncMarks());
        _cfg.OnValueChanged(OpenDreamCVars.EngineLightOn, _ => SyncMarks());
        _cfg.OnValueChanged(OpenDreamCVars.EngineDynamicLightOn, _ => SyncMarks());
        _cfg.OnValueChanged(OpenDreamCVars.SightRays, _ => SyncMarks());
        _cfg.OnValueChanged(OpenDreamCVars.SightPictureChoice, _ => SyncMarks());
        _cfg.OnValueChanged(OpenDreamCVars.ZeroGWalkChoice, _ => SyncMarks());
        _cfg.OnValueChanged(OpenDreamCVars.GravWalkChoice, _ => SyncMarks());
    }

    private void AddSetting(CVarDef<bool> cvar, Func<bool>? available = null, Func<bool>? locked = null, Func<bool>? shown = null) {
        shown ??= () => _cfg.GetCVar(cvar);
        AddSetting(cvar.Name, () => _cfg.GetCVar(cvar), value => _cfg.SetCVar(cvar, (bool)value),
            () => shown() ? 1 : 0, value => _cfg.SetCVar(cvar, value != 0), available, locked);
        _cfg.OnValueChanged(cvar, _ => SyncMarks());
    }

    private void AddSetting(CVarDef<int> cvar, Func<bool>? available = null, Func<bool>? locked = null, Func<int>? shown = null,
        Action<int>? pick = null) {
        AddSetting(cvar.Name, () => _cfg.GetCVar(cvar), value => _cfg.SetCVar(cvar, (int)value),
            shown ?? (() => _cfg.GetCVar(cvar)), pick ?? (value => _cfg.SetCVar(cvar, value)), available, locked);
        _cfg.OnValueChanged(cvar, _ => SyncMarks());
    }

    private void AddSetting(string cvarName, Func<object> value, Action<object> setValue, Func<int> shown, Action<int> pick,
        Func<bool>? available, Func<bool>? locked) {
        var name = cvarName.Substring("opendream.".Length);
        var setting = new Setting(name, value, setValue) { Shown = shown, Pick = pick };
        if (available != null)
            setting.Available = available;
        if (locked != null)
            setting.Locked = locked;
        _settings.Add(name, setting);
    }

    private bool PictureRays => OpenDreamClient.Rendering.DreamViewOverlay.PictureRays(_cfg);

    private bool GameGivesLight() =>
        _cfg.GetCVar(OpenDreamCVars.EngineLightOn) || _cfg.GetCVar(OpenDreamCVars.EngineDynamicLightOn);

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

        var skinOptions = TakeSkinOptions(out var skinName);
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

        if (skinOptions.Count > 0 || skinName != null) {
            var gameMenu = FindTop()?.Menu ?? menu;
            foreach (var option in skinOptions)
                gameMenu.AddChild(option);
            if (skinName != null)
                gameMenu.MenuElementsById[GameId].MenuElementDescriptor.Name = new DMFPropertyString(skinName);
            gameMenu.CreateMenu();
        }

        SyncMarks();
    }

    /// <summary>
    /// The skin's own elements in category "opendream_game", out of whatever menu they're written in. A category
    /// with no element of its own loads as a new top-level menu, which isn't where they go.
    /// </summary>
    private List<MenuElementDescriptor> TakeSkinOptions(out string? name) {
        name = null;
        var taken = new List<MenuElementDescriptor>();

        void Take(InterfaceMenu.MenuElement element) {
            foreach (var child in element.Children) {
                taken.Add(child.MenuElementDescriptor);
                Take(child);
            }
        }

        foreach (var menu in _manager.Menus.Values) {
            if (!menu.MenuElementsById.TryGetValue(GameId, out var game) || game.Parent != null)
                continue;

            Take(game);
            menu.RemoveElement(game);
            var given = game.MenuElementDescriptor.Name.Value ?? string.Empty;
            if (given.Length > 0 && given != GameId)
                name = given;
        }

        return taken;
    }

    /// <summary>The setting a menu element of the game drives and the value it picks (null: a check mark)</summary>
    private bool TryGetSetting(InterfaceMenu.MenuElement element, out Setting? setting, out int? value) {
        setting = null;
        value = null;
        var command = element.Command.Value ?? string.Empty;
        if (!command.StartsWith(Command + " ", StringComparison.Ordinal))
            return false;

        return TryParseSetting(command.Substring(Command.Length + 1), out setting, out value);
    }

    /// <summary>"SETTING [VALUE]". True with no setting when this client doesn't know it.</summary>
    private bool TryParseSetting(string text, out Setting? setting, out int? value) {
        setting = null;
        value = null;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is 0 or > 2 || _byId.ContainsKey(words[0]))
            return false;

        if (words.Length == 2) {
            if (!int.TryParse(words[1], out var number)) {
                if (_warnedSettings.Add(text))
                    _sawmill.Warning($"{Command}: \"{words[1]}\" is not a number in \"{text}\"");
                return true;
            }

            value = number;
        }

        if (!_settings.TryGetValue(words[0], out setting) && _warnedSettings.Add(words[0]))
            _sawmill.Warning($"{Command}: no option \"{words[0]}\"");
        return true;
    }

    /// <summary>The game made a menu element</summary>
    internal void ElementAdded(InterfaceMenu.MenuElement element) {
        if (TryGetSetting(element, out _, out _))
            SyncMarks();
    }

    /// <summary>.opendream ID: the user (or, for this session only, the game) picks an option entry</summary>
    internal void Run(string id, bool fromServer) {
        int? value = null;
        if (_byId.GetValueOrDefault(id) is not OptionEntry option) {
            if (!TryParseSetting(id, out var setting, out value)) {
                _sawmill.Warning($"{Command}: no option \"{id}\"");
                return;
            }

            if (setting == null || !setting.Available() || setting.Locked()) {
                SyncMarks();
                return;
            }

            option = setting;
        }

        if (fromServer) {
            NoteGameChange(option);
        } else {
            _userValues.Remove(option.Key);
            if (option.Key == LightLook)
                _userValues.Remove(EngineLight);
        }

        if (option is ToggleEntry toggle)
            toggle.Set(!toggle.Get());
        else if (option is ChoiceEntry choice)
            choice.Select();
        else if (option is Setting picked)
            picked.Pick(value ?? (picked.Shown() == 0 ? 1 : 0));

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
            case null when TryGetSetting(element, out var setting, out var value):
                if (setting != null && setting.Available() && !setting.Locked() && IsMarked(setting, value) != isChecked &&
                    (value == null || isChecked)) {
                    NoteGameChange(setting);
                    setting.Pick(value ?? (isChecked ? 1 : 0));
                }

                break;
            default:
                return;
        }

        SyncMarks();
    }

    private static bool IsMarked(Setting setting, int? value) {
        var shown = setting.Shown();
        return value == null ? shown != 0 : shown == value;
    }

    private const string LightLook = "light_look", EngineLight = "engine_lighting";

    /// <summary>The user's value of each option the game changed (by key)</summary>
    private readonly Dictionary<string, (OptionEntry Option, object Value)> _userValues = new();

    private void NoteGameChange(OptionEntry option) {
        _userValues.TryAdd(option.Key, (option, option.Value()));
        // A game's pick of the SS14 look may turn engine lighting on: that is for this session too
        if (option.Key == LightLook && _settings.GetValueOrDefault(EngineLight) is { } light)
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

    /// <summary>True if the element's mark changed, or if it's shown or greyed out now and wasn't before</summary>
    private bool SyncGameElement(InterfaceMenu.MenuElement element) {
        if (_byId.ContainsKey(element.Id.AsRaw()))
            return false;

        var isSetting = TryGetSetting(element, out var setting, out var value);
        var available = !isSetting || setting != null && setting.Available();
        var locked = setting != null && setting.Locked();
        var changed = element.Available != available || element.Locked != locked;
        element.Available = available;
        element.Locked = locked;
        if (setting == null)
            return changed;

        var isChecked = IsMarked(setting, value);
        if (element.MenuElementDescriptor.IsChecked.Value != isChecked) {
            element.MenuElementDescriptor.IsChecked = new DMFPropertyBool(isChecked);
            changed = true;
        }

        return changed;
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

                if (element.MenuElementDescriptor.IsChecked.Value == value)
                    continue;

                element.MenuElementDescriptor.IsChecked = new DMFPropertyBool(value);
                changed.Add(menu);
            }

            foreach (var element in menu.MenuElementsById.Values) {
                if (SyncGameElement(element))
                    changed.Add(menu);
            }
        }

        foreach (var menu in changed)
            menu.CreateMenu();
    }
}
