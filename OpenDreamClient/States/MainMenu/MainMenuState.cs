using System.Text.RegularExpressions;
using Robust.Client;
using Robust.Client.ResourceManagement;
using Robust.Client.State;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared;
using Robust.Shared.AuthLib;
using Robust.Shared.Configuration;
using Robust.Shared.Network;
using Robust.Shared.Utility;

namespace OpenDreamClient.States.MainMenu;

public sealed partial class MainMenuState : State {
    [Dependency] private IUserInterfaceManager _userInterfaceManager = default!;
    [Dependency] private IBaseClient _client = default!;
    [Dependency] private IClientNetManager _netManager = default!;
    [Dependency] private IResourceCache _resourceCache = default!;
    [Dependency] private IConfigurationManager _configurationManager = default!;
    [Dependency] private IGameController _controllerProxy = default!;
    [Dependency] private Login.LoginManager _login = default!;

    private MainMenuControl _mainMenuControl = default!;
    private bool _isConnecting;

    // ReSharper disable once InconsistentNaming
    private static readonly Regex IPv6Regex = new(@"\[(.*:.*:.*)](?::(\d+))?");

    private static MainMenuState? _shown;

    /// <summary>
    /// Why the last join failed or the connection ended (a ban's text), shown in the menu itself; null when there is
    /// none. Not a popup window: a window stayed drawn over the game after the next join. Cleared when a join starts.
    /// </summary>
    public static string? LastMessage { get; private set; }

    public static void ShowMessage(string text) {
        LastMessage = text;
        _shown?._mainMenuControl.SetMessage(text);
    }

    public static void ClearMessage() {
        LastMessage = null;
        _shown?._mainMenuControl.SetMessage(null);
    }

    protected override void Startup() {
        _mainMenuControl = new MainMenuControl(_resourceCache, _configurationManager);
        _userInterfaceManager.StateRoot.AddChild(_mainMenuControl);
        _shown = this;
        _mainMenuControl.SetMessage(LastMessage);

        _mainMenuControl.QuitButton.OnPressed += QuitButtonPressed;
        _mainMenuControl.ConnectButton.OnPressed += ConnectButtonPressed;
        _mainMenuControl.AddressBox.OnTextEntered += AddressBoxEntered;
        _mainMenuControl.UserNameBox.OnTextChanged += UsernameBoxChanged;

        _mainMenuControl.AddressBox.OnTextChanged += AddressBoxChanged;
        _mainMenuControl.PasswordBox.OnTextEntered += _ => ConnectButtonPressed(null);
        _mainMenuControl.StayButton.OnPressed += _ => {
            _login.Stay = !_login.Stay;
            _mainMenuControl.ShowStay(_login.Stay);
        };
        _mainMenuControl.TrustButton.OnPressed += _ => _login.TrustNewKey();
        _mainMenuControl.LogOutButton.OnPressed += _ => _login.LogOut(_mainMenuControl.AddressBox.Text);

        _client.RunLevelChanged += RunLevelChanged;
        _login.Changed += ShowLogin;
        ShowLogin();
    }

    protected override void Shutdown() {
        if (_shown == this)
            _shown = null;
        _client.RunLevelChanged -= RunLevelChanged;
        _login.Changed -= ShowLogin;
        _netManager.ConnectFailed -= _onConnectFailed;

        _mainMenuControl.Orphan();
    }

    private void ShowLogin() {
        _mainMenuControl.ShowLogin(_login);
        if (_login is { Asking: true, KeyChanged: false })
            _mainMenuControl.PasswordBox.GrabKeyboardFocus();
    }

    // The login was for the old address
    private void AddressBoxChanged(LineEdit.LineEditEventArgs args) {
        if (_login.Asking && args.Text.Trim() != _login.AskedAddress)
            _login.StopAsking();
        _mainMenuControl.ShowLogOut(_login);
    }

    private void UsernameBoxChanged(LineEdit.LineEditEventArgs args) {
        if (_login.Asking) // Login names don't have to be valid player names
            return;

        _configurationManager.SetCVar(CVars.PlayerName, _mainMenuControl.UserNameBox.Text);
    }

    private void RunLevelChanged(object? obj, RunLevelChangedEventArgs args) {
        if (args.NewLevel == ClientRunLevel.Initialize) {
            _setConnectingState(false);
            _netManager.ConnectFailed -= _onConnectFailed;
        }
    }

    /// <summary>Test probe: the address field</summary>
    public string TestAddress => _mainMenuControl.AddressBox.Text;

    /// <summary>Test probe: type an address and connect, as the Connect button does</summary>
    public void TestConnect(string address) {
        _mainMenuControl.AddressBox.Text = address;
        TryConnect(address);
    }

    /// <summary>Test probe: log in through the menu</summary>
    public void TestLogin(string user, string password) {
        _mainMenuControl.UserNameBox.Text = user;
        _mainMenuControl.PasswordBox.Text = password;
        ConnectButtonPressed(null);
    }

    public List<string> TestOverflow() => _mainMenuControl.TestOverflow();

    private void QuitButtonPressed(BaseButton.ButtonEventArgs args) {
        _controllerProxy.Shutdown();
    }

    private void ConnectButtonPressed(BaseButton.ButtonEventArgs? args) {
        if (_login.Asking) {
            if (_isConnecting)
                return;
            if (_login.JoinWithPassword(_mainMenuControl.UserNameBox.Text, _mainMenuControl.PasswordBox.Text, out var problem))
                _setConnectingState(true);
            else if (problem != null)
                ShowMessage(problem);
            return;
        }

        var input = _mainMenuControl.AddressBox;
        TryConnect(input.Text);
    }

    private void AddressBoxEntered(LineEdit.LineEditEventArgs args) {
        if (_isConnecting) {
            return;
        }

        if (_login.Asking) {
            ConnectButtonPressed(null);
            return;
        }

        TryConnect(args.Text);
    }

    private void TryConnect(string address) {
        var inputName = _mainMenuControl.UserNameBox.Text.Trim();
        if (!UsernameHelpers.IsNameValid(inputName, out var reason)) {
            var invalidReason = Loc.GetString(reason.ToText());
            _userInterfaceManager.Popup(
                Loc.GetString("main-menu-invalid-username-with-reason", ("invalidReason", invalidReason)),
                Loc.GetString("main-menu-invalid-username"));
            return;
        }

        var configName = _configurationManager.GetCVar(CVars.PlayerName);
        if (_mainMenuControl.UserNameBox.Text != configName) {
            _configurationManager.SetCVar(CVars.PlayerName, inputName);
            _configurationManager.SaveToFile();
        }

        _setConnectingState(true);
        _netManager.ConnectFailed += _onConnectFailed;
        try {
            ParseAddress(address, out var ip, out var port);
            // MISC-55: the screen shows this address next time
            var trimmed = address.Trim();
            if (_configurationManager.GetCVar(OpenDreamShared.OpenDreamCVars.LastConnectAddress) != trimmed) {
                _configurationManager.SetCVar(OpenDreamShared.OpenDreamCVars.LastConnectAddress, trimmed);
                _configurationManager.SaveToFile();
            }
            _client.ConnectToServer(ip, port);
        } catch (ArgumentException e) {
            _userInterfaceManager.Popup($"Unable to connect: {e.Message}", "Connection error.");
            Logger.GetSawmill("opendream").Warning(e.ToString());
            _netManager.ConnectFailed -= _onConnectFailed;
            _setConnectingState(false);
        }
    }

    private void ParseAddress(string address, out string ip, out ushort port) {
        var match6 = IPv6Regex.Match(address);
        if (match6 != Match.Empty) {
            ip = match6.Groups[1].Value;
            if (!match6.Groups[2].Success) {
                port = _client.DefaultPort;
            } else if (!ushort.TryParse(match6.Groups[2].Value, out port)) {
                throw new ArgumentException("Not a valid port.");
            }

            return;
        }

        // See if the IP includes a port.
        var split = address.Split(':');
        ip = address;
        port = _client.DefaultPort;
        if (split.Length > 2) {
            throw new ArgumentException("Not a valid Address.");
        }

        // IP:port format.
        if (split.Length == 2) {
            ip = split[0];
            if (!ushort.TryParse(split[1], out port)) {
                throw new ArgumentException("Not a valid port.");
            }
        }
    }


    // The popup comes from DreamUserInterfaceStateManager (for joins from the command line too)
    private void _onConnectFailed(object? _, NetConnectFailArgs args) {
        _netManager.ConnectFailed -= _onConnectFailed;
        _setConnectingState(false);
    }

    private void _setConnectingState(bool state) {
        _isConnecting = state;
        _mainMenuControl.ConnectButton.Disabled = state;
    }
}
