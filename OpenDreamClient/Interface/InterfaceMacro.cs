using OpenDreamShared.Interface.Descriptors;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Shared.Input;
using Robust.Shared.Input.Binding;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using Key = Robust.Client.Input.Keyboard.Key;

namespace OpenDreamClient.Interface;

public sealed class InterfaceMacroSet : InterfaceElement {
    public readonly Dictionary<string, InterfaceMacro> Macros = new();

    private const string InputContextPrefix = "macroSet_";

    private readonly IInputManager _inputManager;
    private readonly IEntitySystemManager _entitySystemManager;
    private readonly IInputCmdContext _inputContext;
    private readonly IUserInterfaceManager _uiManager;

    private readonly string _inputContextName;

    public InterfaceMacroSet(MacroSetDescriptor descriptor, IEntitySystemManager entitySystemManager, IInputManager inputManager, IUserInterfaceManager uiManager) : base(descriptor) {
        _inputManager = inputManager;
        _entitySystemManager = entitySystemManager;
        _uiManager = uiManager;

        _inputContextName = $"{InputContextPrefix}{ElementDescriptor.Id}";
        if (inputManager.Contexts.TryGetContext(_inputContextName, out var existingContext)) {
            _inputContext = existingContext;
        } else {
            _inputContext = inputManager.Contexts.New(_inputContextName, "common");
        }

        foreach (MacroDescriptor macro in descriptor.Macros) {
            AddChild(macro);
        }
    }

    public override void AddChild(ElementDescriptor descriptor) {
        if (descriptor is not MacroDescriptor macroDescriptor)
            throw new ArgumentException($"Attempted to add a {descriptor} to a macro set", nameof(descriptor));

        Macros.Add(macroDescriptor.Id.AsRaw(), new InterfaceMacro(_inputContextName, macroDescriptor, _entitySystemManager, _inputManager, _inputContext, _uiManager));
    }

    public void SetActive() {
        _inputManager.Contexts.SetActiveContext($"{InputContextPrefix}{ElementDescriptor.Id}");
    }

    /// <summary>The macro set the keys go to now</summary>
    public bool IsActive => _inputManager.Contexts.ActiveContext == _inputContext;

    /// <summary>A macro of this set on exactly this key and modifiers (not an Any macro)</summary>
    public bool HasMacroOn(Key key, bool ctrl, bool shift, bool alt) {
        foreach (var macro in Macros.Values) {
            if (macro.Keybind is { IsAny: false } bind && bind.Key == key && bind.Ctrl == ctrl && bind.Shift == shift &&
                bind.Alt == alt && !string.IsNullOrEmpty(macro.Command))
                return true;
        }

        return false;
    }

    /// <summary>Runs the macro of this set on exactly this key and modifiers (not an Any macro). False if none.</summary>
    public bool TryRunMacroOn(Key key, bool ctrl, bool shift, bool alt) {
        foreach (var macro in Macros.Values) {
            if (macro.Keybind is { IsAny: false, Up: false } bind && bind.Key == key && bind.Ctrl == ctrl &&
                bind.Shift == shift && bind.Alt == alt && !string.IsNullOrEmpty(macro.Command)) {
                // The same press ran it already, before a control took the keyboard
                if (!macro.RanThisFrame)
                    InterfaceManager.RunCommand(macro.Command);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The skin goes (a new server). An Any macro left on the key event ran again beside the next skin's: each key
    /// was sent two times after a reconnect.
    /// </summary>
    public override void Shutdown() {
        foreach (var macro in Macros.Values)
            macro.Shutdown();
    }
}

internal struct ParsedKeybind {
    public bool Up;
    public bool Rep;
    public bool Shift;
    public bool Ctrl;
    public bool Alt;
    public bool IsAny;
    public Key? Key;

    private static Dictionary<string, Key> keyNameToKey = new Dictionary<string, Key>() {
        {"A", Keyboard.Key.A},
        {"B", Keyboard.Key.B},
        {"C", Keyboard.Key.C},
        {"D", Keyboard.Key.D},
        {"E", Keyboard.Key.E},
        {"F", Keyboard.Key.F},
        {"G", Keyboard.Key.G},
        {"H", Keyboard.Key.H},
        {"I", Keyboard.Key.I},
        {"J", Keyboard.Key.J},
        {"K", Keyboard.Key.K},
        {"L", Keyboard.Key.L},
        {"M", Keyboard.Key.M},
        {"N", Keyboard.Key.N},
        {"O", Keyboard.Key.O},
        {"P", Keyboard.Key.P},
        {"Q", Keyboard.Key.Q},
        {"R", Keyboard.Key.R},
        {"S", Keyboard.Key.S},
        {"T", Keyboard.Key.T},
        {"U", Keyboard.Key.U},
        {"V", Keyboard.Key.V},
        {"W", Keyboard.Key.W},
        {"X", Keyboard.Key.X},
        {"Y", Keyboard.Key.Y},
        {"Z", Keyboard.Key.Z},
        {"0", Keyboard.Key.Num0},
        {"1", Keyboard.Key.Num1},
        {"2", Keyboard.Key.Num2},
        {"3", Keyboard.Key.Num3},
        {"4", Keyboard.Key.Num4},
        {"5", Keyboard.Key.Num5},
        {"6", Keyboard.Key.Num6},
        {"7", Keyboard.Key.Num7},
        {"8", Keyboard.Key.Num8},
        {"9", Keyboard.Key.Num9},
        {"F1", Keyboard.Key.F1},
        {"F2", Keyboard.Key.F2},
        {"F3", Keyboard.Key.F3},
        {"F4", Keyboard.Key.F4},
        {"F5", Keyboard.Key.F5},
        {"F6", Keyboard.Key.F6},
        {"F7", Keyboard.Key.F7},
        {"F8", Keyboard.Key.F8},
        {"F9", Keyboard.Key.F9},
        {"F10", Keyboard.Key.F10},
        {"F11", Keyboard.Key.F11},
        {"F12", Keyboard.Key.F12},
        {"F13", Keyboard.Key.F13},
        {"F14", Keyboard.Key.F14},
        {"F15", Keyboard.Key.F15},
        {"NUMPAD0", Keyboard.Key.NumpadNum0},
        {"NUMPAD1", Keyboard.Key.NumpadNum1},
        {"NUMPAD2", Keyboard.Key.NumpadNum2},
        {"NUMPAD3", Keyboard.Key.NumpadNum3},
        {"NUMPAD4", Keyboard.Key.NumpadNum4},
        {"NUMPAD5", Keyboard.Key.NumpadNum5},
        {"NUMPAD6", Keyboard.Key.NumpadNum6},
        {"NUMPAD7", Keyboard.Key.NumpadNum7},
        {"NUMPAD8", Keyboard.Key.NumpadNum8},
        {"NUMPAD9", Keyboard.Key.NumpadNum9},
        {"NORTH", Keyboard.Key.Up},
        {"SOUTH", Keyboard.Key.Down},
        {"EAST", Keyboard.Key.Right},
        {"WEST", Keyboard.Key.Left},
        {"NORTHWEST", Keyboard.Key.Home},
        {"SOUTHWEST", Keyboard.Key.End},
        {"NORTHEAST", Keyboard.Key.PageUp},
        {"SOUTHEAST", Keyboard.Key.PageDown},
        //{"CENTER", Keyboard.Key.Clear},
        {"RETURN", Keyboard.Key.Return},
        {"ESCAPE", Keyboard.Key.Escape},
        {"TAB", Keyboard.Key.Tab},
        {"SPACE", Keyboard.Key.Space},
        {"BACK", Keyboard.Key.BackSpace},
        {"INSERT", Keyboard.Key.Insert},
        {"DELETE", Keyboard.Key.Delete},
        {"PAUSE", Keyboard.Key.Pause},
        //{"SNAPSHOT", Keyboard.Key.PrintScreen},
        {"LWIN", Keyboard.Key.LSystem},
        {"RWIN", Keyboard.Key.RSystem},
        //{"APPS", Keyboard.Key.Apps},
        {"MULTIPLY", Keyboard.Key.NumpadMultiply},
        {"ADD", Keyboard.Key.NumpadAdd},
        {"SUBTRACT", Keyboard.Key.NumpadSubtract},
        {"DIVIDE", Keyboard.Key.NumpadDivide},
        {";", Keyboard.Key.SemiColon}, // undocumented but works in BYOND
        {",", Keyboard.Key.Comma},
        {".", Keyboard.Key.Period},
        {"`", Keyboard.Key.Tilde},
        //TODO: Right shift/ctrl/alt
        {"SHIFT", Keyboard.Key.Shift},
        {"CTRL", Keyboard.Key.Control},
        {"ALT", Keyboard.Key.Alt},
    };

    private static Dictionary<Key, string>? keyToKeyName;

    public static Key KeyNameToKey(string key) {
        return keyNameToKey.GetValueOrDefault(key, Keyboard.Key.Unknown);
    }

    /// <summary>
    /// The key name that [[*]] gives, as BYOND writes it: "Shift", "Ctrl", "North", "Space", "Numpad1", "LWin".
    /// The game compares these names (TGMC binds "Ctrl", "Space", "North").
    /// </summary>
    public static string? KeyToKeyName(Key key) {
        if (keyToKeyName == null) {
            keyToKeyName = new Dictionary<Key, string>();
            foreach (KeyValuePair<string, Key> entry in keyNameToKey) {
                var name = entry.Key;
                if (name is "LWIN" or "RWIN")
                    name = string.Concat(name.Substring(0, 1), "Win");
                else if (name.Length > 1)
                    name = string.Concat(name.Substring(0, 1), name.Substring(1).ToLowerInvariant());
                keyToKeyName[entry.Value] = name;
            }
        }

        return keyToKeyName.GetValueOrDefault(key);
    }

    public static ParsedKeybind Parse(string keybind) {
        ParsedKeybind parsed = new ParsedKeybind();

        bool foundKey = false;
        // winset decodes "+" as a space, so "Any+UP" can arrive as "Any UP". BYOND accepts both.
        string[] parts = keybind.ToUpperInvariant().Split(['+', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            parts = [keybind.ToUpperInvariant()];
        foreach (string part in parts) {
            switch (part) {
                case "UP":
                    parsed.Up = true;
                    break;
                case "REP":
                    parsed.Rep = true;
                    break;
                case "SHIFT":
                    parsed.Shift = true;
                    break;
                case "CTRL":
                    parsed.Ctrl = true;
                    break;
                case "ALT":
                    parsed.Alt = true;
                    break;
                default:
                    if (part == "ANY") {
                        parsed.IsAny = true;
                    } else {
                        parsed.Key = KeyNameToKey(part);
                        if (parsed.Key == Keyboard.Key.Unknown) {
                            throw new Exception($"Invalid keybind part: {part}");
                        }
                    }

                    if (foundKey) {
                        throw new Exception($"Duplicate key in keybind: {part}");
                    }

                    foundKey = true;
                    break;
            }
        }

        // If we haven't found a key and the first part is a modifier, treat it as the keybind instead of a modifier
        if (!foundKey) {
            if (parts[0] == "SHIFT") {
                parsed.Key = KeyNameToKey(parts[0]);
                parsed.Shift = false;
            } else if (parts[0] == "CTRL") {
                parsed.Key = KeyNameToKey(parts[0]);
                parsed.Ctrl = false;
            } else if (parts[0] == "ALT") {
                parsed.Key = KeyNameToKey(parts[0]);
                parsed.Alt = false;
            }
        }

        return parsed;
    }
}

public sealed class InterfaceMacro : InterfaceElement {
    public string Command => MacroDescriptor.Command;
    /// <summary>The parsed key name; null when it did not parse</summary>
    internal ParsedKeybind? Keybind { get; private set; }

    private MacroDescriptor MacroDescriptor => (MacroDescriptor)ElementDescriptor;
    private readonly IEntitySystemManager _entitySystemManager;
    private readonly IUserInterfaceManager _uiManager;
    private readonly IInputCmdContext _inputContext;
    private readonly IInputManager _inputManager;

    private readonly bool _isRepeating;
    private readonly bool _isRelease;
    private readonly bool _isAny;

    /// <summary>Keys whose ANY press was sent to the game and whose release has not been yet</summary>
    private static readonly HashSet<Keyboard.Key> AnyPressesDelivered = new();

    public InterfaceMacro(string contextName, MacroDescriptor descriptor, IEntitySystemManager entitySystemManager, IInputManager inputManager, IInputCmdContext inputContext, IUserInterfaceManager uiManager) : base(descriptor) {
        _entitySystemManager = entitySystemManager;
        _uiManager = uiManager;
        _inputContext = inputContext;
        _inputManager = inputManager;

        BoundKeyFunction function = new BoundKeyFunction($"{contextName}_{Id}");
        ParsedKeybind parsedKeybind;

        try {
            parsedKeybind = ParsedKeybind.Parse(descriptor.Name.AsRaw());
        } catch (Exception e) {
            Logger.GetSawmill("opendream.macro").Warning($"Invalid keybind for macro {Id}: {e.Message}");
            return;
        }

        Keybind = parsedKeybind;
        _isRepeating = parsedKeybind.Rep;
        _isRelease = parsedKeybind.Up;
        _isAny = parsedKeybind.IsAny;

        if (_isAny && (parsedKeybind.Shift || parsedKeybind.Ctrl || parsedKeybind.Alt || parsedKeybind.Rep))
            throw new Exception("ANY can only be combined with the +UP modifier");

        if (_isRepeating && _isRelease)
            throw new Exception("A macro cannot be both +REP and +UP");

        if (_isAny) {
            inputManager.FirstChanceOnKeyEvent += FirstChanceKeyHandler;
            return;
        }

        KeyBindingRegistration? binding = CreateMacroBinding(function, parsedKeybind);

        if (binding == null)
            return;

        inputContext.AddFunction(function);
        inputManager.RegisterBinding(in binding);
        inputManager.SetInputCommand(function, InputCmdHandler.FromDelegate(OnMacroPress, OnMacroRelease, outsidePrediction: false));
    }

    public override void Shutdown() {
        if (_isAny)
            _inputManager.FirstChanceOnKeyEvent -= FirstChanceKeyHandler;
    }

    private void FirstChanceKeyHandler(KeyEventArgs args, KeyEventType type) {
        if (_inputManager.Contexts.ActiveContext != _inputContext) // don't trigger macro if we're not in the right context / macro set
            return;
        if (!_isAny) // this is where we handle only the ANY macros
            return;
        if ((type != KeyEventType.Up && _isRelease) || (type != KeyEventType.Down && !_isRelease))
            return;
        if (string.IsNullOrEmpty(Command))
            return;

        // A release always follows a press the game was told about, even if a control took the keyboard in between
        // (clicking the stat panel mid-move). Otherwise the game never hears the key go up and keeps moving forever.
        var releasingDeliveredPress = _isRelease && AnyPressesDelivered.Contains(args.Key);
        if (_uiManager.KeyboardFocused != null && !releasingDeliveredPress) {
            // don't trigger  macros if we're typing somewhere
            // Ideally this would be way more robust and would instead go through the RT keybind pipeline, most importantly passing through control.KeyBindDown.
            // However, currently it all seems to be internal, protected or protected internal so no luck.
            return;
        }

        string? keyName = ParsedKeybind.KeyToKeyName(args.Key);
        if (keyName == null)
            return;

        if (_isRelease)
            AnyPressesDelivered.Remove(args.Key);
        else
            AnyPressesDelivered.Add(args.Key);

        string command = Command.Replace("[[*]]", keyName);
        InterfaceManager.RunCommand(command);
        // args.Handle() omitted on purpose, in BYOND both the "specific" keybind and the ANY keybind are triggered
    }

    /// <summary>
    /// The main window lost the OS focus: the game gets a release for each key it saw go down, as on BYOND.
    /// Robust releases only its key binds there, not the ANY macros.
    /// </summary>
    public static void ReleaseAnyPresses(IInputManager inputManager) {
        var held = new List<Keyboard.Key>(AnyPressesDelivered);
        foreach (var key in held)
            inputManager.KeyUp(new KeyEventArgs(key, false, false, false, false, false, 0));
        AnyPressesDelivered.Clear();
    }

    private void OnMacroPress(ICommonSession? session) {
        if (string.IsNullOrEmpty(Command))
            return;
        if (_isRelease)
            return;
        // Typing in a text field: the key is the field's (SS13 binds a macro to every key)
        if (_uiManager.KeyboardFocused != null)
            return;
        _ranFrame = IoCManager.Resolve<IGameTiming>().CurFrame;
        InterfaceManager.RunCommand(Command, _isRepeating);
    }

    private uint _ranFrame = uint.MaxValue;

    /// <summary>The key bind ran this macro in this frame</summary>
    public bool RanThisFrame => _ranFrame == IoCManager.Resolve<IGameTiming>().CurFrame;

    private void OnMacroRelease(ICommonSession? session) {
        if (string.IsNullOrEmpty(Command))
            return;

        if (_isRepeating) {
            InterfaceManager.StopRepeatingCommand(Command);
        } else if (_isRelease) {
            InterfaceManager.RunCommand(Command);
        }
    }

    private static KeyBindingRegistration? CreateMacroBinding(BoundKeyFunction function, ParsedKeybind keybind) {
        if (keybind.Key == null) {
            Logger.GetSawmill("opendream.macro").Warning($"Invalid keybind: {keybind}");
            return null;
        }

        return new KeyBindingRegistration() {
            BaseKey = keybind.Key.Value,
            Function = function,
            Mod1 = keybind.Shift ? Key.Shift : Key.Unknown,
            Mod2 = keybind.Ctrl ? Key.Control : Key.Unknown,
            Mod3 = keybind.Alt ? Key.Alt : Key.Unknown,
            // Not CanFocus: Robust then handles the key as a click at the mouse and takes the keyboard from the
            // focused control (TGMC's say box lost Esc to the Escape macro while the mouse was over the map).
            // OnMacroPress skips the macro while a control has the keyboard instead.
        };
    }
}
