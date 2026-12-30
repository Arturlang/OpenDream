using OpenDreamClient.Interface;
using Robust.Client.ResourceManagement;
using Robust.Client.State;
using Robust.Client.UserInterface;
using Robust.Shared.Configuration;

namespace OpenDreamClient.States.Connecting;

public sealed partial class ConnectingState : State {
    [Dependency] private IUserInterfaceManager _userInterfaceManager = default!;
    [Dependency] private IResourceCache _resourceCache = default!;
    [Dependency] private IConfigurationManager _configurationManager = default!;
    [Dependency] private IDreamInterfaceManager _dreamInterfaceManager = default!;

    private ConnectingControl _connectingControl = default!;

    protected override void Startup() {
        _connectingControl = new ConnectingControl(_resourceCache, _configurationManager);
        if (_dreamInterfaceManager.RebootReconnecting)
            _connectingControl.ShowReboot(() => _dreamInterfaceManager.StopRebootReconnect());
        _userInterfaceManager.StateRoot.AddChild(_connectingControl);
    }

    protected override void Shutdown() {
        _connectingControl.Orphan();
    }
}
