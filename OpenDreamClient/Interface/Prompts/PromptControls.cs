using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Timing;

namespace OpenDreamClient.Interface.Prompts;

/// <summary>Test hook: typed text as the window gives it (TextEntered is not public)</summary>
internal interface ITestTextTarget {
    void TestText(string text);
}

/// <summary>A LineEdit that takes typed text from the test hook</summary>
internal sealed class PromptLineEdit : LineEdit, ITestTextTarget {
    public void TestText(string text) => TextEntered(new GUITextEnteredEventArgs(this, new TextEnteredEventArgs(text)));
}

/// <summary>
/// The list of an input() in list. As a Windows list box: Up, Down, Home, End, Page Up and Page Down move the
/// selection (<see cref="MoveKey"/>, from the prompt), typed letters select the first item that starts with them
/// (letters typed close together add up).
/// </summary>
internal sealed class PromptItemList : ItemList, ITestTextTarget {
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
        if (Count == 0)
            return;
        index = Math.Clamp(index, 0, Count - 1);
        ClearSelected();
        this[index].Selected = true;
        EnsureCurrentIsVisible();
    }

    /// <summary>Items that fit in the list at once, less one: how far Page Up and Page Down go (Windows)</summary>
    private int PageStep {
        get {
            var region = Count > 0 ? this[0].Region : null;
            if (region is not { } r || r.Height <= 0)
                return 1;
            return Math.Max(1, (int)(PixelHeight / r.Height) - 1);
        }
    }

    /// <summary>A movement key; true when it was one</summary>
    public bool MoveKey(Keyboard.Key key) {
        var at = SelectedIndex;
        switch (key) {
            case Keyboard.Key.Up: Select(at - 1); return true;
            case Keyboard.Key.Down: Select(at + 1); return true;
            case Keyboard.Key.Home: Select(0); return true;
            case Keyboard.Key.End: Select(Count - 1); return true;
            case Keyboard.Key.PageUp: Select(at - PageStep); return true;
            case Keyboard.Key.PageDown: Select(at + PageStep); return true;
            default: return false;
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
