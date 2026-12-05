using System.Text;
using System.Web;
using OpenDreamShared;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.Utility;

namespace OpenDreamClient.Interface.Prompts;

/// <summary>
/// Parity test hook. Writes the open prompts to prompts.json and applies the lines of answer.txt:
/// <c>id&lt;TAB&gt;action&lt;TAB&gt;argument</c>. The actions are text, select (0-based index), press (button label), submit
/// and keys. Id 0 takes only keys, sent to whatever has the keyboard. prompts.json also tells which control has the
/// keyboard ("focus") and how many answer lines were applied ("serial").
/// </summary>
internal static class PromptTestHook {
    private static readonly List<PromptWindow> OpenPrompts = new();
    private static int _nextId = 1;
    private static float _sinceCheck;
    private static string _lastWritten = string.Empty;
    private static string _lastStatus = string.Empty;
    private static int _serial;

    public static void Register(PromptWindow prompt) {
        prompt.TestId = _nextId++;
        OpenPrompts.Add(prompt);
    }

    public static void Unregister(PromptWindow prompt) {
        OpenPrompts.Remove(prompt);
    }

    public static PromptWindow? Find(int testId) => OpenPrompts.Find(p => p.TestId == testId);

    public static void FrameUpdate(float deltaSeconds, IConfigurationManager cfg, IResourceManager resources) {
        var dir = cfg.GetCVar(OpenDreamCVars.TestPromptDir);
        if (string.IsNullOrWhiteSpace(dir))
            return;

        _sinceCheck += deltaSeconds;
        if (_sinceCheck < 0.03f)
            return;
        _sinceCheck = 0f;

        var root = new ResPath(dir).ToRootedPath();
        var answerPath = root / "answer.txt";
        if (resources.UserData.Exists(answerPath)) {
            string answers;
            using (var reader = resources.UserData.OpenText(answerPath))
                answers = reader.ReadToEnd();
            resources.UserData.Delete(answerPath);
            _lastStatus = Apply(answers);
            _serial++;
        }

        var json = Describe();
        if (json == _lastWritten)
            return;

        resources.UserData.CreateDir(root);
        using (var writer = resources.UserData.OpenWriteText(root / "prompts.json"))
            writer.Write(json);
        _lastWritten = json;
    }

    private static string Apply(string answers) {
        var status = new StringBuilder();
        foreach (var line in answers.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
            var parts = line.TrimEnd('\r').Split('\t');
            if (parts.Length < 2 || !int.TryParse(parts[0], out var id)) {
                status.Append("bad line;");
                continue;
            }

            var argument = parts.Length > 2 ? parts[2] : string.Empty;
            if (id == 0 && parts[1] == "keys") {
                status.Append($"0: {SendKeys(argument)};");
                continue;
            }

            var prompt = OpenPrompts.Find(p => p.TestId == id);
            if (prompt == null) {
                status.Append($"{id}: no such prompt;");
                continue;
            }

            status.Append($"{id}: {(parts[1] == "keys" ? SendKeys(argument) : prompt.TestAnswer(parts[1], argument))};");
        }

        return status.ToString();
    }

    private static readonly Dictionary<string, Keyboard.Key> NamedKeys = new() {
        ["ENTER"] = Keyboard.Key.Return, ["ESC"] = Keyboard.Key.Escape, ["UP"] = Keyboard.Key.Up,
        ["DOWN"] = Keyboard.Key.Down, ["LEFT"] = Keyboard.Key.Left, ["RIGHT"] = Keyboard.Key.Right,
        ["TAB"] = Keyboard.Key.Tab, ["HOME"] = Keyboard.Key.Home, ["END"] = Keyboard.Key.End,
        ["PGUP"] = Keyboard.Key.PageUp, ["PGDN"] = Keyboard.Key.PageDown, ["SHIFT"] = Keyboard.Key.Shift,
        ["CTRL"] = Keyboard.Key.Control, ["ALT"] = Keyboard.Key.Alt, ["SPACE"] = Keyboard.Key.Space,
        ["F1"] = Keyboard.Key.F1, ["NUMPAD1"] = Keyboard.Key.NumpadNum1, ["INSERT"] = Keyboard.Key.Insert,
        ["BACK"] = Keyboard.Key.BackSpace
    };

    /// <summary>
    /// "keys" action: SendKeys syntax ({ENTER}, ^ for Ctrl, + for Shift, letters, digits, space, - . _ and ").
    /// Each key goes in where the window's own key events go, and a character also as typed text to the focused
    /// control. No OS focus and no real keyboard.
    /// </summary>
    internal static string SendKeys(string keys) {
        var input = IoCManager.Resolve<IInputManager>();
        var ui = IoCManager.Resolve<IUserInterfaceManager>();
        var sent = 0;
        for (var i = 0; i < keys.Length; i++) {
            var ctrl = false;
            var shift = false;
            for (; i < keys.Length && keys[i] is '^' or '+'; i++) {
                ctrl |= keys[i] == '^';
                shift |= keys[i] == '+';
            }

            if (i >= keys.Length)
                break;

            Keyboard.Key key;
            string? text = null;
            if (keys[i] == '{') {
                var end = keys.IndexOf('}', i);
                if (end < 0 || !NamedKeys.TryGetValue(keys[(i + 1)..end], out key))
                    return $"bad key at {i}";
                i = end;
            } else if (char.IsAsciiLetter(keys[i])) {
                key = (Keyboard.Key)((int)Keyboard.Key.A + (char.ToUpperInvariant(keys[i]) - 'A'));
                text = keys[i].ToString();
            } else if (char.IsAsciiDigit(keys[i])) {
                key = (Keyboard.Key)((int)Keyboard.Key.Num0 + (keys[i] - '0'));
                text = keys[i].ToString();
            } else if (keys[i] is ' ' or '-' or '.' or '_' or '"') {
                key = keys[i] switch {
                    ' ' => Keyboard.Key.Space,
                    '.' => Keyboard.Key.Period,
                    '"' => Keyboard.Key.Apostrophe,
                    _ => Keyboard.Key.Minus
                };
                shift |= keys[i] is '_' or '"';
                text = keys[i].ToString();
            } else {
                return $"bad key at {i}";
            }

            // A key the prompt used (Space on a button) types nothing, as a real key would not reach a text box
            var down = new KeyEventArgs(key, false, false, ctrl, shift, false, 0);
            input.KeyDown(down);
            // The OS sends typed text only while the window's text input is on
            var textInput = ui.KeyboardFocused?.Root?.Window?.TextInputActive == true;
            if (text != null && !down.Handled && ui.KeyboardFocused is ITestTextTarget target) {
                if (textInput)
                    target.TestText(text);
            } else if (text != null && !down.Handled && ui.KeyboardFocused is TextEdit edit)
                edit.InsertAtCursor(text);
            else if (text != null && ui.KeyboardFocused is not (ITestTextTarget or TextEdit or null) && textInput)
                ui.TestTextEntered(text); // A browser: its raw key input takes the key; the OS sends text only while text input is on
            input.KeyUp(new KeyEventArgs(key, false, false, ctrl, shift, false, 0));
            sent++;
        }

        return $"sent {sent} keys";
    }

    private static string Describe() {
        var json = new StringBuilder();
        json.Append("{\"serial\":").Append(_serial);
        AppendString(json, "focus", FocusName());
        AppendString(json, "os_window", ActiveWindowName());
        AppendString(json, "keyboard", IoCManager.Resolve<IUserInterfaceManager>().KeyboardFocused?.GetType().Name);
        AppendString(json, "last_answer", _lastStatus);
        json.Append(",\"prompts\":[");
        for (var i = 0; i < OpenPrompts.Count; i++) {
            if (i > 0)
                json.Append(',');
            OpenPrompts[i].TestDescribe(json);
        }

        json.Append("]}");
        return json.ToString();
    }

    /// <summary>"main" when no prompt has the keyboard, else what <see cref="PromptWindow.TestFocusName"/> says</summary>
    private static string FocusName() {
        var focused = IoCManager.Resolve<IUserInterfaceManager>().KeyboardFocused;
        var name = "main";
        for (var c = focused; c != null; c = c.Parent) {
            if (c is PromptWindow prompt) {
                name = prompt.TestFocusName(focused!);
                break;
            }
        }

        // Real keys go to the active OS window. When one of ours is active (the client is in front), the keyboard
        // control must be in it, else the test would pass while real keys go elsewhere.
        var active = ActiveWindow();
        if (active == null || (focused?.Root as WindowRoot)?.Window == active)
            return name;
        if (focused == null && active == IoCManager.Resolve<IClyde>().MainWindow)
            return name;
        return $"{name} (OS window in front: {ActiveWindowName()})";
    }

    /// <summary>Our OS window that is active, or null when another program is in front</summary>
    private static IClydeWindow? ActiveWindow() {
        foreach (var window in IoCManager.Resolve<IClyde>().AllWindows) {
            if (window.IsFocused)
                return window;
        }

        return null;
    }

    private static string? ActiveWindowName() {
        var active = ActiveWindow();
        if (active == null)
            return null;
        return active == IoCManager.Resolve<IClyde>().MainWindow ? "main" : active.Title;
    }

    public static void AppendString(StringBuilder json, string key, string? value) {
        json.Append(",\"").Append(key).Append("\":");
        if (value == null)
            json.Append("null");
        else
            json.Append('"').Append(HttpUtility.JavaScriptStringEncode(value)).Append('"');
    }
}
