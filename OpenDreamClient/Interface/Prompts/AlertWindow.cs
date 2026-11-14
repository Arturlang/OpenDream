using JetBrains.Annotations;
using OpenDreamShared.Dream;
using Robust.Client.UserInterface;
using Robust.Shared.Console;
using Robust.Shared.Input;

namespace OpenDreamClient.Interface.Prompts;

internal sealed class AlertWindow : PromptWindow {
    private readonly PromptButtonKeys _keys = new();
    private int _marked;

    public AlertWindow(string title, string message, string button1, string? button2, string? button3, Action<DreamValueType, object?>? onClose) :
        base(title, message, onClose) {
        CreateButton(button1, true);
        if (!string.IsNullOrEmpty(button2)) CreateButton(button2, false);
        if (!string.IsNullOrEmpty(button3)) CreateButton(button3, false);

        // As BYOND: Enter presses the marked button (the first at the start), Left and Right move the mark,
        // Esc does nothing
        foreach (var button in Buttons)
            button.ToggleMode = true;
        _keys.Key = OnKey;
        InputControl.AddChild(_keys);
        Mark(0);
    }

    protected override void Shown() {
        base.Shown();
        _keys.GrabKeyboardFocus();
    }

    private void Mark(int index) {
        _marked = Math.Clamp(index, 0, Buttons.Count - 1);
        for (var i = 0; i < Buttons.Count; i++)
            Buttons[i].Pressed = i == _marked;
    }

    private void OnKey(GUIBoundKeyEventArgs e) {
        if (HandleEscape(e))
            return;
        if (e.Function == EngineKeyFunctions.TextSubmit) {
            e.Handle();
            ButtonClicked(ButtonLabels[_marked]);
        } else if (e.Function == EngineKeyFunctions.TextCursorRight) {
            e.Handle();
            Mark(_marked + 1);
        } else if (e.Function == EngineKeyFunctions.TextCursorLeft) {
            e.Handle();
            Mark(_marked - 1);
        }
    }

    protected override void ButtonClicked(string button) {
        FinishPrompt(DreamValueType.Text, button);

        base.ButtonClicked(button);
    }
}

[UsedImplicitly]
public sealed class AlertCommand : IConsoleCommand {
    public string Command => "alert";
    public string Description => "Opens a test alert";
    public string Help => "alert";

    public void Execute(IConsoleShell shell, string argStr, string[] args) {
        var mgr = (DreamInterfaceManager)IoCManager.Resolve<IDreamInterfaceManager>();
        mgr.OpenAlert("A", "B", "C", null, null, null);
    }
}
