using OpenDreamClient.Interface.Controls;
using OpenDreamShared.Interface.Descriptors;
using OpenDreamShared.Interface.DMF;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Input;
using Robust.Shared.IoC;
using Robust.Shared.Maths;
using Robust.Shared.Log;
using System.Numerics;

namespace OpenDreamClient.Interface;

internal sealed class BrowsePopup {
    public event Action? Closed;

    public readonly ControlBrowser Browser;
    public readonly ControlWindow WindowElement;

    private readonly ChromelessBrowseWindow _window;
    private bool _closed;
    /// Whether anything set is-visible since the current page was sent. TGUI pages show and hide
    /// themselves; any other page is shown once it loads, as BYOND shows every browse() popup.
    private bool _visibilitySet;

    private IInputManager? _inputManager;
    private bool _nativeDragging;
    private Vector2i _nativeDragOffset;

    /// <param name="size">browse()'s size: display pixels, as BYOND (tg: width * dpi)</param>
    public BrowsePopup(string name, Vector2i size) {
        size = PixelsToUnits(size, IoCManager.Resolve<IUserInterfaceManager>().RootControl.UIScale);
        WindowDescriptor popupWindowDescriptor = new WindowDescriptor(name,
            new() {
                new ControlDescriptorBrowser {
                    Id = new DMFPropertyString("browser"),
                    Size = new DMFPropertySize(size),
                    Anchor1 = new DMFPropertyPos(0, 0),
                    Anchor2 = new DMFPropertyPos(100, 100)
                }
            }) {
                Size = new DMFPropertySize(size),
                IsPane = new DMFPropertyBool(true)
            };

        WindowElement = new ControlWindow(popupWindowDescriptor);
        WindowElement.CreateChildControls();

        _window = new ChromelessBrowseWindow(name, size, WindowElement.UIElement);
        _size = size;
        _window.OnClose += OnWindowClosed;
        _window.OnResized += OnWindowResized;

        Browser = (ControlBrowser)WindowElement.ChildControls[0];
        Browser.NativeDragStarted += StartNativeDrag;
        Browser.NativeDragEnded += EndNativeDrag;
        Browser.PageLoaded += OnPageLoaded;
        Browser.PageTitleChanged += UsePageTitle;
    }

    /// <summary>Call before sending a new page to this popup.</summary>
    public void PageSent() {
        _visibilitySet = false;
        if (!(_window.Visible && _window.IsOpen))
            _openOrder = ++_openCount;
    }

    // Open popups, and the order of the browse() calls that open them. BYOND shows a popup at its browse() and
    // puts it in front; here a popup shows when its page has loaded, which can be in another order (TG-34).
    private static readonly List<BrowsePopup> OpenPopups = new();
    private static long _openCount;
    private long _openOrder;

    /// <summary>Puts the popups that browse() opened after this one back over it. True if there is one.</summary>
    private bool KeepLaterOnTop() {
        var later = OpenPopups.FindAll(p => p != this && p._openOrder > _openOrder && p._window.IsOpen && p._window.Visible);
        later.Sort((a, b) => a._openOrder.CompareTo(b._openOrder));
        foreach (var popup in later)
            popup._window.MoveToFront();
        return later.Count > 0;
    }

    private void OnPageLoaded() {
        Logger.GetSawmill("opendream.popup").Debug($"loaded [{_window.Name}] {Browser.PageMs}ms");
        UsePageTitle();
        if (!_visibilitySet && !_closed)
            SetVisible(true);
    }

    /// <summary>Shows the page's title, even if it's empty. Like in BYOND, it overrides a title set by winset.</summary>
    private void UsePageTitle() {
        WindowElement.WindowDescriptor.Title = new DMFPropertyString(Browser.PageTitle ?? string.Empty);
        _window.SetTitle(WindowElement.Title);
    }

    /// <summary>The title bar's text (test probe)</summary>
    public string? TitleText => _window.TitleText;

    /// <summary>The title bar's text as drawn, cut to fit (test probe)</summary>
    public string? TitleShown => _window.TitleShown;

    /// <summary>Test probe: sizes of the close button and its mark</summary>
    public (Vector2 Button, Vector2 Mark) CloseSizes => _window.CloseSizes;

    /// <summary>
    /// Begins moving the window from real mouse input instead of letting the page drag
    /// itself. Raised on the game thread (ControlBrowser marshals the page's beacon).
    ///
    /// Release also comes from the page: clicks consumed by UI controls never reach the
    /// input manager's key state, so IsKeyDown(MouseLeft) reads false during the entire
    /// drag and cannot be used to detect the release.
    /// </summary>
    private void StartNativeDrag() {
        if (_closed)
            return;

        _inputManager ??= IoCManager.Resolve<IInputManager>();

        var mouse = (Vector2i)_inputManager.MouseScreenPosition.Position;
        _nativeDragOffset = mouse - _window.GlobalPixelPosition;
        _nativeDragging = true;
        Logger.GetSawmill("opendream.popup").Debug(
            $"native drag start: mouse={mouse} window={_window.GlobalPixelPosition} offset={_nativeDragOffset}");
    }

    private void EndNativeDrag() {
        if (_nativeDragging) {
            Logger.GetSawmill("opendream.popup").Debug("native drag end");
            // The page's place is the window's last one before TGUI reads it
            UpdateBrowserGeometry();
            Browser.StoreTguiGeometry();
        }

        _nativeDragging = false;
    }

    /// <summary>
    /// Advances a native drag. Called every frame by the interface manager, on the game
    /// thread. Moving the window from real mouse input has no page round-trips, unlike
    /// TGUI's own screenX-derived drag, whose backing geometry races the mouse events
    /// that follow each move and stutters.
    /// </summary>
    public void ProcessNativeDrag() {
        UpdatePendingShow();
        if (!_closed) {
            Browser.WatchPaintLag();
            RaiseOnFocus();
            KeepReachable();
        }

        if (!_nativeDragging || _inputManager == null)
            return;

        if (_closed) {
            _nativeDragging = false;
            return;
        }

        var mouse = (Vector2i)_inputManager.MouseScreenPosition.Position;
        SetPosition(mouse - _nativeDragOffset);
    }

    private IUserInterfaceManager? _uiManager;
    private Control? _lastKeyFocus, _lastControlFocus;

    /// <summary>
    /// A click in the popup brings it to the front, as a click on a Windows window. The page takes the press as raw
    /// input, so the window's own click handling (which does this) did not see it.
    /// </summary>
    private void RaiseOnFocus() {
        _uiManager ??= IoCManager.Resolve<IUserInterfaceManager>();
        var key = _uiManager.KeyboardFocused;
        var control = _uiManager.ControlFocused;
        if (key == _lastKeyFocus && control == _lastControlFocus)
            return;

        var entered = (key != _lastKeyFocus && InWindow(key)) || (control != _lastControlFocus && InWindow(control));
        _lastKeyFocus = key;
        _lastControlFocus = control;
        if (entered && _window.IsOpen && _window.Visible && !_window.IsAtFront())
            _window.MoveToFront();
    }

    private bool InWindow(Control? control) {
        for (; control != null; control = control.Parent) {
            if (control == _window)
                return true;
        }

        return false;
    }

    /// <summary>Test probe: the window is open and shown</summary>
    public bool IsShown => _window.IsOpen && _window.Visible;

    /// <summary>Test probe: the popup is drawn over all other windows</summary>
    public bool IsAtFront => _window.IsOpen && _window.IsAtFront();

    /// <summary>Test probe: a size in UI units, title bar included, set as the window's edge drag sets it</summary>
    public void TestResize(Vector2 size) => _window.SetSize = size;

    /// <summary>Test probe: the window's place and size in pixels, title bar included</summary>
    public UIBox2i PixelRect => UIBox2i.FromDimensions(_window.GlobalPixelPosition, _window.PixelSize);

    /// <summary>Test probe: the size of the game window area the popup is in, in pixels</summary>
    public Vector2i RoomPixels => _window.Parent?.PixelSize ?? Vector2i.Zero;

    // Width and title bar height (UI units) that stay in the game window, so the player can drag the popup back
    private const float KeepWidth = 64, KeepHeight = 32;

    /// <summary>
    /// A place where a part of the window can still be dragged: its top (title bar, or TGUI's) in the game window
    /// and at least KeepWidth of it across. A window put off the game window (dragged, a winset pos kept from a
    /// larger screen, a smaller game window) could not be reached again.
    /// </summary>
    private static Vector2 Reachable(Vector2 pos, Vector2 size, Vector2 room) {
        var x = Math.Clamp(pos.X, Math.Min(0, KeepWidth - size.X), Math.Max(0, room.X - KeepWidth));
        var y = Math.Clamp(pos.Y, 0, Math.Max(0, room.Y - KeepHeight));
        return new Vector2(x, y);
    }

    private void KeepReachable() {
        if (_window.Parent is not { } parent || !_window.Visible || _window.Dragging)
            return;

        var pos = _window.Position;
        var reachable = Reachable(pos, _window.Size, parent.Size);
        if (reachable == pos)
            return;

        LayoutContainer.SetPosition(_window, reachable);
        UpdateBrowserGeometry();
    }

    public void Open() {
        OpenPopups.Add(this);
        _window.OpenHiddenCentered();
        UpdateBrowserGeometry();
    }

    // A show waits until the page painted a frame at the window's size after the request, and the page and the
    // server sent no geometry for SettleMs: TGUI sets is-visible before its size and pos (they follow a winget of
    // pos). BYOND shows the window laid out; shown at once, it was a white box, then a page frame of another size.
    private const long SettleMs = 50;
    private const long MaxShowWaitMs = 1000;
    public int Shows { get; private set; }
    public int ShowTimeouts { get; private set; }
    private bool _showPending;
    private int _showPaintMark;
    private readonly System.Diagnostics.Stopwatch _showClock = new();
    private readonly System.Diagnostics.Stopwatch _settleClock = new();

    private void RequestShow() {
        if (!_showPending) {
            _showPending = true;
            _showClock.Restart();
        }

        _settleClock.Restart();
        _showPaintMark = Browser.PaintCount;
        Browser.RepaintPage();
    }

    private void UpdatePendingShow() {
        if (!_showPending)
            return;

        if (_closed) {
            _showPending = false;
            return;
        }

        var settled = _settleClock.ElapsedMilliseconds >= SettleMs && Browser.BridgeIdleMs >= SettleMs;
        var painted = Browser.PaintCount > _showPaintMark && Browser.PaintedAtViewSize;
        var timedOut = _showClock.ElapsedMilliseconds >= MaxShowWaitMs;
        if (!(settled && painted) && !timedOut)
            return;

        Logger.GetSawmill("opendream.popup").Debug(
            $"show [{_window.Name}] {Browser.PageMs}ms after {_showClock.ElapsedMilliseconds}ms{(timedOut && !(settled && painted) ? " (timed out)" : "")}");
        Shows++;
        if (!(settled && painted))
            ShowTimeouts++;
        _showPending = false;
        ShowNow();
    }

    /// <summary>winset focus=true: a shown popup comes to the front and takes the keys, as BYOND activates it</summary>
    private void Raise() {
        if (_closed || !_window.IsOpen || !_window.Visible)
            return;

        _openOrder = ++_openCount;
        _window.MoveToFront();
        FocusBrowser();
    }

    /// <summary>Focuses the page, for a popup that was already visible.</summary>
    public void Focus() => FocusBrowser();

    public void Close() {
        _window.Close();
    }

    /// <summary>
    /// browse(null) on a popup: BYOND keeps the window, hidden, with its size and options. The page is unloaded,
    /// so its scripts stop.
    /// </summary>
    public void Hide() {
        if (_closed)
            return;

        _visibilitySet = true; // Stays hidden until a new page is sent
        _hiddenByClose = true;
        SetVisible(false);
        Browser.ShutdownBrowser(); // A hidden browser that stays active holds CEF resources
    }

    /// <summary>A browse() to a popup that was closed takes the new size. One still open keeps its size.</summary>
    public void Reopen(Vector2i size) {
        if (!_hiddenByClose)
            return;

        _hiddenByClose = false;
        if (size.X > 0 && size.Y > 0)
            SetSize(PixelsToUnits(size, UIScale));
    }

    private static Vector2i PixelsToUnits(Vector2i pixels, float scale) =>
        new((int)MathF.Round(pixels.X / scale), (int)MathF.Round(pixels.Y / scale));

    private bool _hiddenByClose;

    /// <summary>The size browse() or a winset gave the page area</summary>
    private Vector2i _size;

    // Set by browse() or winset
    private bool _titlebar = true, _canClose = true, _canMinimize = true;

    /// <summary>Applies the options of a browse(). Null keeps the current value.</summary>
    public void ApplyOptions(bool? titlebar, bool? canClose, bool? canResize, bool? canMinimize) {
        _titlebar = titlebar ?? _titlebar;
        _canClose = canClose ?? _canClose;
        _canMinimize = canMinimize ?? _canMinimize;
        _window.Resizable = canResize ?? _window.Resizable;
        _window.SetFrame(_titlebar, _canClose);
    }

    public void SetProperty(string property, string value) {
        if (property is "pos" or "size" or "is-visible")
            Logger.GetSawmill("opendream.popup").Debug($"winset [{_window.Name}] {Browser.PageMs}ms {property}={value}");

        switch (property) {
            case "pos":
                SetPosition(new DMFPropertyPos(value).Vector);
                break;
            case "size": {
                // Display pixels, as pos (TGUI: CSS pixels times devicePixelRatio, which is the UI scale)
                SetSize(PixelsToUnits((Vector2i)new DMFPropertySize(value).Vector, UIScale));
                break;
            }
            case "is-visible": {
                _visibilitySet = true;
                var visible = new DMFPropertyBool(value).Value;
                // A window shown again (TGUI's kept windows) comes over the others, as a new one
                if (visible && !(_window.Visible && _window.IsOpen))
                    _openOrder = ++_openCount;
                SetVisible(visible);
                break;
            }
            case "focus":
                if (new DMFPropertyBool(value).Value)
                    Raise();
                WindowElement.SetProperty(property, value, manualWinset: true);
                break;
            case "can-resize":
                _window.Resizable = new DMFPropertyBool(value).Value;
                break;
            case "title":
                WindowElement.SetProperty(property, value, manualWinset: true);
                _window.SetTitle(WindowElement.Title);
                break;
            case "titlebar":
                ApplyOptions(new DMFPropertyBool(value).Value, null, null, null);
                break;
            case "can-close":
                ApplyOptions(null, new DMFPropertyBool(value).Value, null, null);
                break;
            case "can-minimize": // There's no button for it here
                ApplyOptions(null, null, null, new DMFPropertyBool(value).Value);
                break;
            default:
                WindowElement.SetProperty(property, value, manualWinset: true);
                break;
        }
    }

    public bool TryGetProperty(string property, out IDMFProperty? value) {
        switch (property) {
            case "pos":
                value = new DMFPropertyPos(_window.GlobalPixelPosition);
                return true;
            case "size":
            case "inner-size":
            case "outer-size": {
                // A window that is not laid out yet has no size, so it gives the size it was given
                var size = _window.Size - new Vector2(0, _window.TitlebarHeight);
                if (size.X <= 0 || size.Y <= 0)
                    size = _size;
                value = new DMFPropertySize(new Vector2i((int)MathF.Round(size.X * UIScale), (int)MathF.Round(size.Y * UIScale)));
                return true;
            }
            case "is-visible":
                // BYOND shows a popup at once. Here it waits for its page, so the page can hide itself without a
                // flash, but it counts as visible meanwhile.
                var showing = (!_visibilitySet || _showPending) && !_closed && !_hiddenByClose;
                value = new DMFPropertyBool((_window.Visible && _window.IsOpen) || showing);
                return true;
            case "can-resize":
                value = new DMFPropertyBool(_window.Resizable);
                return true;
            case "can-close":
                value = new DMFPropertyBool(_canClose);
                return true;
            case "can-minimize":
                value = new DMFPropertyBool(_canMinimize);
                return true;
            case "titlebar":
                value = new DMFPropertyBool(_titlebar);
                return true;
            case "type": // A browse() popup is a window of its own, not a pane
                value = new DMFPropertyString("MAIN");
                return true;
            case "is-pane":
                value = new DMFPropertyBool(false);
                return true;
            default:
                return WindowElement.TryGetProperty(property, out value);
        }
    }

    /// <summary>Display pixels per UI unit, also before the window is in the tree</summary>
    private float UIScale => _window.Root?.UIScale ?? IoCManager.Resolve<IUserInterfaceManager>().RootControl.UIScale;

    private void SetPosition(Vector2i position) {
        _settleClock.Restart();
        var pos = PixelToParentUiPosition(position);
        if (_window.Parent is { } parent) {
            var size = _window.Size.X > 0 ? _window.Size : _window.SetSize;
            pos = Reachable(pos, size, parent.Size);
        }

        LayoutContainer.SetPosition(_window, pos);
        UpdateBrowserGeometry();
    }

    private void SetSize(Vector2i size) {
        _settleClock.Restart();
        _size = new Vector2i(Math.Max(size.X, 150), Math.Max(size.Y, 50));
        size = new Vector2i(Math.Max(size.X, 150), Math.Max(size.Y, 50));
        _window.SetSize = size + new Vector2(0, _window.TitlebarHeight);
        // Engine plumbing, not a content winset: fully-anchored controls ignore manual
        // size winsets, but these panes must track the popup window's real size.
        WindowElement.SetProperty("size", $"{size.X}x{size.Y}");
        Browser.SetProperty("size", $"{size.X}x{size.Y}");
        UpdateBrowserGeometry();
    }

    private void SetVisible(bool visible) {
        if (visible && !(_window.Visible && _window.IsOpen)) {
            RequestShow();
            return;
        }

        // Shown already: a new page or is-visible=true keeps the keys where they are (BYOND: only an opened window
        // is activated; TGMC's sleeper sends its page again on each update)
        _showPending = false;
        _window.Visible = visible;
        UpdateBrowserGeometry();
    }

    private void ShowNow() {
        if (_window is { IsOpen: false })
            _window.OpenCentered();

        _window.Visible = true;
        Browser.MarkShown();
        UpdateBrowserGeometry();
        _window.MoveToFront();
        if (!KeepLaterOnTop())
            FocusBrowser();
    }

    /// <summary>
    /// Hands keyboard focus to the page when the popup is shown. BYOND focuses a
    /// window it opens, and TGUI's modals (the say window among them) expect to be
    /// typed into immediately. Robust focus is also what tells CEF the page is
    /// focused, so without this there is no caret and no :focus styling either.
    /// </summary>
    private void FocusBrowser() {
        if (_closed || !_window.IsOpen || !_window.Visible)
            return;

        // The web view inside the browser's panel takes the keys; the panel itself cannot (TGUI inputs had none)
        Browser.Focus();
    }

    private void UpdateBrowserGeometry() {
        var titlebarPixels = (int)(_window.TitlebarHeight * _window.UIScale);
        Browser.SetGeometryOrigin(_window.GlobalPixelPosition + new Vector2i(0, titlebarPixels));
    }

    private void OnWindowResized() {
        var size = _window.Size - new Vector2(0, _window.TitlebarHeight);
        var pixelSize = new Vector2i((int)size.X, (int)size.Y);
        WindowElement.SetProperty("size", $"{pixelSize.X}x{pixelSize.Y}");
        Browser.SetProperty("size", $"{pixelSize.X}x{pixelSize.Y}");
        UpdateBrowserGeometry();
    }

    private Vector2 PixelToParentUiPosition(Vector2i pixelPosition) {
        var parentPixelPosition = _window.Parent?.GlobalPixelPosition ?? Vector2i.Zero;
        var relativePixelPosition = pixelPosition - parentPixelPosition;
        var uiScale = _window.UIScale;

        return new Vector2(relativePixelPosition.X / uiScale, relativePixelPosition.Y / uiScale);
    }

    private void OnWindowClosed() {
        if (_closed)
            return;

        _closed = true;
        OpenPopups.Remove(this);
        Browser.ShutdownBrowser();
        Closed?.Invoke();
    }

    /// <summary>
    /// A popup window with no chrome of its own, unless browse() asked for a titlebar. TGUI's fancy
    /// windows turn the titlebar off and draw their own; plain HTML popups need one to be dragged.
    /// </summary>
    private sealed class ChromelessBrowseWindow : BaseWindow {
        private const float BarHeight = 22;
        public float TitlebarHeight => _bar.Visible ? BarHeight : 0;
        private readonly PanelContainer _bar;
        private readonly EllipsisLabel _title;
        private readonly Control _close;

        /// <summary>Shows or hides the title bar and its close button. The page keeps its size.</summary>
        public void SetFrame(bool titlebar, bool canClose) {
            _close.Visible = canClose;
            if (_bar.Visible == titlebar)
                return;

            var before = TitlebarHeight;
            _bar.Visible = titlebar;
            SetSize += new Vector2(0, TitlebarHeight - before);
        }

        /// <summary>Size of the close button and of the mark in it (test probe); zero when there is none</summary>
        public (Vector2 Button, Vector2 Mark) CloseSizes =>
            _bar.Visible && _close.Visible ? (_close.Size, _close.GetChild(0).Size) : (Vector2.Zero, Vector2.Zero);

        /// <summary>The text in the title bar (no bar: nothing)</summary>
        public void SetTitle(string title) {
            _title.FullText = title;
        }

        public string? TitleText => _bar.Visible ? _title.FullText : null;

        /// <summary>The title as drawn: cut with "..." when it is wider than the bar (test probe)</summary>
        public string? TitleShown => _bar.Visible ? _title.Text : null;

        public ChromelessBrowseWindow(string name, Vector2i size, Control contents) {
            Name = name;
            // Laid out while hidden, so the page is painted at the window's size before it shows
            ReservesSpace = true;
            SetSize = size + new Vector2(0, BarHeight);
            MinSize = new Vector2(150, 50);
            MouseFilter = MouseFilterMode.Stop;
            Resizable = true;

            // As a Windows caption button: wide, the mark in the middle, red under the mouse. It was a small grey
            // button with the mark against its edges.
            var closeNormal = new StyleBoxFlat(Color.FromHex("#202020"));
            var closeHover = new StyleBoxFlat(Color.FromHex("#c42b1c"));
            var cross = IoCManager.Resolve<Robust.Client.ResourceManagement.IResourceCache>()
                .GetResource<Robust.Client.ResourceManagement.TextureResource>("/Textures/Interface/cross.svg.png").Texture;
            var closeButton = new ContainerButton {
                Name = "PopupClose",
                MinSize = new Vector2(40, BarHeight),
                StyleBoxOverride = closeNormal,
                Children = {
                    new TextureRect {
                        Texture = cross,
                        Stretch = TextureRect.StretchMode.KeepAspectCentered,
                        SetSize = new Vector2(10, 10),
                        HorizontalAlignment = HAlignment.Center,
                        VerticalAlignment = VAlignment.Center,
                        MouseFilter = MouseFilterMode.Ignore
                    }
                }
            };
            closeButton.OnMouseEntered += _ => closeButton.StyleBoxOverride = closeHover;
            closeButton.OnMouseExited += _ => closeButton.StyleBoxOverride = closeNormal;
            closeButton.OnPressed += _ => Close();
            _close = closeButton;

            _title = new EllipsisLabel {
                FontColorOverride = Color.White,
                Margin = new Thickness(8, 0, 8, 0),
                VerticalAlignment = VAlignment.Center,
                HorizontalExpand = true,
                ClipText = true,
                MouseFilter = MouseFilterMode.Ignore
            };

            _bar = new PanelContainer {
                MinHeight = BarHeight,
                PanelOverride = new StyleBoxFlat(Color.FromHex("#202020")),
                Children = {
                    new BoxContainer {
                        Orientation = BoxContainer.LayoutOrientation.Horizontal,
                        Children = {
                            _title,
                            closeButton
                        }
                    }
                }
            };

            contents.VerticalExpand = true;
            AddChild(new BoxContainer {
                Orientation = BoxContainer.LayoutOrientation.Vertical,
                Children = {
                    _bar,
                    contents
                }
            });
        }

        public void OpenHiddenCentered() {
            Measure(Vector2Helpers.Infinity);

            if (!IsOpen)
                UserInterfaceManager.WindowRoot.AddChild(this);

            RecenterWindow(new Vector2(0.5f, 0.5f));
            Visible = false;
        }

        /// <summary>The window's own move or resize by the mouse is going on</summary>
        public bool Dragging { get; private set; }

        protected override void KeyBindDown(GUIBoundKeyEventArgs args) {
            base.KeyBindDown(args);
            if (args.Function == EngineKeyFunctions.UIClick)
                Dragging = GetDragModeFor(args.RelativePosition) != DragMode.None;
        }

        protected override void KeyBindUp(GUIBoundKeyEventArgs args) {
            base.KeyBindUp(args);
            if (args.Function == EngineKeyFunctions.UIClick)
                Dragging = false;
        }

        protected override DragMode GetDragModeFor(Vector2 relativeMousePos) {
            const int dragMarginSize = 6;

            if (!Resizable)
                return relativeMousePos.Y < TitlebarHeight ? DragMode.Move : DragMode.None;

            var mode = DragMode.None;
            if (relativeMousePos.Y < dragMarginSize)
                mode = DragMode.Top;
            else if (relativeMousePos.Y > Size.Y - dragMarginSize)
                mode = DragMode.Bottom;

            if (relativeMousePos.X < dragMarginSize)
                mode |= DragMode.Left;
            else if (relativeMousePos.X > Size.X - dragMarginSize)
                mode |= DragMode.Right;

            if (mode == DragMode.None && relativeMousePos.Y < TitlebarHeight)
                mode = DragMode.Move;

            return mode;
        }
    }

    /// <summary>
    /// One line of text. When it is wider than the label, it is cut and ends with "...", as Windows does in a title
    /// bar. Before, the title was cut off in the middle of a letter at the close button.
    /// </summary>
    private sealed class EllipsisLabel : Label {
        private string _fullText = string.Empty;
        private float _fitWidth = -1;

        public EllipsisLabel() {
            ClipText = true;
        }

        public string FullText {
            get => _fullText;
            set {
                _fullText = value;
                _fitWidth = -1;
                Text = value;
                InvalidateArrange();
            }
        }

        protected override Vector2 ArrangeOverride(Vector2 finalSize) {
            if (finalSize.X != _fitWidth) {
                _fitWidth = finalSize.X;
                var fitted = Fit(finalSize.X * UIScale);
                if (fitted != Text)
                    Text = fitted;
            }

            return base.ArrangeOverride(finalSize);
        }

        private string Fit(float pixels) {
            if (!TryGetStyleProperty<Font>(StylePropertyFont, out var font))
                font = UserInterfaceManager.ThemeDefaults.LabelFont;

            var scale = UIScale;
            float Width(string text) {
                var width = 0f;
                foreach (var rune in text.EnumerateRunes())
                    width += font.GetCharMetrics(rune, scale)?.Advance ?? 0;
                return width;
            }

            if (Width(_fullText) <= pixels)
                return _fullText;

            const string dots = "...";
            var room = pixels - Width(dots);
            var width = 0f;
            var end = 0;
            foreach (var rune in _fullText.EnumerateRunes()) {
                width += font.GetCharMetrics(rune, scale)?.Advance ?? 0;
                if (width > room)
                    break;
                end += rune.Value > 0xFFFF ? 2 : 1;
            }

            return _fullText.Substring(0, end).TrimEnd() + dots;
        }
    }
}
