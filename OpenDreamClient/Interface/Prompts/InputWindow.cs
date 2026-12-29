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

    private const string FileButton = "Browse...";
    private Action<Action<DreamValueType, object?>>? _pickFile;

    /// <summary>Adds a button that opens the file dialog. The picked file becomes the answer.</summary>
    public void AddFileButton(Action<Action<DreamValueType, object?>> pickFile) {
        _pickFile = pickFile;
        CreateButton(FileButton, false);
        if (_laid is { } laid)
            LayOut(laid.Width, laid.Height);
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
        _laid = (promptControl, width, height + extra, x, y + extra, controlWidth, controlHeight, MathF.Ceiling(text.Y));
        LayOut(width, height + extra);
        return extra;
    }

    // The layout SetPromptControl made: its client size is the smallest the window lays out for
    private (Control Control, float Width, float Height, float X, float Y, float? ControlWidth, float ControlHeight, float TextHeight)? _laid;

    /// <summary>The input control takes extra height when the window is made taller (a list, a text box)</summary>
    protected bool StretchHeight { get; init; }

    /// <summary>
    /// MISC-53: the user resized the window by its edge. The input control and the buttons follow the new size, as a
    /// resizable dialog. Before, the contents kept their place and size: only the frame grew.
    /// </summary>
    protected override void Resized() {
        base.Resized();
        if (_laid is { } laid && Size is { X: > 0, Y: > 0 } size)
            LayOut(MathF.Max(size.X, laid.Width), MathF.Max(size.Y, laid.Height));
    }

    private void LayOut(float width, float height) {
        if (_laid is not { } laid)
            return;

        var dh = height - laid.Height;
        Place(MessageLabel, MessageX, MessageY, width - 2 * MessageX, laid.TextHeight);
        Place(laid.Control, laid.X, laid.Y, laid.ControlWidth ?? width - laid.X - 10,
            laid.ControlHeight + (StretchHeight ? dh : 0));
        PlaceDialogButtons(width, height - 11 - ButtonHeight);
        SetClientSize(width, height);
    }

    protected const float MessageX = 11, MessageY = 9, OneLine = 16;

    protected override void ButtonClicked(string button) {
        if (button == FileButton) {
            _pickFile?.Invoke((type, value) => {
                if (value == null || Finished)
                    return; // Cancelled, keep the prompt open
                FinishPrompt(type, value);
                Close();
            });
            return;
        }

        if (button == "OK") OkButtonClicked();
        else FinishPrompt(DreamValueType.Null, null);

        base.ButtonClicked(button);
    }

    protected virtual void OkButtonClicked() {
        throw new NotImplementedException();
    }
}
