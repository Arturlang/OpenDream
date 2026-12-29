using System.ComponentModel;
using System.Text;
using System.Web;
using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace OpenDreamClient.Interface.Prompts;

/// <summary>
/// An input() or alert() window. Keys work as in BYOND's prompts, which are Windows dialogs: Tab and Shift+Tab move
/// the focus through the input control and the buttons, Enter presses the focused button or else the default one,
/// Space presses the focused button, arrows move between buttons, Esc cancels when there is a Cancel button.
/// </summary>
public abstract class PromptWindow : OSWindow {
    protected string DefaultButton = string.Empty;

    /// <summary>Style class for the prompt's text: a small font, as BYOND's dialogs (DreamStylesheet)</summary>
    public const string StyleClassPromptText = "PromptText";

    /// <summary>Style class for the list of a prompt: rows 15 px high, as BYOND's (10 rows in view)</summary>
    public const string StyleClassPromptList = "PromptList";

    // Controls sit at fixed places, as in BYOND's dialog templates (measured from its screenshots)
    private readonly LayoutContainer _layout = new();
    protected readonly Label MessageLabel;
    private bool _promptFinished;
    protected bool Finished => _promptFinished;

    private readonly Action<DreamValueType, object?>? _closeAction;

    /// <summary>Set by <see cref="PromptTestHook"/>.</summary>
    public int TestId;

    private readonly string? _message;
    private readonly List<string> _buttonLabels = new();

    /// <summary>Controls that Tab moves through, in order: the input control, then the buttons</summary>
    private readonly List<Control> _tabStops = new();
    private Control? _inputFocus;

    protected PromptWindow(string? title, string? message, Action<DreamValueType, object?>? onClose) {
        _closeAction = onClose;
        _message = message;
        // BYOND: an older prompt with the keyboard keeps it, so this one opens behind it in keyboard terms.
        // "this.": the launcher build has it as an extension property (StockEngine/Windows.cs).
        this.ActivateOnShow = !OpenPrompts.Exists(p => p.HasKeyboard());
        OpenPrompts.Add(this);
        Closed += PromptWindow_Closed;
        PromptTestHook.Register(this);
        HookKeys();

        Title = title ?? string.Empty;

        MessageLabel = new Label { Text = message, StyleClasses = { StyleClassPromptText }, FontColorOverride = Color.Black };
        _layout.AddChild(MessageLabel);
        SizeToContent = WindowSizeToContent.WidthAndHeight;
        StartupLocation = WindowStartupLocation.CenterOwner;
        Closing += PromptWindow_Closing;
        WindowStyles = OSWindowStyles.NoTitleOptions;

        AddChild(_layout);
    }

    /// <summary>Windows' dialog grey</summary>
    public static readonly Color DialogFace = Color.FromHex("#F0F0F0");

    protected void CreateButton(string text, bool isDefault) {
        Button button = new Button {
            Text = text,
            CanKeyboardFocus = true,
            KeyboardFocusOnClick = false,
            StyleBoxOverride = ButtonLook
        };
        button.Label.StyleClasses.Add(StyleClassPromptText);
        button.Label.FontColorOverride = Color.Black;
        button.TextAlign = Label.AlignMode.Center;

        if (isDefault)
            DefaultButton = text;

        button.OnPressed += _ => ButtonClicked(text);
        _layout.AddChild(button);
        _buttonLabels.Add(text);
        Buttons.Add(button);
        _tabStops.Add(button);
    }

    #region Layout

    /// <summary>Puts a control of the prompt at a place in the window, in pixels</summary>
    protected void Place(Control control, float x, float y, float width, float height) {
        if (control.Parent == null)
            _layout.AddChild(control);
        LayoutContainer.SetPosition(control, new Vector2(x, y));
        control.SetSize = new Vector2(width, height);
    }

    /// <summary>Size of the window's inside, without its frame and title bar</summary>
    protected void SetClientSize(float width, float height) {
        _layout.SetSize = new Vector2(width, height);
    }

    /// <summary>The size a label's text needs</summary>
    protected static Vector2 TextSize(Label label) {
        label.Measure(new Vector2(float.PositiveInfinity, float.PositiveInfinity));
        return label.DesiredSize;
    }

    /// <summary>
    /// Breaks the message into lines no wider than maxWidth, at spaces, as BYOND's dialogs do; a word wider than
    /// that stays on its own line. The message label gets the lines. Returns the size of the wrapped text.
    /// </summary>
    protected Vector2 WrapMessage(float maxWidth) {
        var lines = new List<string>();
        foreach (var paragraph in (_message ?? string.Empty).Replace("\r", string.Empty).Split('\n')) {
            var line = string.Empty;
            foreach (var word in paragraph.Split(' ')) {
                var longer = line.Length == 0 ? word : line + " " + word;
                MessageLabel.Text = longer;
                if (line.Length > 0 && TextSize(MessageLabel).X > maxWidth) {
                    lines.Add(line);
                    line = word;
                } else {
                    line = longer;
                }
            }

            lines.Add(line);
        }

        MessageLabel.Text = string.Join("\n", lines);
        return TextSize(MessageLabel);
    }

    /// <summary>
    /// OK and Cancel as in BYOND's input dialog: 75x23 at x 56 and 187 in a 302 px wide inside, 89 and 253 in a
    /// 402 px one. A lone OK is in the middle of the two places (121).
    /// </summary>
    protected void PlaceDialogButtons(float clientWidth, float y) {
        var ok = MathF.Round(56 + (clientWidth - 302) * 0.33f);
        var cancel = MathF.Round(187 + (clientWidth - 302) * 0.66f);
        if (Buttons.Count == 1) {
            Place(Buttons[0], MathF.Floor((ok + cancel) / 2), y, ButtonWidth, ButtonHeight);
            return;
        }

        if (Buttons.Count == 3) {
            var gap = MathF.Floor((clientWidth - 3 * ButtonWidth) / 4);
            for (var i = 0; i < 3; i++)
                Place(Buttons[i], gap + i * (ButtonWidth + gap), y, ButtonWidth, ButtonHeight);
            return;
        }

        Place(Buttons[0], ok, y, ButtonWidth, ButtonHeight);
        Place(Buttons[1], cancel, y, ButtonWidth, ButtonHeight);
    }

    protected const float ButtonWidth = 75, ButtonHeight = 23;

    /// <summary>Width of a text in the font of BYOND dialogs, as a part of its width in the font used here</summary>
    protected const float FontRatio = 0.87f;

    #endregion

    protected readonly List<Button> Buttons = new();
    protected IReadOnlyList<string> ButtonLabels => _buttonLabels;

    /// <summary>The control that has the keyboard when the prompt opens; first in the Tab order</summary>
    protected void SetInputFocus(Control control) {
        if (_inputFocus != null)
            _tabStops.Remove(_inputFocus);
        _inputFocus = control;
        _tabStops.Insert(0, control);
    }

    protected override void Shown() {
        base.Shown();
        if (this.ActivateOnShow)
            TakeKeyboard();
    }

    #region Keyboard between prompts

    // Open prompts, oldest first
    private static readonly List<PromptWindow> OpenPrompts = new();

    // The control that had the keyboard last in this prompt
    private Control? _lastFocus;

    // The prompt had the keyboard when it closed: the next open prompt gets it (BYOND)
    private bool _handOff;

    // Its OS window was the active one when it closed. If not, another program is in front: do not raise a window.
    private bool _wasActive;

    private bool HasKeyboard() {
        for (var c = IoCManager.Resolve<IUserInterfaceManager>().KeyboardFocused; c != null; c = c.Parent) {
            if (c == this)
                return true;
        }

        return false;
    }

    /// <summary>Give the keyboard to the control that had it last here, else to the first in the Tab order</summary>
    private void TakeKeyboard() {
        if (_lastFocus != null && _lastFocus.IsInsideTree && _tabStops.Contains(_lastFocus)) {
            _lastFocus.GrabKeyboardFocus();
            UpdateDefaultLook();
        } else if (_tabStops.Count > 0) {
            FocusOn(_tabStops[0]);
        }
    }

    // The OS window of a prompt became active (click, or Activate): its control takes the keyboard back. The engine
    // restores only a control that had the keyboard in that window before.
    private static void OnWindowFocused(WindowFocusedEventArgs args) {
        if (!args.Focused)
            return;
        var prompt = OpenPrompts.Find(p => p.ClydeWindow == args.Window);
        if (prompt != null && !prompt.HasKeyboard())
            prompt.TakeKeyboard();
    }

    private static bool _closingAll;

    /// <summary>Close all prompts and send no answer: the server that asked is gone (MISC-16)</summary>
    public static void CloseAll() {
        _closingAll = true;
        try {
            foreach (var prompt in OpenPrompts.ToArray()) {
                prompt._promptFinished = true;
                prompt.Close();
            }
        } finally {
            _closingAll = false;
        }
    }

    private void PromptWindow_Closed() {
        OpenPrompts.Remove(this);
        // Listed while its window is open, answered or not: an answered prompt that stayed open was not seen
        PromptTestHook.Unregister(this);
        if (!_handOff || _closingAll || OpenPrompts.Count == 0)
            return;
        var next = OpenPrompts[0];
        if (_wasActive)
            next.Activate();
        next.TakeKeyboard();
    }

    #endregion

    /// <summary>Esc in the prompt. BYOND cancels when the prompt has a Cancel button, else does nothing.</summary>
    protected virtual void EscapePressed() { }

    /// <summary>The X of the window, before an answer. A Windows dialog takes it as Cancel; with no Cancel, nothing.</summary>
    protected virtual void CloseRequested() { }

    private void FocusOn(Control control) {
        control.GrabKeyboardFocus();
        // A Windows edit selects all its text when the focus moves into it (a LineEdit does so itself)
        if (control is TextEdit edit) {
            edit.CursorPosition = new TextEdit.CursorPos((int)Rope.CalcTotalLength(edit.TextRope), TextEdit.LineBreakBias.Bottom);
            edit.SelectionStart = new TextEdit.CursorPos(0, TextEdit.LineBreakBias.Top);
        }

        UpdateDefaultLook();
    }

    #region Keys

    private static bool _keysHooked;

    // Raw keys, before key bindings: Tab, Space and Page Up have no binding, and Enter and the arrows have several
    private static void HookKeys() {
        if (_keysHooked)
            return;
        _keysHooked = true;
        IoCManager.Resolve<IInputManager>().FirstChanceOnKeyEvent += OnKeyEvent;
        IoCManager.Resolve<IClyde>().OnWindowFocused += OnWindowFocused;
    }

    private static void OnKeyEvent(KeyEventArgs args, KeyEventType type) {
        if (type == KeyEventType.Up || args.Handled)
            return;
        var focused = IoCManager.Resolve<IUserInterfaceManager>().KeyboardFocused;
        for (var c = focused; c != null; c = c.Parent) {
            if (c is not PromptWindow prompt)
                continue;
            if (prompt.KeyDown(args.Key, args.Shift, args.Control, focused!))
                args.Handle();
            return;
        }
    }

    /// <summary>A key pressed while a control of this prompt has the keyboard; true when the prompt used it</summary>
    private bool KeyDown(Keyboard.Key key, bool shift, bool ctrl, Control focused) {
        var button = focused as Button;
        switch (key) {
            case Keyboard.Key.Tab:
                // Ctrl+Tab stays in a multi-line edit (Windows)
                if (ctrl && focused is TextEdit)
                    return false;
                MoveFocus(shift ? -1 : 1);
                return true;
            case Keyboard.Key.Escape:
                EscapePressed();
                return true;
            case Keyboard.Key.Return:
            case Keyboard.Key.NumpadEnter:
                if (button != null)
                    ButtonClicked(LabelOf(button));
                else if (focused is TextEdit)
                    return false; // a new line (BYOND)
                else
                    ButtonClicked(DefaultButton);
                return true;
            case Keyboard.Key.Space when button != null:
                ButtonClicked(LabelOf(button));
                return true;
            // The arrows stop at the first and the last button (BYOND)
            case Keyboard.Key.Left or Keyboard.Key.Up when button != null:
                FocusOn(Buttons[Math.Max(Buttons.IndexOf(button) - 1, 0)]);
                return true;
            case Keyboard.Key.Right or Keyboard.Key.Down when button != null:
                FocusOn(Buttons[Math.Min(Buttons.IndexOf(button) + 1, Buttons.Count - 1)]);
                return true;
        }

        if (focused is PromptItemList list)
            return list.MoveKey(key);
        return false;
    }

    private void MoveFocus(int step) {
        if (_tabStops.Count == 0)
            return;
        var at = _tabStops.FindIndex(c => c.HasKeyboardFocus());
        var next = at < 0 ? 0 : (at + step + _tabStops.Count) % _tabStops.Count;
        FocusOn(_tabStops[next]);
    }

    private string LabelOf(Button button) => _buttonLabels[Buttons.IndexOf(button)];

    #endregion

    #region Default button look

    // Windows draws the focused button as the default one; with the focus elsewhere, the default button
    private static readonly StyleBox DefaultLook = new StyleBoxFlat {
        BackgroundColor = Color.FromHex("#E1E1E1"), BorderThickness = new Thickness(2), BorderColor = Color.FromHex("#1E1E1E")
    };

    private static readonly StyleBox ButtonLook = new StyleBoxFlat {
        BackgroundColor = Color.FromHex("#E1E1E1"), BorderThickness = new Thickness(1), BorderColor = Color.FromHex("#A0A0A0")
    };

    private Button? _defaultLook;

    /// <summary>The button that looks like the default one now</summary>
    public string DefaultLookLabel => _defaultLook != null ? LabelOf(_defaultLook) : DefaultButton;

    private void UpdateDefaultLook() {
        var look = Buttons.Find(b => b.HasKeyboardFocus()) ??
                   (_buttonLabels.Contains(DefaultButton) ? Buttons[_buttonLabels.IndexOf(DefaultButton)] : null);
        if (look == _defaultLook)
            return;
        if (_defaultLook != null)
            _defaultLook.StyleBoxOverride = ButtonLook;
        _defaultLook = look;
        if (look != null)
            look.StyleBoxOverride = DefaultLook;
    }

    // The focus can also move by mouse
    protected override void FrameUpdate(FrameEventArgs args) {
        base.FrameUpdate(args);
        var focused = IoCManager.Resolve<IUserInterfaceManager>().KeyboardFocused;
        if (focused != null && HasKeyboard())
            _lastFocus = focused;
        UpdateDefaultLook();
    }

    #endregion

    /// <summary>"title:edit|list|button:Label default=Label" for the control with the keyboard, for the test hook</summary>
    public string TestFocusName(Control focused) {
        var name = focused switch {
            Button b when Buttons.Contains(b) => "button:" + LabelOf(b),
            LineEdit or TextEdit => "edit",
            ItemList => "list",
            _ => "other"
        };
        return $"{Title}:{name} default={DefaultLookLabel}";
    }

    public void TestDescribe(StringBuilder json) {
        json.Append("{\"id\":").Append(TestId);
        PromptTestHook.AppendString(json, "type", GetType().Name);
        PromptTestHook.AppendString(json, "title", Title);
        PromptTestHook.AppendString(json, "message", _message);
        PromptTestHook.AppendString(json, "default_button", DefaultButton);
        json.Append(",\"buttons\":[");
        for (var i = 0; i < _buttonLabels.Count; i++) {
            if (i > 0)
                json.Append(',');
            json.Append('"').Append(HttpUtility.JavaScriptStringEncode(_buttonLabels[i])).Append('"');
        }

        json.Append(']');
        TestDescribeLayout(json);
        TestDescribeInput(json);
        json.Append('}');
    }

    /// <summary>Client size, and the place of the input control and of each button in window pixels</summary>
    private void TestDescribeLayout(StringBuilder json) {
        json.Append(",\"client\":[").Append(PixelWidth).Append(',').Append(PixelHeight).Append("],\"controls\":[");
        for (var i = 0; i < _tabStops.Count; i++) {
            var c = _tabStops[i];
            if (i > 0)
                json.Append(',');
            var kind = c is Button ? "Button" : c is ItemList ? "ListBox" : "Edit";
            var text = c is Button b ? LabelOf(b) : string.Empty;
            var pos = c.GlobalPixelPosition;
            json.Append("[\"").Append(kind).Append("\",\"").Append(HttpUtility.JavaScriptStringEncode(text)).Append("\",")
                .Append(pos.X).Append(',').Append(pos.Y).Append(',').Append(c.PixelWidth).Append(',').Append(c.PixelHeight).Append(']');
        }

        // The message: its place and size, and the size its (wrapped) text needs
        var mpos = MessageLabel.GlobalPixelPosition;
        var placed = MessageLabel.SetSize;
        MessageLabel.SetSize = new Vector2(float.NaN, float.NaN);
        var need = (Vector2i)(TextSize(MessageLabel) * MessageLabel.UIScale);
        MessageLabel.SetSize = placed;
        json.Append(",[\"Static\",\"").Append(HttpUtility.JavaScriptStringEncode(MessageLabel.Text ?? string.Empty)).Append("\",")
            .Append(mpos.X).Append(',').Append(mpos.Y).Append(',').Append(MessageLabel.PixelWidth).Append(',')
            .Append(MessageLabel.PixelHeight).Append(',').Append(need.X).Append(',').Append(need.Y).Append(']');
        json.Append(']');
    }

    protected virtual void TestDescribeInput(StringBuilder json) { }

    protected virtual string TestSetInput(string action, string argument) => $"{action} not supported by {GetType().Name}";

    public string TestAnswer(string action, string argument) {
        switch (action) {
            case "press":
                if (!_buttonLabels.Contains(argument))
                    return $"no button '{argument}'";
                ButtonClicked(argument);
                return "pressed";
            case "submit":
                ButtonClicked(DefaultButton);
                return "submitted";
            case "close":
                // As the X of the window: the OS asks to close it
                Close();
                return "close sent";
            case "resize": {
                // "WxH" in pixels: the OS window takes that size, as when the user drags its edge
                var wh = argument.Split('x');
                if (ClydeWindow == null || wh.Length != 2 || !int.TryParse(wh[0], out var w) || !int.TryParse(wh[1], out var h))
                    return "bad size";
                ClydeWindow.Size = new Vector2i(w, h);
                return "resized";
            }
            default:
                return TestSetInput(action, argument);
        }
    }

    protected virtual void ButtonClicked(string button) {
        Close();
    }

    protected void FinishPrompt(DreamValueType responseType, object? value) {
        if (_promptFinished) return;
        _promptFinished = true;

        _closeAction?.Invoke(responseType, value);
    }

    private void PromptWindow_Closing(CancelEventArgs e) {
        // The X of the window (or a Close() before an answer): the prompt may answer now
        if (!_promptFinished)
            CloseRequested();

        // Don't allow closing if there hasn't been a response to the prompt
        if (!_promptFinished) {
            e.Cancel = true;
        } else {
            Owner = null;
            _handOff = HasKeyboard();
            _wasActive = ClydeWindow?.IsFocused ?? false;
        }
    }
}
