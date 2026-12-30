using OpenDreamClient.Interface.Controls;
using OpenDreamShared.Dream;
using OpenDreamShared.Network.Messages;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace OpenDreamClient.Interface;

/// <summary>
/// Used in unit testing to run a headless client.
/// </summary>
public sealed partial class DummyDreamInterfaceManager : IDreamInterfaceManager {
    public void Reconnect(string? address, bool relaunch) { }
    public bool RebootReconnecting => false;
    public bool StartRebootReconnect() => false;
    public void StopRebootReconnect(bool joinFailed = false) { }

    public Dictionary<string, ControlWindow> Windows { get; } = new();
    public Dictionary<string, InterfaceMenu> Menus { get; } = new();
    public Dictionary<string, InterfaceMacroSet> MacroSets { get; } = new();
    public ControlWindow? DefaultWindow => null;
    public ControlOutput? DefaultOutput => null;
    public ControlInfo? DefaultInfo => null;
    public ControlMap? DefaultMap => null;
    public ViewRange View => new(5);
    public Vector2 CameraPan => Vector2.Zero;
    public Vector2 ClientPixelOffset => Vector2.Zero;
    public Vector2 ClientPixelShake => Vector2.Zero;
    public ScreenLocationBounds DefaultMapBounds => new(0, 0, 5, 5);
    public void UpdateDefaultMapScreenBounds(ScreenLocationBounds bounds) { }
    public bool ShowPopupMenus => true;
    public NetEntity Mob => NetEntity.Invalid;
    public OpenDreamShared.Dream.ColorMatrix ClientColor => OpenDreamShared.Dream.ColorMatrix.Identity;
    public int IconSize => 32;
    public MapFormat MapFormat => MapFormat.TopDown;
    public CursorHolder Cursors => null!;

    [Dependency] private IClientNetManager _netManager = default!;

    public void Initialize() {
        _netManager.RegisterNetMessage<MsgLoadInterface>(_ => _netManager.ClientSendMessage(new MsgAckLoadInterface()));
    }

    public void FrameUpdate(FrameEventArgs frameEventArgs) {
    }

    public InterfaceElement? FindElementWithId(string id) {
        return null;
    }

    public void SaveScreenshot(bool openDialog) {
    }

    public void LoadInterfaceFromSource(string source) {
    }

    public void WinSet(string? controlId, string winsetParams) {
    }

    public void WinSetFromServer(string? controlId, string winsetParams) {
    }

    public void RunServerCommand(string command, NetEntity? atomContext = null, string? atomRefContext = null) {
    }

    public string WinGet(string controlId, string queryValue, bool forceJson = false, bool forceSnowflake = false) {
        return string.Empty;
    }

    public void OpenAlert(string title, string message, string button1, string? button2, string? button3, Action<DreamValueType, object?>? onClose) {
    }

    public void Prompt(DreamValueType types, string title, string message, string defaultValue, Action<DreamValueType, object?>? onClose) {
    }

    public void RunCommand(string fullCommand, bool repeating = false, NetEntity? atomContext = null, string? atomRefContext = null) {
    }

    public bool RunTypedCommand(string text) => false;

    public void StopRepeatingCommand(string command) {
    }
}
