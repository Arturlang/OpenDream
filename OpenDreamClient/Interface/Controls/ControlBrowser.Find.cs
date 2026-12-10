using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.WebView;
using Robust.Shared.Input;

namespace OpenDreamClient.Interface.Controls;

/// <summary>
/// Find in page (TG-21), as WebView2's find bar in BYOND 516: Ctrl+F the page did not use opens a bar at the top
/// right. Typing finds, Enter / F3 go to the next match, Shift+Enter / Shift+F3 to the one before, Esc closes.
/// </summary>
internal sealed partial class ControlBrowser {
    [Dependency] private IInputManager _inputManager = default!;

    private PanelContainer? _findBar;
    private LineEdit? _findText;
    private Label? _findCount;

    /// <summary>The last find result (test probe)</summary>
    public FindResult LastFindResult { get; private set; }

    public bool FindBarOpen => _findBar is { Visible: true };

    private void SetUpFind() {
        _webView.FindShortcutPressed += OnFindShortcut;
        _webView.FindResultReceived += OnFindResult;
    }

    private bool OnFindShortcut(FindShortcut shortcut) {
        if (shortcut == FindShortcut.Open || !FindBarOpen || string.IsNullOrEmpty(_findText?.Text)) {
            OpenFindBar();
            return true;
        }

        FindStep(shortcut == FindShortcut.Next);
        return true;
    }

    public void OpenFindBar() {
        if (_findBar == null)
            MakeFindBar();

        _findBar!.Visible = true;
        _findText!.GrabKeyboardFocus();
        _findText.CursorPosition = _findText.Text.Length;
        _findText.SelectionStart = 0;
        if (_findText.Text.Length > 0)
            _webView.Find(_findText.Text, true, false, false);
    }

    public void CloseFindBar() {
        if (!FindBarOpen)
            return;

        _findBar!.Visible = false;
        _webView.StopFinding(false); // As Chromium: the active match stays selected
        LastFindResult = default;
        _findCount!.Text = string.Empty;
        if (!_webView.Disposed)
            _webView.GrabKeyboardFocus();
    }

    private void FindStep(bool forward) {
        if (_findText is not { Text.Length: > 0 })
            return;

        _webView.Find(_findText.Text, forward, false, true);
    }

    private void OnFindResult(FindResult result) {
        _sawmill.Debug($"find [{ControlDescriptor.Id.Value}]: {result}");
        if (!FindBarOpen)
            return;

        // A new search in a windowless browser ends with matches but none active: go to the first, as WebView2 does
        if (result is { Final: true, ActiveMatch: <= 0, Count: > 0 }) {
            FindStep(true);
            return;
        }

        LastFindResult = result;
        _findCount!.Text = $"{result.ActiveMatch}/{result.Count}";
    }

    private void MakeFindBar() {
        _findText = new LineEdit { MinWidth = 140, PlaceHolder = "Find in page" };
        _findText.OnTextChanged += args => {
            if (args.Text.Length == 0) {
                _webView.StopFinding(true);
                LastFindResult = default;
                _findCount!.Text = string.Empty;
            } else {
                _webView.Find(args.Text, true, false, false);
            }
        };

        // Enter is TextSubmit; Shift+Enter goes back
        _findText.OnTextEntered += _ => FindStep(!_inputManager.IsKeyDown(Keyboard.Key.Shift));
        _findText.OnKeyBindDown += args => {
            if (args.Function == EngineKeyFunctions.TextReleaseFocus) {
                args.Handle();
                CloseFindBar();
            }
        };

        _findCount = new Label { MinWidth = 44, Align = Label.AlignMode.Center, FontColorOverride = Color.FromHex("#C8C8C8") };
        var previous = new Button { Text = "<", MinWidth = 22, ToolTip = "Previous (Shift+Enter)" };
        previous.OnPressed += _ => FindStep(false);
        var next = new Button { Text = ">", MinWidth = 22, ToolTip = "Next (Enter)" };
        next.OnPressed += _ => FindStep(true);
        var close = new Button { Text = "X", MinWidth = 22, ToolTip = "Close (Esc)" };
        close.OnPressed += _ => CloseFindBar();

        _findBar = new PanelContainer {
            HorizontalAlignment = Control.HAlignment.Right,
            VerticalAlignment = Control.VAlignment.Top,
            Margin = new Thickness(0, 4, 16, 0),
            Visible = false,
            PanelOverride = new StyleBoxFlat {
                BackgroundColor = Color.FromHex("#2B2B2B"), BorderColor = Color.FromHex("#5A5A5A"),
                BorderThickness = new Thickness(1), ContentMarginLeftOverride = 4, ContentMarginRightOverride = 4,
                ContentMarginTopOverride = 2, ContentMarginBottomOverride = 2
            },
            Children = {
                new BoxContainer {
                    Orientation = BoxContainer.LayoutOrientation.Horizontal,
                    SeparationOverride = 4,
                    Children = { _findText, _findCount, previous, next, close }
                }
            }
        };
        _panel.AddChild(_findBar);
    }
}
