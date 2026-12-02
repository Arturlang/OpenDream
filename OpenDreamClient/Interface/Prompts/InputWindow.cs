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

    /// <param name="focus">The control that takes the keyboard, if not promptControl itself</param>
    protected void SetPromptControl(Control promptControl, Control? focus = null) {
        InputControl.RemoveAllChildren();
        InputControl.AddChild(promptControl);
        SetInputFocus(focus ?? promptControl);
    }

    protected override void ButtonClicked(string button) {
        if (button == "OK") OkButtonClicked();
        else FinishPrompt(DreamValueType.Null, null);

        base.ButtonClicked(button);
    }

    protected virtual void OkButtonClicked() {
        throw new NotImplementedException();
    }
}
