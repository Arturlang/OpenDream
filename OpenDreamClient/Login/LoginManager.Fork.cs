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

/// <summary>
/// Joins servers that ask for a user name and a password (auth.mode 3). The first connection of each join brings no
/// login: such a server refuses it and names its key, and this then joins again with the saved token, or the main menu
/// asks the player. The key and the token of each server are kept; the password never is.
/// </summary>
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
        /// <summary>The token goes into the file, not only into this run's memory</summary>
        public bool Stay;
    }

    private readonly Dictionary<string, Server> _servers = new();
    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.login");
    private ResPath? _loaded;

    /// <summary>What the player typed in the menu, for the connection that starts now</summary>
    private (string User, string Password)? _typed;
    /// <summary>The login that the running connection attempt brings</summary>
    private Server? _trying;
    private bool _joining;
    private bool _loginFileUsed;

    /// <summary>The server whose login the menu shows; null: no password box</summary>
    private Server? _asking;
    /// <summary>Its key is not the one kept for it</summary>
    public bool KeyChanged { get; private set; }
    public bool Asking => _asking != null;
    public string AskedAddress => _asking?.Address ?? string.Empty;
    public string AskedUser => _asking?.User ?? string.Empty;
    public bool Stay { get; set; } = true;
    public string Fingerprint => _asking == null ? string.Empty : FingerprintOf(_asking.Key);
    public event Action? Changed;

    /// <summary>For tests: joins started again with a login</summary>
    public int Retries { get; private set; }

    public void Initialize() {
        _client.RunLevelChanged += (_, args) => {
            if (args.NewLevel == ClientRunLevel.Connecting && !_joining)
                _trying = null;
            if (args.NewLevel == ClientRunLevel.Connected)
                OnConnected();
        };
    }

    public static void MakePasswordBox(LineEdit box) => box.IsPassword = true;

    /// <summary>The menu joins the asked server with what the player typed</summary>
    public bool JoinWithPassword(string user, string password, out string? problem) {
        problem = null;
        if (_asking == null || KeyChanged)
            return false;

        user = user.Trim();
        if (!NetLogin.IsUserValid(user))
            problem = "This is no valid user name.";
        else if (password.Length == 0)
            problem = "Enter your password.";
        else if (password.Length > NetLogin.MaxPasswordLength)
            problem = $"A password has at most {NetLogin.MaxPasswordLength} characters.";
        if (problem != null)
            return false;

        _typed = (user, password);
        _asking.User = user;
        _asking.Token = null;
        _asking.Stay = Stay;
        Join(_asking);
        return true;
    }

    /// <summary>The user a join of this address logs in as with no question; null: none</summary>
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

    /// <summary>The player joins another address, or looks at the menu again</summary>
    public void StopAsking() {
        _asking = null;
        KeyChanged = false;
        Changed?.Invoke();
    }

    /// <summary>The player accepts the server's new key. The old token was for the old key: forgotten</summary>
    public void TrustNewKey() {
        if (_asking == null || !KeyChanged)
            return;

        KeyChanged = false;
        _servers[_asking.Address] = _asking;
        Save();
        MainMenuState.ShowMessage("Log in to this server.");
        Changed?.Invoke();
    }

    /// <summary>A failed connection. True: it was about the login, and this deals with it</summary>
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
                "WARNING: this server is not the one you logged in to before: its key is another. Someone may pretend " +
                "to be the server to get your login. Go on only if the server's host says that the key was changed.");
            return true;
        }

        var server = known ?? new Server { Address = address, Key = key, User = _cfg.GetCVar(Robust.Shared.CVars.PlayerName) };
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
                    ? "This server asks for a user name and a password. You are here for the first time: compare its key with its host's if you can."
                    : "This server asks for a user name and a password.");
                return true;
            case NetLogin.RefusedToken:
                server.Token = null;
                Save();
                Ask(server, false, args.Reason);
                return true;
            // The token may still be good, so don't make the player type their password again
            case NetLogin.RefusedOther when trying?.Token != null:
                StopAsking();
                _interface.StopRebootReconnect();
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
        _interface.StopRebootReconnect();
        MainMenuState.ShowMessage(message);
        Changed?.Invoke();
    }

    // The failed attempt is still being cleaned up when this is called
    private void Join(Server server) {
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

        // A false server could leave the login out, so that nobody looks at its key
        if (_net.ServerChannel is { } channel && _servers.TryGetValue(AddressOf(channel.RemoteEndPoint), out var known)) {
            _sawmill.Warning($"{known.Address} asked for a login before and does not now: left");
            _taskManager.RunOnMainThread(() => {
                _client.DisconnectFromServer("No login asked");
                _servers.Remove(known.Address);
                Save();
                MainMenuState.ShowMessage("WARNING: this server asked for a login before and does not now. Someone may " +
                    "pretend to be the server. To join it all the same, connect again.");
            });
        }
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

    // A line for each server: address, key, user, token (or nothing), with tabs between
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
