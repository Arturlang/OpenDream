using System.Text;
using OpenDreamShared.Dream;
using Robust.Client.UserInterface.Controls;

namespace OpenDreamClient.Interface.Prompts;

internal sealed class TextPrompt : InputWindow {
    private readonly PromptLineEdit _textEdit;

    public TextPrompt(string title, string message, string defaultValue, bool canCancel,
        Action<DreamValueType, object?>? onClose) : base(title, message, canCancel, onClose) {
        // The default text starts selected, so typing replaces it (BYOND)
        _textEdit = new PromptLineEdit {
            Text = defaultValue,
            SelectAllOnFocus = true,
            StyleClasses = { StyleClassPromptText }
        };

        _textEdit.OnTextEntered += TextEdit_TextEntered;
        // BYOND: a 318x142 window
        SetPromptControl(_textEdit, null, 302, 103, 11, 35, 22);
    }

    protected override void OkButtonClicked() {
        FinishPrompt(DreamValueType.Text, _textEdit.Text);
    }

    private void TextEdit_TextEntered(LineEdit.LineEditEventArgs e) {
        ButtonClicked(DefaultButton);
    }

    protected override void TestDescribeInput(StringBuilder json) {
        PromptTestHook.AppendString(json, "text", _textEdit.Text);
    }

    protected override string TestSetInput(string action, string argument) {
        if (action != "text")
            return base.TestSetInput(action, argument);
        _textEdit.Text = argument;
        return "text set";
    }
}
