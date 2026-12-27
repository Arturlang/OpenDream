using System.Diagnostics.CodeAnalysis;
using OpenDreamShared.Interface.Descriptors;
using OpenDreamShared.Interface.DMF;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;

namespace OpenDreamClient.Interface.Controls;

public sealed partial class ControlWindow : InterfaceControl {
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IUserInterfaceManager _uiMgr = default!;
    [Dependency] private Robust.Shared.Configuration.IConfigurationManager _cfg = default!;

    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.window");
    private readonly HashSet<string> _warnedAnchors = new();

    // NOTE: a "window" in BYOND does not necessarily map 1:1 to OS windows.
    // Just like in win32 (which is definitely what this is inspired by let's be real),
    // windows can be embedded into other windows as a way to do nesting.

    public readonly List<InterfaceControl> ChildControls = new();

    public string Title => WindowDescriptor.Title.Value;

    /// <summary>
    /// The window's macro set, or null when it names none or names one the skin does not
    /// define. Both are legal in BYOND - the window simply has no macros - so this must
    /// not be an indexer lookup: throwing here kills the whole interface load.
    /// </summary>
    public InterfaceMacroSet? Macro =>
        InterfaceManager.MacroSets.GetValueOrDefault(WindowDescriptor.Macro.AsRaw());

    public WindowDescriptor WindowDescriptor => (WindowDescriptor)ElementDescriptor;

    private PanelContainer _menuContainer = default!;
    private LayoutContainer _canvas = default!;

    /// <summary>Test probe: the menu bar shown in this window, or null</summary>
    public MenuBar? TestMenuBar => _menuContainer is { Visible: true, ChildCount: > 0 } ? _menuContainer.GetChild(0) as MenuBar : null;

    /// <summary>The window's inside, where its controls are placed (px)</summary>
    public Vector2i CanvasPixelSize => _canvas.PixelSize;

    private (OSWindow? osWindow, IClydeWindow? clydeWindow) _myWindow;

    /// <summary>
    /// UI-38: with the main window fullscreen, a window of its own (TGMC / tg say box, prompts) is drawn inside the
    /// main window, not as a second OS window: a window over a fullscreen game window made Windows stop presenting it
    /// directly, and the screen flashed black on each open and close. Null when the window is an OS window or none.
    /// </summary>
    private PanelContainer? _inClient;

    /// <summary>The OS window is closed to move the contents in-client or back: no on-close command</summary>
    private bool _switchingHost;

    /// <summary>A winset gave the window a place (desktop pixels, in ControlDescriptor.Pos)</summary>
    private bool _posByWinset;

    /// <summary>A window of its own (not a pane, not the main window) goes in-client while the main is fullscreen</summary>
    private bool WantsInClient => !WindowDescriptor.IsPane.Value && !WindowDescriptor.IsDefault.Value &&
                                  InterfaceManager is DreamInterfaceManager { MainFullscreen: true };

    /// <summary>Test probe: the window is drawn inside the main window (UI-38)</summary>
    public bool InClient => _inClient != null;

    /// <summary>For the test probe. Whether this is a separate window with the OS's title bar.</summary>
    public bool HasOsTitleBar => _myWindow.osWindow is { } window && (window.WindowStyles & OSWindowStyles.NoTitleBar) == 0;

    /// <summary>The size the controls' pos and size are measured from, kept when a winset changes the size</summary>
    private Vector2i? _anchorBase;

    /// The skin size last pushed to the OS window, so a size the user dragged to is not
    /// snapped back on every unrelated descriptor update.
    private Vector2i? _appliedSize;
    private bool _wasVisible;

    /// <summary>The OS window was shown or a winset gave it a place</summary>
    private bool _placed;

    private string _currentStatus = string.Empty;

    /// <summary>The window whose child or tab control shows this pane, if any. Status text goes up to it.</summary>
    public ControlWindow? HostWindow { get; set; }

    public ControlWindow(WindowDescriptor windowDescriptor) : base(windowDescriptor, null) {
        IoCManager.InjectDependencies(this);
    }

    /// <summary>The bar shown when the window has no menu (see OpenDreamMenu), or null</summary>
    private MenuBar? _menuFallback;

    /// <summary>
    /// UI-40: Linux and macOS have no title bar menu of ours: with no bar, the OpenDream menu had no place to click.
    /// There the main window shows a bar with it.
    /// </summary>
    public void SetMenuFallback(MenuBar? bar) {
        if (bar == _menuFallback)
            return;

        _menuFallback = bar;
        UpdateMenuBar();
    }

    private void UpdateMenuBar() {
        _menuContainer.RemoveAllChildren();
        if (InterfaceManager.Menus.TryGetValue(WindowDescriptor.Menu.Value, out var menu)) {
            _menuContainer.AddChild(menu.MenuBar);
            _menuContainer.Visible = true;
        } else if (_menuFallback != null) {
            _menuFallback.Orphan(); // (it may be in the window of the last skin)
            _menuContainer.AddChild(_menuFallback);
            _menuContainer.Visible = true;
        } else {
            _menuContainer.Visible = false;
        }
    }

    public IClydeWindow? GetClydeWindow() {
        return _myWindow.osWindow is null ? _myWindow.clydeWindow : _myWindow.osWindow.ClydeWindow;
    }

    protected override void UpdateElementDescriptor() {
        // Don't call base.UpdateElementDescriptor();

        UpdateMenuBar();

        // A main window with no bar has the OpenDream menu in its title bar menu
        (InterfaceManager as DreamInterfaceManager)?.OpenDreamMenu?.MarkDirty();

        if (!WindowDescriptor.IsPane.Value && (!WindowDescriptor.IsDefault.Value || _myWindow.clydeWindow != null || _myWindow.osWindow != null)) {
            UpdateTitleBar();
            UpdateWindowAttributes(_myWindow);
        }

        if (WindowDescriptor.IsDefault.Value) {
            Macro?.SetActive();
        }
    }

    /// <summary>
    /// Closes the window if it is a child window. No effect if it is either a default window or a pane
    /// </summary>
    public void CloseChildWindow() {
        if(_myWindow.osWindow is not null)
            _myWindow.osWindow.Close();

        if (_inClient != null) {
            RemoveInClient();
            if (!string.IsNullOrWhiteSpace(WindowDescriptor.OnClose.Value))
                InterfaceManager.RunCommand(WindowDescriptor.OnClose.Value);
            _wasVisible = false;
        }
    }

    /// <summary>
    /// Each frame: a window of its own moves in-client when the main window went fullscreen, and back to an OS
    /// window when it left fullscreen. The contents (a browser's page among them) are moved, not made again.
    /// </summary>
    public void SyncHost() {
        if (WindowDescriptor.IsPane.Value || WindowDescriptor.IsDefault.Value)
            return;

        var wants = WantsInClient;
        if (wants == (_inClient != null))
            return;

        var hadKeys = HasKeyboardFocus();
        try {
            MoveHost(wants);
        } finally {
            _switchingHost = false;
        }

        if (hadKeys && WindowDescriptor.IsVisible.Value)
            FocusFirstControl();
    }

    private bool HasKeyboardFocus() {
        for (var focused = _uiMgr.KeyboardFocused; focused != null; focused = focused.Parent) {
            if (focused == UIElement)
                return true;
        }

        return false;
    }

    /// <summary>
    /// titlebar, can-close or can-minimize changed: the OS window only takes its style when it's made, so the contents
    /// move to a new one at the same place
    /// </summary>
    public void UpdateTitleBar() {
        if (_myWindow.osWindow is not { ClydeWindow: { } oldWindow } osWindow || _titleBarOptions == TitleBarOptions)
            return;

        _titleBarOptions = TitleBarOptions;
        if (osWindow.WindowStyles == GetWindowStyles())
            return;

        var (position, size, placed) = (oldWindow.Position, oldWindow.Size, _placed);
        var hadKeys = HasKeyboardFocus();
        _switchingHost = true;
        try {
            UIElement.Orphan();
            osWindow.Close();
            _myWindow = (null, _myWindow.clydeWindow);
            var newWindow = CreateWindow();
            SetOsWindowSize(newWindow, size);
            if (placed && newWindow.ClydeWindow != null) {
                newWindow.ClydeWindow.Position = position;
                _placed = true;
            }
        } finally {
            _switchingHost = false;
        }

        if (hadKeys && WindowDescriptor.IsVisible.Value)
            FocusFirstControl();
    }

    private (bool, bool, bool) TitleBarOptions =>
        (WindowDescriptor.TitleBar.Value, WindowDescriptor.CanClose.Value, WindowDescriptor.CanMinimize.Value);

    // Those the OS window was made with
    private (bool, bool, bool) _titleBarOptions;

    private void MoveHost(bool wants) {
        if (wants) {
            if (_myWindow.osWindow is not { } osWindow)
                return; // Made when the window is next updated
            _switchingHost = true;
            UIElement.Orphan();
            osWindow.Close();
            _switchingHost = false;
            _myWindow = (null, _myWindow.clydeWindow);
            UpdateWindowAttributes(_myWindow);
        } else {
            RemoveInClient();
            _switchingHost = true;
            UpdateWindowAttributes(_myWindow); // Makes the OS window
            _switchingHost = false;
        }
    }

    private void RemoveInClient() {
        if (_inClient == null)
            return;

        UIElement.Orphan();
        _inClient.Orphan();
        _inClient = null;
    }

    /// <summary>The in-client host: in the main window's window layer, over the map, at the window's place</summary>
    private void UpdateInClientAttributes() {
        var scale = _uiMgr.RootControl.UIScale;
        if (_inClient == null) {
            _inClient = new PanelContainer { MouseFilter = Control.MouseFilterMode.Stop };
            UIElement.Orphan();
            _inClient.AddChild(UIElement);
            LetParentControlSizeWindow();
            _uiMgr.WindowRoot.AddChild(_inClient);
            _placed = false;
        }

        var background = WindowDescriptor.BackgroundColor.Value != Color.Transparent
            ? WindowDescriptor.BackgroundColor.Value
            : DreamStylesheet.DefaultBackgroundColor;
        _inClient.PanelOverride = new StyleBoxFlat(background);

        var size = (Vector2i)ControlDescriptor.Size.Vector;
        if (size is { X: > 0, Y: > 0 })
            _inClient.SetSize = size / scale;

        var visible = WindowDescriptor.IsVisible.Value;
        if (visible && !_placed) {
            // As the OS window: at its winset place (desktop pixels) on the main window, else centred on it
            _placed = true;
            var main = _clyde.MainWindow;
            Vector2 pixels;
            if (_posByWinset)
                pixels = ControlDescriptor.Pos.Vector - main.Position;
            else
                pixels = (main.Size - size) / 2;
            LayoutContainer.SetPosition(_inClient, Vector2.Max(pixels / scale, Vector2.Zero));
        }

        if (visible && !_inClient.Visible)
            _inClient.SetPositionLast(); // Over other windows and popups, as a window that is shown

        _inClient.Visible = visible;
        foreach (var control in ChildControls) {
            if (control is ControlBrowser browser)
                browser.SetWindowShown(visible);
        }
    }

    public OSWindow CreateWindow(IClydeWindow? owner = null, WindowStartupLocation? startupLocation = null, bool useMainWindowOwner = true) {
        if(_myWindow.osWindow is not null)
            return _myWindow.osWindow;

        OSWindow window = new();
        window.WindowStyles = GetWindowStyles();
        _titleBarOptions = TitleBarOptions;
        if(UIElement.Parent is not null)
            UIElement.Orphan();
        window.Children.Add(UIElement);
        // The contents fill the OS window. A size set before the window was made fixed them: when the window
        // grew (TGMC's say box going to 2 lines) the contents kept the old size in its middle.
        LetParentControlSizeWindow();

        // MISC-52: the skin size is display pixels (BYOND); the OS window takes UI units times the scale
        var scale = _uiMgr.RootControl.UIScale;
        if (ControlDescriptor.Size.X == 0)
            window.SetWidth = window.MaxWidth;
        else
            window.SetWidth = ControlDescriptor.Size.X / scale;
        if (ControlDescriptor.Size.Y == 0)
            window.SetHeight = window.MaxHeight;
        else
            window.SetHeight = ControlDescriptor.Size.Y / scale;

        window.Closing += _ => {
            if (_switchingHost)
                return;

            // A window can have a command set to be run when it's closed
            if (!string.IsNullOrWhiteSpace(WindowDescriptor.OnClose.Value)) {
                InterfaceManager.RunCommand(WindowDescriptor.OnClose.Value);
            }

            _myWindow = (null, _myWindow.clydeWindow);
            _wasVisible = false;
        };
        window.StartupLocation = startupLocation ?? WindowStartupLocation.CenterOwner;
        window.Owner = useMainWindowOwner ? owner ?? _clyde.MainWindow : owner;

        _myWindow = (window, _myWindow.clydeWindow);
        _placed = false;
        window.Create();
        // Back from in-client (fullscreen left): the place a winset gave it
        if (_switchingHost && _posByWinset && window.ClydeWindow != null) {
            window.ClydeWindow.Position = (Vector2i)ControlDescriptor.Pos.Vector;
            _placed = true;
        }

        UpdateWindowAttributes(_myWindow);
        return window;
    }

    private OSWindowStyles GetWindowStyles() {
        var styles = OSWindowStyles.None;

        if (!WindowDescriptor.TitleBar.Value || IsSmallBrowserOnlyWindow()) {
            styles |= OSWindowStyles.NoTitleBar;
        } else if (!WindowDescriptor.CanClose.Value || !WindowDescriptor.CanMinimize.Value) {
            styles |= OSWindowStyles.NoTitleOptions;
        }

        return styles;
    }

    private bool IsSmallBrowserOnlyWindow() {
        if (WindowDescriptor.StatusBar.Value || WindowDescriptor.Size.Y > 100)
            return false;

        var hasBrowser = false;
        foreach (var descriptor in WindowDescriptor.ControlDescriptors) {
            if (descriptor is ControlDescriptorBrowser)
                hasBrowser = true;
        }

        return hasBrowser && (!WindowDescriptor.CanMinimize.Value || string.IsNullOrWhiteSpace(WindowDescriptor.Title.Value));
    }

    public void RegisterOnClydeWindow(IClydeWindow window) {
        // todo: listen for closed.
        if(_myWindow.osWindow is not null){
            _myWindow.osWindow.Close();
            UIElement.Orphan();
        }

        _myWindow = (null, window);
        LetParentControlSizeWindow();
        UpdateWindowAttributes(_myWindow);
    }

    public void RegisterAsEmbeddedPane() {
        if (!WindowDescriptor.IsPane.Value)
            return;

        LetParentControlSizeWindow();
        UpdateAnchors();
    }

    private void LetParentControlSizeWindow() {
        UIElement.SetWidth = float.NaN;
        UIElement.SetHeight = float.NaN;
    }

    public void UpdateAnchors() {
        var windowSize = Size;
        if (windowSize.X == 0)
            windowSize.X = _canvas.PixelWidth;
        if (windowSize.Y == 0)
            windowSize.Y = _canvas.PixelHeight;

        for (int i = 0; i < ChildControls.Count; i++) {
            InterfaceControl control = ChildControls[i];
            var element = control.UIElement;
            var elementPos = control.Pos;
            var elementSize = control.Size;

            // BYOND's skin files write "none" as -1,-1. /tg/'s tooltip has anchor2 -1,-1 and a winset anchor1=0,0:
            // a warning on each layout (LOG-4).
            var anchor1 = AnchorOrNone(control.Anchor1);
            var anchor2 = AnchorOrNone(control.Anchor2);
            if (anchor1.HasValue) {
                var anchorTo = control.AnchorPosition;

                // Defaults to anchoring relative to the DMF-defined size
                var baseSize = _anchorBase ?? (Vector2i)Size.Vector;
                if (anchorTo.X == 0)
                    anchorTo.X = baseSize.X;
                if (anchorTo.Y == 0)
                    anchorTo.Y = baseSize.Y;

                var offset1X = elementPos.X - (anchorTo.X * anchor1.Value.X / 100f);
                var offset1Y = elementPos.Y - (anchorTo.Y * anchor1.Value.Y / 100f);
                var left = (_canvas.Width * anchor1.Value.X / 100) + offset1X;
                var top = (_canvas.Height * anchor1.Value.Y / 100) + offset1Y;
                LayoutContainer.SetMarginLeft(element, Math.Max(left, 0));
                LayoutContainer.SetMarginTop(element, Math.Max(top, 0));

                if (anchor2.HasValue) {
                    if (anchor2.Value.X < anchor1.Value.X || anchor2.Value.Y < anchor1.Value.Y) {
                        // Once for each element: this runs on each layout
                        if (_warnedAnchors.Add(control.Id.Value))
                            _sawmill.Warning($"Invalid anchor2 value in DMF for element {control.Id}. Ignoring.");
                    } else {
                        var offset2X = (elementPos.X + elementSize.X) -
                                       (anchorTo.X * anchor2.Value.X / 100);
                        var offset2Y = (elementPos.Y + elementSize.Y) -
                                       (anchorTo.Y * anchor2.Value.Y / 100);
                        var width = (_canvas.Width * anchor2.Value.X / 100) + offset2X - left;
                        var height = (_canvas.Height * anchor2.Value.Y / 100) + offset2Y - top;
                        element.SetWidth = Math.Max(width, 0);
                        element.SetHeight = Math.Max(height, 0);
                    }
                }
            }
        }
    }

    /// <summary>An anchor, or null for none (BYOND writes none as -1,-1)</summary>
    public static DMFPropertyPos? AnchorOrNone(DMFPropertyPos? anchor) =>
        anchor is { X: >= 0, Y: >= 0 } ? anchor : null;

    /// <summary>
    /// Updates the control's anchoring position to the window's current size.
    /// Also updates other controls' anchoring position if they have a size of 0.
    /// </summary>
    /// <param name="control">The control triggering the anchor update</param>
    public void UpdateAnchorPosition(InterfaceControl control) {
        control.AnchorPosition = _canvas.PixelSize;

        // Also update the anchor position for anything with a size of 0
        foreach (var child in ChildControls) {
            if (child.UIElement.SetWidth == 0)
                child.AnchorPosition = child.AnchorPosition with {X = _canvas.PixelWidth + child.Size.X};
            if (child.UIElement.SetHeight == 0)
                child.AnchorPosition = child.AnchorPosition with {Y = _canvas.PixelHeight + child.Size.Y};
        }

        UpdateAnchors();
    }

    public override void Output(string value, string? data) {
        if (data == null)
            return;

        foreach (var child in ChildControls) {
            if (child is ControlBrowser browser) {
                browser.Output(value, data);
                return;
            }
        }
    }

    private void UpdateWindowAttributes((OSWindow? osWindow, IClydeWindow? clydeWindow) windowRoot) {
        // TODO: this would probably be cleaner if an OSWindow for MainWindow was available.
        var (osWindow, clydeWindow) = windowRoot;

        if (osWindow == null && clydeWindow == null && (WantsInClient || _inClient != null)) {
            if (!WantsInClient) { // Fullscreen left before SyncHost ran
                RemoveInClient();
                CreateWindow();
                return;
            }

            UpdateInClientAttributes();
            var shown = WindowDescriptor.IsVisible.Value;
            if (shown && !_wasVisible)
                FocusFirstControl();
            _wasVisible = shown;
            return;
        }

        //if our window is null or closed, we need to create a new one. Otherwise we need to update the existing one.
        if(osWindow == null && clydeWindow == null) {
            CreateWindow();
            return; //we return because CreateWindow() calls UpdateWindowAttributes() again.
        }

        if (osWindow != null) osWindow.Title = Title;
        // The main window's title ends with the build's commit: a bug report then says which code it is against
        else if (clydeWindow != null) clydeWindow.Title = string.IsNullOrWhiteSpace(Title)
            ? $"OpenDream {OpenDreamShared.BuildInfo.Commit}"
            : $"{Title} - OpenDream {OpenDreamShared.BuildInfo.Commit}";

        WindowRoot? root = null;
        if (osWindow?.Window != null)
            root = _uiMgr.GetWindowRoot(osWindow.Window);
        else if (clydeWindow != null)
            root = _uiMgr.GetWindowRoot(clydeWindow);

        if (root != null) {
            root.BackgroundColor = (WindowDescriptor.BackgroundColor.Value != Color.Transparent)
                ? WindowDescriptor.BackgroundColor.Value
                : DreamStylesheet.DefaultBackgroundColor;
        }

        if (osWindow != null && osWindow.ClydeWindow != null) {
            // MISC-52: the window was centred on the main window when it was made (skin load, hidden); the main
            // window may have moved or grown since. Centre it when it first shows, unless a winset placed it.
            if (WindowDescriptor.IsVisible.Value && !_placed) {
                _placed = true;
                var main = _clyde.MainWindow;
                var shownSize = (Vector2i)ControlDescriptor.Size.Vector;
                if (shownSize is { X: > 0, Y: > 0 })
                    osWindow.ClydeWindow.Position = main.Position + (main.Size - shownSize) / 2;
            }

            osWindow.ClydeWindow.IsVisible = WindowDescriptor.IsVisible.Value;
            // Its browsers paint 10 frames a second while the window is hidden (PERF-16)
            foreach (var control in ChildControls) {
                if (control is ControlBrowser browser)
                    browser.SetWindowShown(WindowDescriptor.IsVisible.Value);
            }
        } else if (clydeWindow != null) {
            clydeWindow.IsVisible = WindowDescriptor.IsVisible.Value;
            // tg and TGMC: winset(mainwindow, "is-fullscreen=true"). Was kept in the skin only (MISC-47).
            // BYOND: maximized with no title bar covers the whole monitor, as is-fullscreen (RW's login)
            if (WindowDescriptor.IsDefault.Value)
                (InterfaceManager as DreamInterfaceManager)?.SetMainFullscreen(WindowDescriptor.IsFullscreen.Value || MaximizedBorderless);
        }

        // As BYOND: a window that is shown gets keyboard focus (TGMC's say box is typed into at once, Esc closes it)
        var visible = WindowDescriptor.IsVisible.Value;
        if (visible && !_wasVisible && !WindowDescriptor.IsDefault.Value)
            FocusFirstControl();
        _wasVisible = visible;

        // CreateWindow() sizes the windows it makes, but the default window is Robust's
        // main window and already exists by the time the skin loads - so nothing ever
        // applied its `size`, and it opened at the engine default instead.
        var size = (Vector2i)ControlDescriptor.Size.Vector;
        if (size is {X: > 0, Y: > 0} && size != _appliedSize) {
            _appliedSize = size;

            if (osWindow != null)
                SetOsWindowSize(osWindow, size);
            else if (clydeWindow != null)
                clydeWindow.Size = size;
        }

        // A maximized main window with a title bar is a plain OS maximize; a harness test client keeps its window
        var maximize = WindowDescriptor.IsDefault.Value && WindowDescriptor.IsMaximized.Value && !MaximizedBorderless;
        if (maximize && !_maximized && clydeWindow != null && !_cfg.GetCVar(OpenDreamShared.OpenDreamCVars.TestWindowKept))
            clydeWindow.Maximize();
        _maximized = maximize;
    }

    /// <summary>is-maximized with titlebar=false: BYOND covers the whole monitor with the window</summary>
    private bool MaximizedBorderless => WindowDescriptor.IsMaximized.Value && !WindowDescriptor.TitleBar.Value;

    /// <summary>The main window's is-maximized was last applied as a plain maximize</summary>
    private bool _maximized;

    /// <summary>
    /// MISC-52: pages in a child OS window see its place on the desktop as screenLeft/screenTop and in their mouse
    /// events' screenX/Y (tgui-say drags its window by these). They saw 0,0: a drag put the window at the pointer's
    /// move in the page. Each frame; a page gets the new place only when it changed.
    /// </summary>
    public void UpdatePageGeometry() {
        if (_inClient is { Visible: true }) {
            var origin = _clyde.MainWindow.Position;
            foreach (var control in ChildControls) {
                if (control is ControlBrowser browser && browser.UIElement.IsInsideTree)
                    browser.SetGeometryOrigin(origin + browser.UIElement.GlobalPixelPosition, onlyIfChanged: true);
            }

            return;
        }

        if (_myWindow.osWindow?.ClydeWindow is not { IsVisible: true } window)
            return;

        foreach (var control in ChildControls) {
            if (control is ControlBrowser browser && browser.UIElement.IsInsideTree)
                browser.SetGeometryOrigin(window.Position + browser.UIElement.GlobalPixelPosition, onlyIfChanged: true);
        }
    }

    /// <summary>Display pixels per UI unit of this window (the main window's before it has its own)</summary>
    private float WindowScale {
        get {
            var window = GetClydeWindow();
            var root = window == null ? null : _uiMgr.GetWindowRoot(window);
            return root?.UIScale ?? _uiMgr.RootControl.UIScale;
        }
    }

    /// <summary>Whether this is an OS window (the main one or a child), not a pane</summary>
    private bool IsOsWindow => _myWindow.osWindow != null || _myWindow.clydeWindow != null || _inClient != null;

    /// <summary>Sizes an OS window to a skin size in display pixels; its contents get the size in UI units</summary>
    private void SetOsWindowSize(OSWindow osWindow, Vector2i pixels) {
        var scale = WindowScale;
        (osWindow.SetWidth, osWindow.SetHeight) = (pixels.X / scale, pixels.Y / scale);
        if (osWindow.ClydeWindow != null)
            osWindow.ClydeWindow.Size = pixels;
    }

    private static DMFPropertySize ToPixels(Vector2 units, float scale) =>
        new((int)MathF.Round(units.X * scale), (int)MathF.Round(units.Y * scale));

    private void FocusFirstControl() {
        foreach (var child in ChildControls) {
            if (child is ControlBrowser or ControlInput && child.UIElement.Visible) {
                child.Focus();
                return;
            }
        }
    }

    public void CreateChildControls() {
        foreach (ControlDescriptor controlDescriptor in WindowDescriptor.ControlDescriptors) {
            AddChild(controlDescriptor);
        }
    }

    public override void AddChild(ElementDescriptor descriptor) {
        if (descriptor is not ControlDescriptor controlDescriptor)
            throw new Exception($"Attempted to add {descriptor} to a window, but it was not a control");
        if (controlDescriptor is WindowDescriptor)
            throw new Exception("Cannot add a window to a window");

        InterfaceControl control = controlDescriptor switch {
            ControlDescriptorChild => new ControlChild(controlDescriptor, this),
            ControlDescriptorInput => new ControlInput(controlDescriptor, this),
            ControlDescriptorButton => new ControlButton(controlDescriptor, this),
            ControlDescriptorOutput => new ControlOutput(controlDescriptor, this),
            ControlDescriptorInfo => new ControlInfo(controlDescriptor, this),
            ControlDescriptorMap => new ControlMap(controlDescriptor, this),
            ControlDescriptorBrowser => new ControlBrowser(controlDescriptor, this),
            ControlDescriptorLabel => new ControlLabel(controlDescriptor, this),
            ControlDescriptorGrid => new ControlGrid(controlDescriptor, this),
            ControlDescriptorTab => new ControlTab(controlDescriptor, this),
            ControlDescriptorBar => new ControlBar(controlDescriptor, this),
            _ => throw new Exception($"Invalid descriptor {controlDescriptor.GetType()}")
        };

        // A browser in a window of its own (not a pane, not the main window) paints 10 frames a second while the window is
        // hidden (PERF-16); UpdateWindowAttributes tells it when that changes
        if (control is ControlBrowser browser && !WindowDescriptor.IsPane.Value && !WindowDescriptor.IsDefault.Value)
            browser.SetWindowShown(WindowDescriptor.IsVisible.Value);

        // Can't have out-of-order components, so make sure they're ordered properly
        if (ChildControls.Count > 0) {
            var prevPos = ChildControls[^1].Pos;
            var curPos = control.Pos;
            if (prevPos.X <= curPos.X && prevPos.Y <= curPos.Y)
                ChildControls.Add(control);
            else {
                _sawmill.Warning(
                    $"Out of order component {control.Id}. Elements should be defined in order of position. Attempting to fix automatically.");

                int i = 0;
                while (i < ChildControls.Count) {
                    prevPos = ChildControls[i].Pos;
                    if (prevPos.X <= curPos.X && prevPos.Y <= curPos.Y)
                        i++;
                    else
                        break;
                }

                ChildControls.Insert(i, control);
            }
        } else
            ChildControls.Add(control);

        // Robust centres a child bigger than its slot; BYOND keeps it at pos and clips the overflow
        control.UIElement.HorizontalAlignment = Control.HAlignment.Left;
        control.UIElement.VerticalAlignment = Control.VAlignment.Top;
        _canvas.Children.Add(control.UIElement);
    }

    public bool RemoveChild(InterfaceControl control) {
        if (!ChildControls.Remove(control))
            return false;

        WindowDescriptor.ControlDescriptors.Remove((ControlDescriptor)control.ElementDescriptor);
        control.UIElement.Orphan();
        control.Shutdown();
        return true;
    }

    // Because of how windows are not always real windows,
    // UIControl contains the *contents* of the window, not the actual OS window itself.
    protected override Control CreateUIElement() {
        var container = new BoxContainer {
            RectClipContent = true,
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            Children = {
                (_menuContainer = new PanelContainer {
                    PanelOverride = new StyleBoxFlat(Color.White),
                    HorizontalExpand = true
                }),
                (_canvas = new LayoutContainer {
                    InheritChildMeasure = false,
                    VerticalExpand = true
                })
            }
        };

        _canvas.OnResized += CanvasOnResized;

        return container;
    }

    private void CanvasOnResized() {
        UpdateAnchors();
    }

    public override bool TryGetProperty(string property, [NotNullWhen(true)] out IDMFProperty? value) {
        switch (property) {
            // MISC-52: an OS window gives its geometry in display pixels, as BYOND; a pane in UI units, as controls
            case "size": // ControlWindow has its own getter for this because it doesn't use SetSize
                value = IsOsWindow ? ToPixels(UIElement.Size, WindowScale) : new DMFPropertySize(UIElement.Size);
                return true;
            case "inner-size":
                value = IsOsWindow ? ToPixels(_canvas.Size, WindowScale) : new DMFPropertySize((int)_canvas.Width, (int)_canvas.Height);
                return true;
            case "pos" when _inClient != null:
                // Desktop pixels, as for an OS window
                value = new DMFPropertyPos(_clyde.MainWindow.Position + _inClient.GlobalPixelPosition);
                return true;
            case "pos" when GetClydeWindow() is { } posWindow:
                value = new DMFPropertyPos(posWindow.Position);
                return true;
            case "outer-size":
                if (_myWindow.osWindow?.ClydeWindow is { } outerWindow) {
                    value = new DMFPropertySize(outerWindow.Size);
                    return true;
                } else if (_myWindow.osWindow is not null) {
                    value = new DMFPropertySize((int)_myWindow.osWindow.Width, (int)_myWindow.osWindow.Height);
                    return true;
                } else if (_myWindow.clydeWindow is not null) {
                    value = new DMFPropertySize(_myWindow.clydeWindow.Size);
                    return true;
                } else {
                    value = new DMFPropertySize(UIElement.Size);
                    return true;
                }
            case "is-minimized":
                if (_myWindow.osWindow?.ClydeWindow != null) {
                    value = new DMFPropertyBool(_myWindow.osWindow.ClydeWindow.IsMinimized);
                    return true;
                } else if (_myWindow.clydeWindow is not null) {
                    value = new DMFPropertyBool(_myWindow.clydeWindow.IsMinimized);
                    return true;
                } else {
                    value = new DMFPropertyBool(false);
                    return true;
                }
            // is-maximized: RT cannot tell, so the skin's value. "Not minimized" made every shown window maximized.
            default:
                return base.TryGetProperty(property, out value);
        }
    }

    public override void SetProperty(string property, string value, bool manualWinset = false) {
        switch (property) {
            case "size":
                var size = new DMFPropertySize(value);
                // MISC-49: the controls' pos and size stay measured from the size they were made for
                if (manualWinset && _anchorBase == null && Size is { X: > 0, Y: > 0 })
                    _anchorBase = (Vector2i)Size.Vector;
                ControlDescriptor.Size = size;
                UpdateAnchors();

                if (_inClient != null) {
                    if (size is { X: > 0, Y: > 0 })
                        _inClient.SetSize = size.Vector / _uiMgr.RootControl.UIScale;
                    return;
                }

                if (_myWindow.osWindow == null && _myWindow.clydeWindow == null)
                    UIElement.SetSize = size.Vector;

                // MISC-49: BYOND resizes the main window too
                if (manualWinset && _myWindow.clydeWindow != null && size is { X: > 0, Y: > 0 }) {
                    var mainSize = (Vector2i)size.Vector;
                    _appliedSize = mainSize;
                    // UI-45: wingets after this winset see the new size
                    (InterfaceManager as DreamInterfaceManager)?.HoldWingetsForMainResize(mainSize);
                    _myWindow.clydeWindow.Size = mainSize;
                }

                if (_myWindow.osWindow is {ClydeWindow: not null}) {
                    // The window's contents take the new size too. Before, only the OS window grew: the contents
                    // kept the old size in its middle (TGMC's say box going to 2 lines: text 20 px down, cut off).
                    _appliedSize = (Vector2i)size.Vector;
                    SetOsWindowSize(_myWindow.osWindow, _appliedSize.Value);
                }

                return;
            case "pos":
                // Display pixels on the desktop. The skin's pos is not used: a new window is centred on the main one.
                ControlDescriptor.Pos = new DMFPropertyPos(value);
                if (manualWinset)
                    _posByWinset = true;
                if (manualWinset && _myWindow.osWindow?.ClydeWindow is { } movedWindow) {
                    movedWindow.Position = (Vector2i)ControlDescriptor.Pos.Vector;
                    _placed = true;
                } else if (manualWinset && _inClient != null) {
                    var pixels = ControlDescriptor.Pos.Vector - _clyde.MainWindow.Position;
                    LayoutContainer.SetPosition(_inClient, Vector2.Max(pixels / _uiMgr.RootControl.UIScale, Vector2.Zero));
                    _placed = true;
                }
                return;
        }

        base.SetProperty(property, value, manualWinset);
    }

    /// <summary>
    /// The status text (the name of the atom under the mouse) changed. A window with no on-status command passes it
    /// up to the window it is a pane of: /tg/'s map is in pane map_screen, and mapwindow's on-status fills its status bar.
    /// </summary>
    public void SetStatus(string status) {
        if (_currentStatus == status)
            return;

        _currentStatus = status;

        var onStatusCommand = WindowDescriptor.OnStatus.AsRaw();
        if (string.IsNullOrWhiteSpace(onStatusCommand)) {
            if (HostWindow != null && HostWindow != this)
                HostWindow.SetStatus(status);
            return;
        }

        onStatusCommand = onStatusCommand.Replace("[[*]]", new DMFPropertyString(status).AsArg());
        InterfaceManager.RunCommand(onStatusCommand);
    }
}
