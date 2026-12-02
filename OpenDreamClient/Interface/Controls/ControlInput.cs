using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using OpenDreamShared.Dream;
using OpenDreamShared.Interface.Descriptors;
using OpenDreamShared.Interface.DMF;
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

    protected override Control CreateUIElement() {
        _textBox = new CompletionLineEdit { TextInterceptor = InterceptTextEntry };
        _textBox.OnTextEntered += TextBox_OnSubmit;
        _textBox.OnTabComplete += _ => {
            if (TakesVerbs)
                Complete(false);
        };

        return _textBox;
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
        _textBox.Text = text;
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
    /// gets no space. With no match nothing changes, and the space is not typed. No list opens.
    /// </summary>
    /// <returns>False when the space must go into the text as it is</returns>
    private bool Complete(bool space) {
        var text = _textBox.Text;
        if (text.Length == 0 || _textBox.CursorPosition != text.Length || Verbs is not { } verbSystem)
            return !space;

        if (Scan(text) is not { } end) {
            var names = new List<string>();
            var verbs = new List<VerbSystem.VerbInfo>();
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
                    verbs.Add(default);
                }
            }

            if (PickMatch(names, text) is { } at)
                SetText(names[at] + " " + (names[at].StartsWith('.') ? string.Empty : OpenQuote(verbs[at], 0)));
            else if (names.Count > 0)
                SetText(LongestCommonPrefix(names));
            return true;
        }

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

        if (PickMatch(atoms, word) is { } atom)
            SetText(text[..end.WordStart] + atoms[atom] + " " + OpenQuote(typedVerb, end.Argument + 1));
        else if (atoms.Count > 0)
            SetText(text[..end.WordStart] + LongestCommonPrefix(atoms));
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
        if (InputDescriptor.NoCommand.Value)
            return;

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
