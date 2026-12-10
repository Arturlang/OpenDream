using System.Text;
using System.Web;
using OpenDreamShared.Dream;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Timing;

namespace OpenDreamClient.Interface.Prompts;

internal sealed class ListPrompt : InputWindow {
    private readonly PromptItemList _itemList;

    public ListPrompt(string title, string message, string defaultValue, bool canCancel, string[] values,
        Action<DreamValueType, object?>? onClose) : base(title, message, canCancel, onClose) {
        _itemList = new PromptItemList { StyleClasses = { StyleClassPromptText, StyleClassPromptList } };

        var foundDefault = false;
        foreach (var value in values) {
            ItemList.Item item = new(_itemList) {
                Text = value
            };

            _itemList.Add(item);
            if (value == defaultValue) {
                item.Selected = true;
                foundDefault = true;
            }
        }

        if (!foundDefault) _itemList[0].Selected = true;
        // A double click is OK: it answers and closes the window
        _itemList.ItemActivated += () => ButtonClicked("OK");
        // The list takes the keyboard, so Enter, Esc, arrows and typed letters work at once (BYOND)
        // BYOND: a 318x271 window for short and long lists alike
        StretchHeight = true;
        SetPromptControl(_itemList, null, 302, 232, 9, 32, 158);
    }

    protected override void OkButtonClicked() {;
        foreach (ItemList.Item item in _itemList) {
            if (!item.Selected)
                continue;

            FinishPrompt(DreamValueType.Num, (float)_itemList.IndexOf(item));
            return;
        }

        // Prompt is not finished if nothing was selected
    }

    protected override void TestDescribeInput(StringBuilder json) {
        json.Append(",\"items\":[");
        var selected = -1;
        for (var i = 0; i < _itemList.Count; i++) {
            if (i > 0)
                json.Append(',');
            json.Append('"').Append(HttpUtility.JavaScriptStringEncode(_itemList[i].Text ?? string.Empty)).Append('"');
            if (_itemList[i].Selected && selected == -1)
                selected = i;
        }

        json.Append("],\"selected\":").Append(selected);
        // Whether the selected item is drawn inside the list, not scrolled out of view
        var region = selected >= 0 ? _itemList[selected].Region : null;
        var visible = region is { } r && r.Top >= 0 && r.Bottom <= _itemList.PixelHeight;
        json.Append(",\"selected_visible\":").Append(visible ? "true" : "false");
    }

    protected override string TestSetInput(string action, string argument) {
        if (action is not ("select" or "dblclick"))
            return base.TestSetInput(action, argument);
        if (!int.TryParse(argument, out var index) || index < 0 || index >= _itemList.Count)
            return $"no item {argument}";
        if (action == "dblclick")
            return _itemList.TestDoubleClick(index);
        _itemList.Select(index);
        return "selected";
    }

    private bool _shownSelection;

    // The default item can be below the visible part of a long list. Scroll to it once the list has its size; before
    // the first layout the scroll page is 0 and the scroll goes too far.
    protected override void FrameUpdate(FrameEventArgs args) {
        base.FrameUpdate(args);
        if (_shownSelection || _itemList.Height <= 0)
            return;
        _shownSelection = true;
        _itemList.EnsureCurrentIsVisible();
    }
}
