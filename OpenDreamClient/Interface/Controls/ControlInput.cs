using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using OpenDreamShared.Dream;
using OpenDreamShared.Interface.Descriptors;
using OpenDreamShared.Interface.DMF;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.IoC;
using Robust.Shared.Maths;
using static Robust.Client.UserInterface.StylesheetHelpers;

namespace OpenDreamClient.Interface.Controls;

internal sealed class ControlInput(ControlDescriptor controlDescriptor, ControlWindow window) : InterfaceControl(controlDescriptor, window) {
    private LineEdit _textBox = default!;
    private Color? _appliedTextColor;

    private IEntitySystemManager? _entitySystems;

    private ControlDescriptorInput InputDescriptor => (ControlDescriptorInput)ControlDescriptor;

    /// <summary>Client commands that start with a dot (DreamInterfaceManager.RunCommand)</summary>
    private static readonly string[] DotCommands = { ".quit", ".screenshot", ".configure", ".winset", ".output", ".sound" };

    // The list of completions that opens when Space or Tab finds more than one match
    private Popup? _listPopup;
    private ItemList? _list;
    /// <summary>All names that matched when the list opened; the list shows those that start with the typed word</summary>
    private List<string>? _listAll;
    private List<VerbSystem.VerbInfo?>? _listVerbs;
    private List<int> _listShown = new();
    /// <summary>The text in front of the completed word, and the verb and argument index whose quote comes after it</summary>
    private string _listHead = string.Empty;
    private VerbSystem.VerbInfo? _listQuoteVerb;
    private int _listQuoteArgument;
    private int _listHilite = -1;
    private bool _listUpdating;

    private const int ListMaxRows = 8;
    private const float ListRowHeight = 27;

    /// <summary>The command bar whose completion list is open (probe)</summary>
    internal static ControlInput? OpenList;

    protected override Control CreateUIElement() {
        _textBox = new CompletionLineEdit { TextInterceptor = InterceptTextEntry, KeyInterceptor = InterceptKey };
        _textBox.OnTextEntered += TextBox_OnSubmit;
        _textBox.OnTabComplete += _ => {
            if (!TakesVerbs)
                return;
            if (ListOpen && _listHilite >= 0)
                PickFromList(_listHilite);
            else
                Complete(false);
        };
        _textBox.OnTextChanged += _ => NarrowList();

        return _textBox;
    }

    private bool ListOpen => _listPopup is { Visible: true } && _listAll != null;

    /// <summary>Probe: the names in the open list and the highlighted index, or null when no list is open</summary>
    internal (List<string> Items, int Hilite, List<float> RowsY)? TestList() {
        if (!ListOpen)
            return null;
        var items = new List<string>();
        foreach (var i in _listShown)
            items.Add(_listAll![i]);
        // The middle of each row in pixels from the list's top (for a click)
        var rows = new List<float>();
        for (var i = 0; i < _list!.Count; i++)
            rows.Add(_list[i].Region is { } r ? (r.Top + r.Bottom) / 2 : -1);
        return (items, _listHilite, rows);
    }

    /// <summary>Probe "mouseat completion": the open list</summary>
    internal Control? TestListControl => ListOpen ? _list : null;

    /// <summary>Up, Down and Enter while the list is open. True when the key was used.</summary>
    private bool InterceptKey(GUIBoundKeyEventArgs args) {
        // A macro on Tab runs also while the bar has the keyboard, in place of completion: TGMC's Tab macro gives the
        // keyboard back to the map ("input.focus=true?map.focus=true:input.focus=true").
        if (args.Function == EngineKeyFunctions.TextTabComplete && RunTabMacro())
            return true;

        if (!ListOpen || _listShown.Count == 0) {
            if (args.Function == EngineKeyFunctions.TextHistoryPrev)
                return WalkHistory(-1);
            if (args.Function == EngineKeyFunctions.TextHistoryNext)
                return WalkHistory(1);
            return false;
        }

        // Esc closes the list; the bar keeps the keyboard
        if (args.Function == EngineKeyFunctions.TextReleaseFocus) {
            CloseList();
            return true;
        }

        if (args.Function == EngineKeyFunctions.TextHistoryPrev) {
            HiliteList(_listHilite <= 0 ? _listShown.Count - 1 : _listHilite - 1);
            return true;
        }

        if (args.Function == EngineKeyFunctions.TextHistoryNext) {
            HiliteList((_listHilite + 1) % _listShown.Count);
            return true;
        }

        if (args.Function == EngineKeyFunctions.TextSubmit && _listHilite >= 0) {
            PickFromList(_listHilite);
            return true;
        }

        return false;
    }

    private bool RunTabMacro() {
        if (InterfaceManager is not DreamInterfaceManager manager)
            return false;

        var input = IoCManager.Resolve<IInputManager>();
        bool ctrl = input.IsKeyDown(Keyboard.Key.Control), shift = input.IsKeyDown(Keyboard.Key.Shift),
            alt = input.IsKeyDown(Keyboard.Key.Alt);
        foreach (var macroSet in manager.MacroSets.Values) {
            if (macroSet.IsActive && macroSet.TryRunMacroOn(Keyboard.Key.Tab, ctrl, shift, alt))
                return true;
        }

        return false;
    }

    // The lines entered in the bar, oldest first (T45). _historyAt == _history.Count: the line being typed.
    private readonly List<string> _history = new();
    private int _historyAt;
    private string _historyTyped = string.Empty;
    private const int HistoryMax = 100;

    private void AddToHistory(string line) {
        if (string.IsNullOrWhiteSpace(line))
            return;
        if (_history.Count == 0 || _history[^1] != line)
            _history.Add(line);
        if (_history.Count > HistoryMax)
            _history.RemoveAt(0);
        _historyAt = _history.Count;
    }

    /// <summary>Up (-1) shows the line entered before, Down (+1) the next, then the line being typed (BYOND)</summary>
    private bool WalkHistory(int step) {
        var to = _historyAt + step;
        if (to < 0 || to > _history.Count)
            return true;
        if (_historyAt == _history.Count)
            _historyTyped = _textBox.Text;
        _historyAt = to;
        SetText(to == _history.Count ? _historyTyped : _history[to]);
        return true;
    }

    /// <summary>
    /// Opens the list of the names that the word at the end of the text can grow to (BYOND shows such a list when
    /// Space or Tab finds more than one). No entry is highlighted at first: Space and Tab keep their meaning until
    /// Up or Down highlights one.
    /// </summary>
    private void OpenCompletionList(string head, List<string> names, List<VerbSystem.VerbInfo?> verbs,
        VerbSystem.VerbInfo? quoteVerb, int quoteArgument) {
        // In name order
        var order = new List<int>();
        for (var i = 0; i < names.Count; i++)
            order.Add(i);
        order.Sort((a, b) => string.Compare(names[a], names[b], StringComparison.OrdinalIgnoreCase));
        _listHead = head;
        _listAll = order.ConvertAll(i => names[i]);
        _listVerbs = order.ConvertAll(i => i < verbs.Count ? verbs[i] : null);
        _listQuoteVerb = quoteVerb;
        _listQuoteArgument = quoteArgument;
        _listHilite = -1;

        if (_listPopup == null) {
            _list = new ItemList();
            _list.OnItemSelected += e => {
                if (!_listUpdating)
                    PickFromList(e.ItemIndex);
            };
            // A click on the highlighted entry deselects it. A click on another entry also deselects the highlighted
            // one first: pick only when after the click no entry is selected.
            _list.OnItemDeselected += e => {
                if (_listUpdating)
                    return;
                var index = e.ItemIndex;
                IoCManager.Resolve<IUserInterfaceManager>().DeferAction(() => {
                    if (ListOpen && _list!.GetSelected().FirstOrDefault() == null)
                        PickFromList(index);
                });
            };
            _listPopup = new Popup();
            _listPopup.AddChild(_list);
            _listPopup.OnPopupHide += () => {
                // Open() on an open popup hides it first
                if (_listUpdating)
                    return;
                _listAll = null;
                _listHilite = -1;
                if (OpenList == this)
                    OpenList = null;
            };
        }

        if (_listPopup.Parent == null)
            IoCManager.Resolve<IUserInterfaceManager>().ModalRoot.AddChild(_listPopup);

        NarrowList();
    }

    /// <summary>Shows the names that start with the typed word; closes the list when none does</summary>
    private void NarrowList() {
        if (_listUpdating || _listAll == null || _list == null || _listPopup == null)
            return;

        var text = _textBox.Text;
        if (!text.StartsWith(_listHead, StringComparison.Ordinal) || text.IndexOf(' ', _listHead.Length) >= 0) {
            CloseList();
            return;
        }

        var word = text[_listHead.Length..];
        var hilited = _listHilite >= 0 && _listHilite < _listShown.Count ? _listShown[_listHilite] : -1;
        _listShown.Clear();
        for (var i = 0; i < _listAll.Count; i++) {
            if (_listAll[i].StartsWith(word, StringComparison.OrdinalIgnoreCase))
                _listShown.Add(i);
        }

        if (_listShown.Count == 0) {
            CloseList();
            return;
        }

        _listUpdating = true;
        _list.Clear();
        foreach (var i in _listShown)
            _list.AddItem(_listAll[i]);
        _listUpdating = false;
        HiliteList(_listShown.IndexOf(hilited));

        var ui = IoCManager.Resolve<IUserInterfaceManager>();
        var scale = ui.ModalRoot.UIScale;
        var barTopLeft = _textBox.GlobalPixelPosition / scale;
        var barSize = _textBox.PixelSize / scale;
        var screen = ui.ModalRoot.PixelSize / scale;
        var width = Math.Max(barSize.X, 250);
        // Above the bar when there is more room there (the bar is at the bottom of most skins)
        var above = barTopLeft.Y >= screen.Y - (barTopLeft.Y + barSize.Y);
        var room = Math.Max(above ? barTopLeft.Y : screen.Y - (barTopLeft.Y + barSize.Y), ListRowHeight + 4);
        var height = Math.Min(Math.Min(_listShown.Count, ListMaxRows) * ListRowHeight + 4, room);
        var y = above ? barTopLeft.Y - height : barTopLeft.Y + barSize.Y;
        var x = Math.Clamp(barTopLeft.X, 0, Math.Max(0, screen.X - width));
        _listUpdating = true;
        _listPopup.Open(UIBox2.FromDimensions(new Vector2(x, y), new Vector2(width, height)));
        _listUpdating = false;
        OpenList = this;
        _textBox.GrabKeyboardFocus();
    }

    private void HiliteList(int index) {
        if (_list == null)
            return;
        _listHilite = index;
        _listUpdating = true;
        _list.ClearSelected();
        if (index >= 0) {
            _list[index].Selected = true;
            _list.EnsureCurrentIsVisible();
        }

        _listUpdating = false;
    }

    private void PickFromList(int shownIndex) {
        if (_listAll == null || shownIndex < 0 || shownIndex >= _listShown.Count)
            return;
        var at = _listShown[shownIndex];
        var name = _listAll[at];
        var quote = _listQuoteVerb == null
            ? (name.StartsWith('.') ? string.Empty : OpenQuote(_listVerbs![at], 0))
            : OpenQuote(_listQuoteVerb, _listQuoteArgument);
        var head = _listHead;
        CloseList();
        SetText(head + name + " " + quote);
        _textBox.GrabKeyboardFocus();
    }

    private void CloseList() {
        _listAll = null;
        _listHilite = -1;
        if (_listPopup is { Visible: true })
            _listPopup.Close();
        if (OpenList == this)
            OpenList = null;
    }

    /// <summary>The bar's text is a verb with its arguments (no fixed command in front of it)</summary>
    private bool TakesVerbs {
        get {
            var command = InputDescriptor.Command.Value;
            return string.IsNullOrEmpty(command) || command.StartsWith('!');
        }
    }

    /// <summary>A typed character; true when it must not go into the text as it is</summary>
    private bool InterceptTextEntry(string text) {
        if (!TakesVerbs || _textBox.CursorPosition != _textBox.Text.Length)
            return false;
        if (text == " ")
            return Complete(true);
        if (text == "\"" && Scan(_textBox.Text) is { InString: true, LastTextArgument: true }) {
            // BYOND: a quote typed in the text of the last argument is a part of the text
            SetText(_textBox.Text + "\\\"");
            return true;
        }

        return false;
    }

    private void SetText(string text) {
        _listUpdating = true;
        _textBox.Text = text;
        _listUpdating = false;
        _textBox.CursorPosition = text.Length;
    }

    /// <summary>Where the end of the bar's text is: in which argument of which verb</summary>
    private struct TextEnd {
        public VerbSystem.VerbInfo? Verb;
        /// <summary>Index of the argument at the end of the text</summary>
        public int Argument;
        /// <summary>Where that argument starts in the text</summary>
        public int WordStart;
        /// <summary>The argument has no characters yet</summary>
        public bool Empty;
        /// <summary>The end of the text is in a quoted string that is still open</summary>
        public bool InString;
        public bool LastTextArgument;
    }

    private ClientVerbSystem? Verbs {
        get {
            _entitySystems ??= IoCManager.Resolve<IEntitySystemManager>();
            return _entitySystems.TryGetEntitySystem<ClientVerbSystem>(out var verbSystem) ? verbSystem : null;
        }
    }

    /// <summary>Null when the text has no space yet (the verb name is not complete)</summary>
    private TextEnd? Scan(string text) {
        var firstSpace = text.IndexOf(' ');
        if (firstSpace < 0)
            return null;

        var end = new TextEnd { WordStart = firstSpace + 1, Empty = true };
        end.Verb = Verbs?.FindVerbWithCommandName(text[..firstSpace].ToLowerInvariant(), true)?.VerbInfo;
        for (var i = firstSpace + 1; i < text.Length; i++) {
            var c = text[i];
            if (end.InString) {
                if (c == '\\')
                    i++;
                else if (c == '"')
                    end.InString = false;
            } else if (c == '"') {
                end.InString = true;
                end.Empty = false;
            } else if (c == ' ') {
                if (!end.Empty)
                    end.Argument++;
                end.Empty = true;
                end.WordStart = i + 1;
            } else {
                end.Empty = false;
            }
        }

        if (end.Verb is { } verb)
            end.LastTextArgument = end.Argument == verb.Arguments.Length - 1 && IsText(verb.Arguments[end.Argument].Types);
        return end;
    }

    private static bool IsText(DreamValueType types) => types is DreamValueType.Text or DreamValueType.Message;

    /// <summary>A quote, when the argument at this index is a text: BYOND opens the string by itself</summary>
    private static string OpenQuote(VerbSystem.VerbInfo? verb, int argument) {
        return verb is { } v && argument < v.Arguments.Length && IsText(v.Arguments[argument].Types) ? "\"" : string.Empty;
    }

    /// <summary>
    /// Space or Tab at the end of the text, as in BYOND's command bar. The word at the end grows to the verb (or the
    /// atom in view, for a mob or obj argument) that starts with it, shown with the case of its name and a hyphen for
    /// each space, and gets a space after it. With more than one match it grows to what they all start with, and
    /// gets no space, and the list of the matches opens. With no match nothing changes, and the space is not typed.
    /// </summary>
    /// <returns>False when the space must go into the text as it is</returns>
    private bool Complete(bool space) {
        var text = _textBox.Text;
        if (text.Length == 0 || _textBox.CursorPosition != text.Length || Verbs is not { } verbSystem)
            return !space;

        if (Scan(text) is not { } end) {
            var names = new List<string>();
            var verbs = new List<VerbSystem.VerbInfo?>();
            foreach (var verb in verbSystem.GetExecutableVerbs(text.StartsWith('.'))) {
                var name = verb.VerbInfo.Name.Replace(' ', '-');
                if (!name.StartsWith(text, StringComparison.OrdinalIgnoreCase) || names.Contains(name))
                    continue;
                names.Add(name);
                verbs.Add(verb.VerbInfo);
            }

            foreach (var name in DotCommands) {
                if (name.StartsWith(text, StringComparison.OrdinalIgnoreCase) && !names.Contains(name)) {
                    names.Add(name);
                    verbs.Add(null);
                }
            }

            CloseList();
            if (PickMatch(names, text) is { } at) {
                SetText(names[at] + " " + (names[at].StartsWith('.') ? string.Empty : OpenQuote(verbs[at], 0)));
            } else if (names.Count > 0) {
                SetText(LongestCommonPrefix(names));
                OpenCompletionList(string.Empty, names, verbs, null, 0);
            }

            return true;
        }

        CloseList();
        if (end.InString || end.Empty || end.Verb is not { } typedVerb)
            return !space;

        var types = end.Argument < typedVerb.Arguments.Length ? typedVerb.Arguments[end.Argument].Types : DreamValueType.Anything;
        if ((types & (DreamValueType.Mob | DreamValueType.Obj)) == 0) {
            if (space)
                SetText(text + " " + OpenQuote(typedVerb, end.Argument + 1));
            return true;
        }

        var word = text[end.WordStart..];
        var atoms = new List<string>();
        foreach (var (_, name) in verbSystem.AtomArguments(types)) {
            if (name.StartsWith(word, StringComparison.OrdinalIgnoreCase) && !atoms.Contains(name))
                atoms.Add(name);
        }

        if (PickMatch(atoms, word) is { } atom) {
            SetText(text[..end.WordStart] + atoms[atom] + " " + OpenQuote(typedVerb, end.Argument + 1));
        } else if (atoms.Count > 0) {
            SetText(text[..end.WordStart] + LongestCommonPrefix(atoms));
            OpenCompletionList(text[..end.WordStart], atoms, new List<VerbSystem.VerbInfo?>(), typedVerb, end.Argument + 1);
        }

        return true;
    }

    /// <summary>The name that the typed word is: the same name (any case), or the only one that starts with it</summary>
    private static int? PickMatch(List<string> names, string typed) {
        for (var i = 0; i < names.Count; i++) {
            if (names[i].Equals(typed, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return names.Count == 1 ? 0 : null;
    }

    private static string LongestCommonPrefix(List<string> values) {
        var prefix = values[0];

        foreach (var value in values) {
            var length = Math.Min(prefix.Length, value.Length);
            var i = 0;
            while (i < length && char.ToLowerInvariant(prefix[i]) == char.ToLowerInvariant(value[i]))
                i++;

            prefix = prefix[..i];
        }

        return prefix;
    }

    private void TextBox_OnSubmit(LineEdit.LineEditEventArgs lineEditEventArgs) {
        CloseList();
        if (InputDescriptor.NoCommand.Value)
            return;

        AddToHistory(lineEditEventArgs.Text);
        var command = InputDescriptor.Command.Value;
        if (string.IsNullOrEmpty(command)) {
            // A line that does not run stays in the bar (BYOND)
            if (InterfaceManager.RunTypedCommand(lineEditEventArgs.Text))
                ResetText();
            return;
        }

        ResetText();
        if (command.StartsWith('!')) {
            InterfaceManager.RunCommand(lineEditEventArgs.Text);
        } else {
            InterfaceManager.RunCommand(command + lineEditEventArgs.Text);
        }
    }

    protected override void UpdateElementDescriptor() {
        base.UpdateElementDescriptor();

        UpdateTextColor();
        ResetText();
    }

    /// <summary>
    /// Applies the DMF text-color to the LineEdit.
    ///
    /// LineEdit resolves its colour from the "font-color" style property with no
    /// per-instance override, so a skin that darkens the input bar was getting
    /// DreamStylesheet's black-on-black. Robust does allow a per-subtree stylesheet,
    /// so we append one higher-priority LineEdit rule to the base sheet.
    /// </summary>
    private void UpdateTextColor() {
        var textColor = ControlDescriptor.TextColor.Value;
        Color? wanted = textColor != Color.Transparent ? textColor : null;
        if (wanted == _appliedTextColor)
            return;

        _appliedTextColor = wanted;
        if (wanted == null) {
            _textBox.Stylesheet = null;
            return;
        }

        var baseSheet = IoCManager.Resolve<IUserInterfaceManager>().Stylesheet;
        var rules = new List<StyleRule>(baseSheet?.Rules ?? []) {
            // Appended last: later rules win at equal specificity.
            Element<LineEdit>()
                .Prop("font-color", wanted.Value)
                .Prop("cursor-color", wanted.Value),
        };

        _textBox.Stylesheet = new Stylesheet(rules);
    }

    public override bool TryGetProperty(string property, [NotNullWhen(true)] out IDMFProperty? value) {
        switch (property) {
            case "text":
                value = new DMFPropertyString(_textBox.Text);
                return true;
            // Read from the control, not the descriptor. TGMC toggles the verb bar with
            // winset "input.focus=true ? map.focus=true : input.focus=true", which needs
            // this to say whether the box actually has focus right now.
            case "focus":
                value = new DMFPropertyBool(_textBox.HasKeyboardFocus());
                return true;
            default:
                return base.TryGetProperty(property, out value);
        }
    }

    public override void Focus() => _textBox.GrabKeyboardFocus();

    public override void SetProperty(string property, string value, bool manualWinset = false) {
        switch (property) {
            case "focus":
                var focusValue = new DMFPropertyBool(value);
                if (focusValue.Value)
                    _textBox.GrabKeyboardFocus();
                break;
            case "text":
                // Setting Text raises no change event: close the list here
                CloseList();
                _historyAt = _history.Count;
                _textBox.Text = value;
                break;
            default:
                base.SetProperty(property, value, manualWinset);
                break;
        }
    }

    /// <summary>
    /// A LineEdit that lets its owner take typed characters before the text field does.
    /// </summary>
    private sealed class CompletionLineEdit : LineEdit, Prompts.ITestTextTarget {
        public Func<string, bool>? TextInterceptor;
        public Func<GUIBoundKeyEventArgs, bool>? KeyInterceptor;

        protected override void KeyBindDown(GUIBoundKeyEventArgs args) {
            if (KeyInterceptor?.Invoke(args) == true) {
                args.Handle();
                return;
            }

            base.KeyBindDown(args);
        }

        /// <summary>Probe "keys": a typed character, as TextEntered takes it</summary>
        public void TestText(string text) {
            if (TextInterceptor?.Invoke(text) == true)
                return;

            InsertAtCursor(text);
        }

        protected override void TextEntered(GUITextEnteredEventArgs args) {
            if (TextInterceptor?.Invoke(args.Text) == true)
                return;

            base.TextEntered(args);
        }
    }

    private void ResetText() {
        var command = InputDescriptor.Command.Value;

        if (command.StartsWith('!')) {
            _textBox.Text = command[1..];
        } else {
            _textBox.Clear();
        }
    }
}
