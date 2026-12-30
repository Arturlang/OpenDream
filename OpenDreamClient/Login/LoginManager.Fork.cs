using System.IO;
using System.Net;
using OpenDreamClient.Interface;
using OpenDreamClient.States.MainMenu;
using OpenDreamShared;
using Robust.Client;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Asynchronous;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.Network;
using Robust.Shared.Utility;
using SpaceWizards.Sodium;

namespace OpenDreamClient.Login;

/// <summary>Handles servers with auth.mode 3, which refuse us at first and then we rejoin with a login</summary>
public sealed partial class LoginManager {
    [Dependency] private IBaseClient _client = default!;
    [Dependency] private IClientNetManager _net = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private ITaskManager _taskManager = default!;
    [Dependency] private IDreamInterfaceManager _interface = default!;

    private sealed class Server {
        public required string Address;
        public required byte[] Key;
        public string User = string.Empty;
        public string? Token;
        /// <summary>Save the token to disk instead of only keeping it for this session</summary>
        public bool Stay;
    }

    private readonly Dictionary<string, Server> _servers = new();
    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.login");
    private ResPath? _loaded;

    /// <summary>What the player typed in the menu, used by the next connection attempt</summary>
    private (string User, string Password)? _typed;
    /// <summary>The login used by the current connection attempt</summary>
    private Server? _trying;
    private bool _joining;
    private bool _loginFileUsed;

    /// <summary>The server the menu is asking a login for, if any</summary>
    private Server? _asking;
    /// <summary>The server's key doesn't match the one we saved</summary>
    public bool KeyChanged { get; private set; }
    public bool Asking => _asking != null;
    public string AskedAddress => _asking?.Address ?? string.Empty;
    public string AskedUser => _asking?.User ?? string.Empty;
    public bool Stay { get; set; } = true;
    public string Fingerprint => _asking == null ? string.Empty : FingerprintOf(_asking.Key);
    public event Action? Changed;

    /// <summary>How many times we reconnected with a login, for tests</summary>
    public int Retries { get; private set; }

    public void Initialize() {
        _client.RunLevelChanged += (_, args) => {
            if (args.NewLevel == ClientRunLevel.Connecting && !_joining)
                _trying = null;
            if (args.NewLevel == ClientRunLevel.Connected)
                OnConnected();
        };
    }

    /// <summary>The name to show in the menu for this address</summary>
    public string LastName(string address) {
        var login = _cfg.GetCVar(OpenDreamCVars.LastLoginName);
        if (login.Length > 0 && address.Trim() == _cfg.GetCVar(OpenDreamCVars.LastConnectAddress))
            return login;
        return _cfg.GetCVar(Robust.Shared.CVars.PlayerName);
    }

    public bool IsLastLogin(string address, string user) =>
        user.Length > 0 && user == _cfg.GetCVar(OpenDreamCVars.LastLoginName) && address.Trim() == _cfg.GetCVar(OpenDreamCVars.LastConnectAddress);

    /// <summary>Saves what the menu shows next time. Done before connecting, so a crash can't lose it</summary>
    public void RememberJoin(string address, string name) {
        address = address.Trim();
        name = name.Trim();
        if (address.Length > 0)
            _cfg.SetCVar(OpenDreamCVars.LastConnectAddress, address);
        if (name.Length > 0)
            _cfg.SetCVar(Robust.Shared.CVars.PlayerName, name);
        _cfg.SetCVar(OpenDreamCVars.LastLoginName, string.Empty);
        _cfg.SaveToFile();
    }

    // Not saved as the player name because that is sent unencrypted
    private void RememberLogin(string user) {
        if (_cfg.GetCVar(OpenDreamCVars.LastLoginName) == user)
            return;

        _cfg.SetCVar(OpenDreamCVars.LastLoginName, user);
        _cfg.SaveToFile();
    }

    public static void MakePasswordBox(LineEdit box) => box.IsPassword = true;

    public bool JoinWithPassword(string user, string password, out string? problem) {
        problem = null;
        if (_asking == null || KeyChanged)
            return false;

        user = user.Trim();
        if (!NetLogin.IsUserValid(user))
            problem = "Invalid username.";
        else if (password.Length == 0)
            problem = "Enter your password.";
        else if (password.Length > NetLogin.MaxPasswordLength)
            problem = $"Password is too long (max {NetLogin.MaxPasswordLength} characters).";
        if (problem != null)
            return false;

        _typed = (user, password);
        _asking.User = user;
        _asking.Token = null;
        _asking.Stay = Stay;
        if (_servers.GetValueOrDefault(_asking.Address) == _asking)
            Save();
        Join(_asking);
        return true;
    }

    /// <summary>The user we have a saved login for on this server, if any</summary>
    public string? SavedUser(string address) {
        Load();
        return _servers.TryGetValue(address.Trim(), out var server) && server.Token != null ? server.User : null;
    }

    public void LogOut(string address) {
        if (SavedUser(address) == null)
            return;

        _servers[address.Trim()].Token = null;
        Save();
        Changed?.Invoke();
    }

    public void StopAsking() {
        _asking = null;
        KeyChanged = false;
        Changed?.Invoke();
    }

    /// <summary>Accepts the server's new key and drops the token saved for the old one</summary>
    public void TrustNewKey() {
        if (_asking == null || !KeyChanged)
            return;

        KeyChanged = false;
        _servers[_asking.Address] = _asking;
        Save();
        MainMenuState.ShowMessage("New key saved. Please log in.");
        Changed?.Invoke();
    }

    /// <returns>True if the connection failed because of the login and we dealt with it</returns>
    public bool HandleFailure(NetConnectFailArgs args) {
        var trying = _trying;
        _trying = null;
        var kind = args.Message.StringOf(NetLogin.RefusedKey);
        if (kind == null || args.Message.StringOf(NetLogin.ServerKeyKey) is not { } keyText || _net.LastServerEndPoint is not { } endPoint)
            return false;

        var key = new byte[32];
        if (!Convert.TryFromBase64String(keyText, key, out var length) || length != key.Length)
            return false;

        Load();
        var address = AddressOf(endPoint);
        var known = _servers.GetValueOrDefault(address);
        if ((known ?? trying) is { } before && !before.Key.AsSpan().SequenceEqual(key)) {
            _sawmill.Warning($"{address} has another login key ({FingerprintOf(key)}) than before ({FingerprintOf(before.Key)})");
            Ask(new Server { Address = address, Key = key, User = before.User }, true,
                "WARNING: This server's key has changed. It may be a fake server. Only continue if the host confirms the change.");
            return true;
        }

        var server = known ?? new Server { Address = address, Key = key, User = LastName(_cfg.GetCVar(OpenDreamCVars.LastConnectAddress)) };
        switch (kind) {
            case NetLogin.RefusedNeeded when trying == null && server.Token != null:
                Join(server);
                return true;
            case NetLogin.RefusedNeeded when trying == null && ReadLoginFile() is { } fromFile:
                _servers[address] = server;
                server.User = fromFile.User;
                server.Stay = Stay;
                _typed = fromFile;
                Join(server);
                return true;
            case NetLogin.RefusedNeeded:
                Ask(server, false, known == null
                    ? "This server requires you to log in. It's your first time here, so check the server key with the host if you can."
                    : "This server requires you to log in.");
                return true;
            case NetLogin.RefusedToken:
                server.Token = null;
                Save();
                Ask(server, false, args.Reason);
                return true;
            // The token may still be good, so don't make the player type their password again
            case NetLogin.RefusedOther when trying?.Token != null:
                StopAsking();
                _interface.StopRebootReconnect(joinFailed: true);
                MainMenuState.ShowMessage(args.Reason);
                return true;
            default:
                Ask(trying ?? server, false, args.Reason);
                return true;
        }
    }

    private void Ask(Server server, bool keyChanged, string message) {
        _asking = server;
        KeyChanged = keyChanged;
        _interface.StopRebootReconnect(joinFailed: true);
        MainMenuState.ShowMessage(message);
        Changed?.Invoke();
    }

    // Deferred because the failed attempt is still being cleaned up at this point
    private void Join(Server server) {
        RememberLogin(server.User);
        _taskManager.RunOnMainThread(() => {
            if (_client.RunLevel != ClientRunLevel.Initialize)
                return;

            _net.ClientLogin = new NetClientLogin {
                User = server.User, Password = _typed?.Password, Token = _typed == null ? server.Token : null, ServerKey = server.Key
            };
            _typed = null;
            _trying = server;
            Retries++;
            var colon = server.Address.LastIndexOf(':');
            _joining = true;
            _client.ConnectToServer(server.Address[..colon].Trim('[', ']'), ushort.Parse(server.Address[(colon + 1)..]));
            _joining = false;
        });
    }

    private void OnConnected() {
        var server = _trying;
        _trying = null;
        Load();
        if (server != null) {
            _asking = null;
            server.Token = _net.LoginToken ?? server.Token;
            _servers[server.Address] = server;
            Save();
            Changed?.Invoke();
            return;
        }

        // A fake server could skip the login so its key never gets checked
        if (_net.ServerChannel is { } channel && _servers.TryGetValue(AddressOf(channel.RemoteEndPoint), out var known)) {
            _sawmill.Warning($"{known.Address} asked for a login before and does not now: left");
            _taskManager.RunOnMainThread(() => {
                _client.DisconnectFromServer("No login asked");
                _servers.Remove(known.Address);
                Save();
                MainMenuState.ShowMessage("WARNING: This server no longer asks you to log in. It may be a fake server.");
            });
            return;
        }

        RememberLogin(string.Empty);
    }

    private (string User, string Password)? ReadLoginFile() {
        var name = _cfg.GetCVar(OpenDreamCVars.LoginFile);
        if (_loginFileUsed || name.Length == 0)
            return null;

        _loginFileUsed = true;
        var path = new ResPath(name).ToRootedPath();
        if (!_resources.UserData.Exists(path)) {
            _sawmill.Error($"opendream.login_file: no file {path} in the client's data folder");
            return null;
        }

        using var reader = _resources.UserData.OpenText(path);
        return reader.ReadLine() is { } user && reader.ReadLine() is { } password && NetLogin.IsUserValid(user)
            ? (user, password) : null;
    }

    private static string AddressOf(IPEndPoint endPoint) {
        var address = endPoint.Address.IsIPv4MappedToIPv6 ? endPoint.Address.MapToIPv4() : endPoint.Address;
        return new IPEndPoint(address, endPoint.Port).ToString();
    }

    private static string FingerprintOf(byte[] key) {
        var hex = Convert.ToHexString(CryptoGenericHashBlake2B.Hash(16, key, ReadOnlySpan<byte>.Empty)).ToLowerInvariant();
        var groups = new List<string>();
        for (var i = 0; i < hex.Length; i += 4)
            groups.Add(hex.Substring(i, 4));
        return string.Join(' ', groups);
    }

    private ResPath StorePath => new ResPath(_cfg.GetCVar(OpenDreamCVars.LoginStore)).ToRootedPath();

    // One server per line: address, key, user and token, separated by tabs
    private void Load() {
        if (_loaded == StorePath)
            return;

        _loaded = StorePath;
        _servers.Clear();
        if (!_resources.UserData.Exists(StorePath))
            return;

        using var reader = _resources.UserData.OpenText(StorePath);
        while (reader.ReadLine() is { } line) {
            var parts = line.Split('\t');
            var key = new byte[32];
            if (parts.Length < 4 || !Convert.TryFromBase64String(parts[1], key, out var length) || length != key.Length)
                continue;

            var token = parts[3].Length > 0 ? parts[3] : null;
            _servers[parts[0]] = new Server { Address = parts[0], Key = key, User = parts[2], Token = token, Stay = token != null };
        }
    }

    private void Save() {
        try {
            using var writer = _resources.UserData.OpenWriteText(StorePath);
            foreach (var server in _servers.Values) {
                var token = server.Stay && server.Token?.Contains('\t') is false && !server.Token.Contains('\n') ? server.Token : string.Empty;
                writer.WriteLine($"{server.Address}\t{Convert.ToBase64String(server.Key)}\t{server.User}\t{token}");
            }
        } catch (IOException e) {
            _sawmill.Error($"Cannot write {StorePath}: {e.Message}");
        }
    }
}
