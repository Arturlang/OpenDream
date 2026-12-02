using JetBrains.Annotations;
using OpenDreamShared.Dream;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Console;
using Robust.Shared.Input;

namespace OpenDreamClient.Interface.Prompts;

internal sealed class AlertWindow : PromptWindow {
    public AlertWindow(string title, string message, string button1, string? button2, string? button3, Action<DreamValueType, object?>? onClose) :
        base(title, message, onClose) {
        CreateButton(button1, true);
        if (!string.IsNullOrEmpty(button2)) CreateButton(button2, false);
        if (!string.IsNullOrEmpty(button3)) CreateButton(button3, false);
        // The first button has the keyboard (PromptWindow); Esc does nothing (BYOND)

        // BYOND, three buttons: a 287x105 window, the message centred on top, buttons 75x23 at x 12, 100, 187.
        // One button and a 77 px message: 113 inside, the button at x 25. Two buttons: not measured.
        var text = TextSize(MessageLabel);
        var group = Buttons.Count * ButtonWidth + (Buttons.Count - 1) * 13;
        var width = MathF.Max(group + 20, MathF.Ceiling(text.X * FontRatio) + 36);
        var extra = MathF.Max(0, MathF.Ceiling(text.Y) - 16);
        MessageLabel.Align = Label.AlignMode.Center;
        Place(MessageLabel, 0, 9, width, MathF.Ceiling(text.Y));
        var left = MathF.Round((width - group) / 2) + (Buttons.Count == 1 ? 6 : 2);
        for (var i = 0; i < Buttons.Count; i++)
            Place(Buttons[i], MathF.Round(left + i * (ButtonWidth + 12.5f)), 33 + extra, ButtonWidth, ButtonHeight);
        SetClientSize(width, 66 + extra);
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
