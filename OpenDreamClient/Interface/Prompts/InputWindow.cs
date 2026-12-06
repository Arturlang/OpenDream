using OpenDreamShared.Dream;
using Robust.Client.UserInterface;

namespace OpenDreamClient.Interface.Prompts;

[Virtual]
internal class InputWindow : PromptWindow {
    private readonly bool _canCancel;

    protected InputWindow(string title, string message, bool canCancel,
        Action<DreamValueType, object?>? onClose) : base(title, message, onClose) {
        _canCancel = canCancel;
        CreateButton("OK", true);
        if (canCancel) CreateButton("Cancel", false);
    }

    protected override void EscapePressed() {
        if (_canCancel)
            ButtonClicked("Cancel");
    }

    // The window closes itself after this (it is in its Closing handler), so only the answer is given here
    protected override void CloseRequested() {
        if (_canCancel)
            FinishPrompt(DreamValueType.Null, null);
    }

    /// <summary>
    /// Lays out the input dialog as BYOND's: the message at the top left, the input control, OK and Cancel at the
    /// bottom. Sizes are of the window's inside; a wider or longer message makes the window bigger.
    /// </summary>
    /// <param name="focus">The control that takes the keyboard, if not promptControl itself</param>
    /// <param name="width">Inside width for a short message</param>
    /// <param name="height">Inside height for a one-line message</param>
    /// <param name="y">Top of the input control</param>
    /// <param name="controlWidth">Width of the input control; null for the window's width less the margins</param>
    /// <returns>How much lower than for a one-line message the input control is</returns>
    protected float SetPromptControl(Control promptControl, Control? focus, float width, float height, float x, float y,
        float controlHeight, float? controlWidth = null) {
        SetInputFocus(focus ?? promptControl);

        // BYOND keeps the width and wraps a long message (input() of a 200-letter text: 302 inside, 4 lines)
        var text = WrapMessage(width - 2 * MessageX);
        width = MathF.Max(width, MathF.Ceiling(text.X) + 2 * MessageX);
        // Lines past the first push the rest down
        var extra = MathF.Max(0, MathF.Ceiling(text.Y) - OneLine);
        Place(MessageLabel, MessageX, MessageY, width - 2 * MessageX, MathF.Ceiling(text.Y));
        Place(promptControl, x, y + extra, controlWidth ?? width - x - 10, controlHeight);
        PlaceDialogButtons(width, height + extra - 11 - ButtonHeight);
        SetClientSize(width, height + extra);
        return extra;
    }

    protected const float MessageX = 11, MessageY = 9, OneLine = 16;

    protected override void ButtonClicked(string button) {
        if (button == "OK") OkButtonClicked();
        else FinishPrompt(DreamValueType.Null, null);

        base.ButtonClicked(button);
    }

    protected virtual void OkButtonClicked() {
        throw new NotImplementedException();
    }
}
