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

        // BYOND 516 (scenes/alerttext, golden client_alerttext.json): the text wraps at 387 px; its box is 34 px
        // narrower than the inside, which is at least 192 for two buttons and 271 for three. The box is centred,
        // 8 px right of the middle, with its lines at the left. Each line past the first makes the window taller.
        // The buttons spread over the width (formulas fitted to 155 to 421 px wide windows). This font is wider
        // than BYOND's, so the text wraps and sizes the window by its own width: it always fits. One line: the
        // width BYOND gives the same text (FontRatio), if the text fits in it with 8 px each side.
        var text = WrapMessage(MaxTextWidth);
        var textWidth = MathF.Ceiling(text.X);
        var oneLine = !(MessageLabel.Text ?? string.Empty).Contains('\n');
        var minWidth = Buttons.Count switch { 1 => ButtonWidth + 20, 2 => 192, _ => 271 };
        var width = oneLine
            ? MathF.Max(minWidth, MathF.Max(MathF.Ceiling(textWidth * FontRatio) + 36, textWidth + 16))
            : MathF.Max(minWidth, textWidth + 34);
        var extra = MathF.Max(0, MathF.Ceiling(text.Y) - 16);
        if (oneLine) {
            MessageLabel.Align = Label.AlignMode.Center;
            Place(MessageLabel, 0, 9, width, MathF.Ceiling(text.Y));
        } else {
            MessageLabel.Align = Label.AlignMode.Left;
            Place(MessageLabel, MathF.Round((width - textWidth) / 2 + 8), 9, textWidth, MathF.Ceiling(text.Y));
        }
        for (var i = 0; i < Buttons.Count; i++) {
            var x = Buttons.Count switch {
                1 => MathF.Round((width - ButtonWidth) / 2) + 6,
                2 => width / 3 - 48.5f + i * (width / 3 + 28.5f),
                _ => width / 4 * (i + 1) - 55.75f + i * 19.75f
            };
            Place(Buttons[i], MathF.Round(x), 33 + extra, ButtonWidth, ButtonHeight);
        }

        SetClientSize(width, 66 + extra);
    }

    private const float MaxTextWidth = 387;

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
