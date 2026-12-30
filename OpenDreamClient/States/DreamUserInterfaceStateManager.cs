using JetBrains.Annotations;
using OpenDreamClient.Interface;
using OpenDreamClient.States.Connecting;
using OpenDreamClient.States.MainMenu;
using Robust.Client;
using Robust.Client.State;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;

namespace OpenDreamClient.States;

/// <summary>
///     Handles changing the UI state depending on connection status.
/// </summary>
[UsedImplicitly]
public sealed partial class DreamUserInterfaceStateManager {
    [Dependency] private IGameController _gameController = default!;
    [Dependency] private IStateManager _stateManager = default!;
    [Dependency] private IBaseClient _client = default!;
    [Dependency] private IDreamInterfaceManager _dreamInterfaceManager = default!;
    [Dependency] private Robust.Shared.Network.IClientNetManager _netManager = default!;
    [Dependency] private Login.LoginManager _login = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IGameTiming _timing = default!;

    public void Initialize() {
        _login.Initialize();
        // A denied join (world.IsBanned(), a full server): the main menu shows why, also when the join came from
        // the command line or a reboot
        _netManager.ConnectFailed += (_, args) => {
            if (_login.HandleFailure(args))
                return;
            var refused = args.Reason.Contains("Connect denied") || args.Reason.StartsWith(OpenDreamShared.BuildInfo.RefusalStart);
            if (_dreamInterfaceManager.RebootReconnecting && !refused)
                return;
            if (_dreamInterfaceManager.RebootReconnecting)
                _dreamInterfaceManager.StopRebootReconnect(joinFailed: true);
            MainMenuState.ShowMessage(args.Reason);
        };

        _client.RunLevelChanged += ((_, args) => {
            switch (args.NewLevel) {
                case ClientRunLevel.InGame:
                case ClientRunLevel.Connected:
                case ClientRunLevel.SinglePlayerGame:
                    MainMenuState.ClearMessage();
                    _stateManager.RequestStateChange<InGameState>();
                    break;

                // A try to join the rebooting server failed: the next comes
                case ClientRunLevel.Initialize when args.OldLevel < ClientRunLevel.Connected && _dreamInterfaceManager.RebootReconnecting:
                    _stateManager.RequestStateChange<ConnectingState>();
                    break;

                case ClientRunLevel.Initialize when args.OldLevel < ClientRunLevel.Connected:
                    _stateManager.RequestStateChange<MainMenuState>();
                    break;

                // When we disconnect from the server:
                case ClientRunLevel.Error:
                case ClientRunLevel.Initialize when args.OldLevel >= ClientRunLevel.Connected:
                    // A world.Reboot(): this client joins the server again when it is back
                    if (args.NewLevel == ClientRunLevel.Initialize && _dreamInterfaceManager.StartRebootReconnect()) {
                        _stateManager.RequestStateChange<ConnectingState>();
                        break;
                    }

                    // TODO: Reconnect without returning to the launcher
                    // The client currently believes its still connected at this point and will refuse
                    if (_gameController.LaunchState is {
                            FromLauncher: true,
                            Ss14Address: not null
                        }) {
                        _gameController.Redial(_gameController.LaunchState.Ss14Address, "Connection lost; attempting reconnect");

                        break;
                    }

                    // Kicked or the server stopped: the menu says why
                    if (_client.LastDisconnectReason is { Length: > 0 } reason)
                        MainMenuState.ShowMessage(reason);
                    _stateManager.RequestStateChange<MainMenuState>();
                    break;

                case ClientRunLevel.Connecting:
                    // A new join: the last one's reason is old news
                    MainMenuState.ClearMessage();
                    // Only --connect can join before the first frame
                    if (_timing.CurFrame == 1 && _gameController.LaunchState.ConnectAddress is { } address) {
                        var scheme = address.IndexOf("://", StringComparison.Ordinal);
                        if (scheme >= 0)
                            address = address[(scheme + 3)..];
                        _login.RememberJoin(address.TrimEnd('/'), _client.PlayerNameOverride ?? _cfg.GetCVar(CVars.PlayerName));
                    }

                    _stateManager.RequestStateChange<ConnectingState>();
                    break;
            }
        });
    }
}
