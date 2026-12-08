using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Map;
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
/// selection (<see cref="MoveKey"/>, from the prompt), a typed letter selects the next item after the selected
/// one that starts with it (round to the top; letters do not add up).
/// </summary>
internal sealed class PromptItemList : ItemList, ITestTextTarget {
    public void TestText(string text) => TextEntered(new GUITextEnteredEventArgs(this, new TextEnteredEventArgs(text)));

    public PromptItemList() {
        CanKeyboardFocus = true;
        KeyboardFocusOnClick = true;
        // Rows 15 px apart, as BYOND's list (the font is 16 px high)
        ItemSeparation = -1;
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
            if (region is not { } r || r.Height + ItemSeparation <= 0)
                return 1;
            return Math.Max(1, (int)(PixelHeight / (r.Height + ItemSeparation)) - 1);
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

    /// <summary>A double click on an item: the prompt takes it, as OK (BYOND)</summary>
    public event Action? ItemActivated;

    private int _lastClickIndex = -1;
    private TimeSpan _lastClickTime;

    // Windows' default double click time (GetDoubleClickTime)
    private static readonly TimeSpan DoubleClickTime = TimeSpan.FromMilliseconds(500);

    // Windows list box: a click selects the item (a second click does not take the selection away), and a
    // second click on the same item within the double click time is a double click
    protected override void KeyBindDown(GUIBoundKeyEventArgs args) {
        if (args.Function != EngineKeyFunctions.UIClick) {
            base.KeyBindDown(args);
            return;
        }

        var index = -1;
        for (var i = 0; i < Count; i++) {
            if (this[i].Region is { } region && region.Contains(args.RelativePixelPosition)) {
                index = i;
                break;
            }
        }

        base.KeyBindDown(args);
        if (index < 0)
            return;

        ClearSelected();
        this[index].Selected = true;
        var now = IoCManager.Resolve<IGameTiming>().RealTime;
        var isDouble = index == _lastClickIndex && now - _lastClickTime <= DoubleClickTime;
        _lastClickIndex = isDouble ? -1 : index;
        _lastClickTime = now;
        if (isDouble)
            ItemActivated?.Invoke();
    }

    /// <summary>Test hook: two clicks on an item, at the middle of its row, as the mouse sends them</summary>
    public string TestDoubleClick(int index) {
        if (this[index].Region is not { } region)
            return "item not drawn";
        var at = region.Center;
        for (var i = 0; i < 2; i++) {
            var args = new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, BoundKeyState.Down,
                new ScreenCoordinates(GlobalPixelPosition + at, default), true, at / UIScale, at);
            KeyBindDown(args);
        }

        return "double clicked";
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
        foreach (var rune in args.Text.EnumerateRunes())
            SelectNextStartingWith(rune.ToString());
    }

    private void SelectNextStartingWith(string letter) {
        var at = SelectedIndex;
        for (var n = 1; n <= Count; n++) {
            var i = (at + n) % Count;
            if (this[i].Text?.StartsWith(letter, StringComparison.OrdinalIgnoreCase) == true) {
                Select(i);
                return;
            }
        }
    }
}
