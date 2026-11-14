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
        _itemList = new PromptItemList();
        _itemList.Submit = () => ButtonClicked(DefaultButton);
        _itemList.Escape = EscapePressed;
        // don't make it as long as the width
        // really this should check for fontHeight not hacky const 24
        MinHeight = Math.Clamp(100 + (24 * values.Length), MinHeight, MinWidth);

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
        // The list takes the keyboard, so Enter, Esc, arrows and typed letters work at once (BYOND)
        SetPromptControl(_itemList);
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
        if (action != "select")
            return base.TestSetInput(action, argument);
        if (!int.TryParse(argument, out var index) || index < 0 || index >= _itemList.Count)
            return $"no item {argument}";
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
