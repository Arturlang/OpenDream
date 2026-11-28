using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Timing;

namespace OpenDreamClient.Interface.Prompts;

/// <summary>Test hook: typed text as the window gives it (TextEntered is not public)</summary>
internal interface ITestTextTarget {
    void TestText(string text);
}

/// <summary>A LineEdit where Esc goes to the prompt; a plain LineEdit only lets go of the keyboard.</summary>
internal sealed class PromptLineEdit : LineEdit, ITestTextTarget {
    public Action? Escape;

    public void TestText(string text) => TextEntered(new GUITextEnteredEventArgs(this, new TextEnteredEventArgs(text)));

    protected override void KeyBindDown(GUIBoundKeyEventArgs args) {
        if (HasKeyboardFocus() && PromptWindow.IsEscape(args)) {
            args.Handle();
            Escape?.Invoke();
            return;
        }

        base.KeyBindDown(args);
    }
}

/// <summary>
/// The list of an input() in list. As BYOND: Up and Down move the selection, typed letters select the first item
/// that starts with them (letters typed close together add up), Enter submits, Esc goes to the prompt.
/// </summary>
internal sealed class PromptItemList : ItemList, ITestTextTarget {
    public Action? Submit, Escape;

    public void TestText(string text) => TextEntered(new GUITextEnteredEventArgs(this, new TextEnteredEventArgs(text)));

    private static readonly TimeSpan TypeAheadReset = TimeSpan.FromSeconds(1);
    private string _typed = string.Empty;
    private TimeSpan _lastTyped;

    public PromptItemList() {
        CanKeyboardFocus = true;
        KeyboardFocusOnClick = true;
    }

    public int SelectedIndex {
        get {
            for (var i = 0; i < Count; i++) {
                if (this[i].Selected)
                    return i;
            }

            return -1;
        }
    }

    public void Select(int index) {
        if (index < 0 || index >= Count)
            return;
        ClearSelected();
        this[index].Selected = true;
        EnsureCurrentIsVisible();
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args) {
        base.KeyBindDown(args);
        if (args.Handled || !HasKeyboardFocus())
            return;

        if (PromptWindow.IsEscape(args)) {
            args.Handle();
            Escape?.Invoke();
        } else if (args.Function == EngineKeyFunctions.TextSubmit) {
            args.Handle();
            Submit?.Invoke();
        } else if (args.Function == EngineKeyFunctions.TextHistoryNext || args.Function == EngineKeyFunctions.TextCompleteNext) {
            // Down and Up have more than one function; the one with the higher priority arrives
            args.Handle();
            Select(Math.Min(SelectedIndex + 1, Count - 1));
        } else if (args.Function == EngineKeyFunctions.TextHistoryPrev || args.Function == EngineKeyFunctions.TextCompletePrev) {
            args.Handle();
            Select(Math.Max(SelectedIndex - 1, 0));
        }
    }

    // Typed letters arrive only while the window takes text input, as for a LineEdit
    protected override void KeyboardFocusEntered() {
        base.KeyboardFocusEntered();
        Root?.Window?.TextInputStart();
    }

    protected override void KeyboardFocusExited() {
        base.KeyboardFocusExited();
        Root?.Window?.TextInputStop();
    }

    protected override void TextEntered(GUITextEnteredEventArgs args) {
        base.TextEntered(args);
        var now = IoCManager.Resolve<IGameTiming>().RealTime;
        _typed = now - _lastTyped > TypeAheadReset ? args.Text : _typed + args.Text;
        _lastTyped = now;

        if (!SelectStartingWith(_typed)) {
            _typed = args.Text;
            SelectStartingWith(_typed);
        }
    }

    private bool SelectStartingWith(string prefix) {
        for (var i = 0; i < Count; i++) {
            if (this[i].Text?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true) {
                Select(i);
                return true;
            }
        }

        return false;
    }
}

/// <summary>Takes the keyboard in an alert(): Enter presses the marked button, Left and Right move the mark.</summary>
internal sealed class PromptButtonKeys : Control {
    public Action<GUIBoundKeyEventArgs>? Key;

    public PromptButtonKeys() {
        CanKeyboardFocus = true;
        // Input skips a control whose filter is Ignore (the default), keys too
        MouseFilter = MouseFilterMode.Pass;
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args) {
        base.KeyBindDown(args);
        if (!args.Handled && HasKeyboardFocus())
            Key?.Invoke(args);
    }
}
