using System.Text;
using OpenDreamShared.Dream;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Utility;

namespace OpenDreamClient.Interface.Prompts;

internal sealed class MessagePrompt : InputWindow {
    private readonly TextEdit _textEdit;

    public MessagePrompt(string title, string message, string defaultValue, bool canCancel,
        Action<DreamValueType, object?>? onClose) : base(title, message, canCancel, onClose) {
        _textEdit = new TextEdit {
            TextRope = new Rope.Leaf(defaultValue),
            StyleClasses = { StyleClassPromptText },

            // Select all the text by default
            CursorPosition = new TextEdit.CursorPos(defaultValue.Length, TextEdit.LineBreakBias.Bottom),
            SelectionStart = new TextEdit.CursorPos(0, TextEdit.LineBreakBias.Bottom)
        };

        _textEdit.OnKeyBindDown += TextEdit_KeyBindDown;

        // TextEdit draws no box; the same outline as a LineEdit (DreamStylesheet)
        var box = new PanelContainer {
            PanelOverride = new StyleBoxFlat {
                BackgroundColor = Color.White,
                BorderThickness = new Thickness(2, 2, 1, 1),
                BorderColor = Color.FromHex("#abadb3"),
                ContentMarginLeftOverride = 4,
                ContentMarginTopOverride = 4,
                ContentMarginRightOverride = 3,
                ContentMarginBottomOverride = 3
            },
            Children = { _textEdit }
        };

        // BYOND: a 418x355 window
        StretchHeight = true;
        SetPromptControl(box, _textEdit, 402, 316, 11, 29, 247);
    }

    // As BYOND: Enter (also with Ctrl) adds a new line and does not submit. No key is bound to TextNewline, so Enter
    // did nothing.
    private void TextEdit_KeyBindDown(GUIBoundKeyEventArgs e) {
        if (e.Function == EngineKeyFunctions.TextSubmit) {
            e.Handle();
            _textEdit.InsertAtCursor("\n");
        }
    }

    protected override void OkButtonClicked() {
        FinishPrompt(DreamValueType.Message, Rope.Collapse(_textEdit.TextRope));
    }

    protected override void TestDescribeInput(StringBuilder json) {
        PromptTestHook.AppendString(json, "text", Rope.Collapse(_textEdit.TextRope));
    }

    protected override string TestSetInput(string action, string argument) {
        if (action != "text")
            return base.TestSetInput(action, argument);
        _textEdit.TextRope = new Rope.Leaf(argument);
        return "text set";
    }
}
