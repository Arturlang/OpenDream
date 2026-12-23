using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenDreamRuntime.Login;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Procs.Native;
using OpenDreamShared;
using Robust.Shared.AuthLib;
using Robust.Shared.ContentPack;
using Robust.Shared.Network;

namespace OpenDreamRuntime;

// auth.mode 3 (Password): the engine asks CheckLogin() before a client gets a channel, and the game answers with
// world.od_login_hash() and world.od_login(). See docs/password-login.md.
public sealed partial class DreamManager {
    private const string LoginDeniedText = "Wrong user name or password.";
    private const string LoginTokenDeniedText = "Your saved login is no longer valid. Enter your password.";
    private const string LoginTooManyText = "Too many login attempts. Wait some minutes and try again.";
    private const string LoginTimeoutText = "The login took too long. Try again.";
    private const string LoginFaultText = "The server could not check the login. Tell its host.";
    private const int MaxKeyLength = 64;

    private sealed class PendingLogin(NetLoginRequest request) {
        public readonly NetLoginRequest Request = request;
        public bool PasswordFits, NoAccount, NewHashMade, Retry;
    }

    private readonly LoginLimiter _loginLimiter = new();
    private readonly Dictionary<int, PendingLogin> _pendingLogins = new();
    private int _lastLoginId;

    /// <summary>False with a reason when logins are on (auth.mode 3) and cannot work: the server must not start</summary>
    private bool SetUpLogins([NotNullWhen(false)] out string? error) {
        error = null;
        if (_netManager.Auth != AuthMode.Password) {
            if (GameChecksLogins())
                _sawmill.Warning($"The game checks logins (world.od_login), but auth.mode is {(int)_netManager.Auth}: " +
                                 "no one has to log in. Set mode = 3 under [auth] in server_config.toml to use it.");
            return true;
        }

        if (!GameChecksLogins()) {
            error = "auth.mode is 3 (user name and password), but the game defines neither world.od_login_hash() nor " +
                    "world.od_login(), so no one could join. Define them, or set another mode under [auth].";
            return false;
        }

        var path = _config.GetCVar(OpenDreamCVars.LoginKeyFile);
        try {
            if (path.Length == 0) {
                path = Path.Combine(IoCManager.Resolve<IResourceManager>().UserData.RootDir ??
                                    throw new IOException("the server has no data folder"), LoginKey.FileName);
            }

            var key = LoginKey.LoadOrCreate(path);
            _netManager.SetCryptoKeys(key.Public, key.Secret);
            LoginHash.Prepare();
        } catch (Exception e) {
            error = $"auth.mode is 3, but the login key {path} cannot be used: {e.Message}";
            return false;
        }

        _netManager.LoginCallback = CheckLogin;
        _sawmill.Info($"Players log in with a user name and a password; the server's login key is {path}");
        return true;
    }

    private bool GameChecksLogins() {
        foreach (var name in new[] { "od_login_hash", "od_login" }) {
            if (WorldInstance.TryGetProc(name, out var proc) && proc.SuperProc != null)
                return true;
        }

        return false;
    }

    private async Task<NetLoginResult> CheckLogin(NetLoginRequest request) {
        var now = _gameTiming.RealTime;
        var source = LoginLimiter.Source(request.RemoteEndPoint.Address);
        var window = TimeSpan.FromSeconds(_config.GetCVar(OpenDreamCVars.LoginWindow));
        if (!_loginLimiter.TryAdd(source, now, _config.GetCVar(OpenDreamCVars.LoginAttempts), window)) {
            _sawmill.Info($"Login from {source} refused: too many attempts");
            return NetLoginResult.DenyOther(LoginTooManyText);
        }

        var done = new TaskCompletionSource<NetLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var awake = KeepAwake();
        var id = ++_lastLoginId;
        var pending = new PendingLogin(request);
        _pendingLogins.Add(id, pending);
        _taskManager.RunOnMainThread(() => RunLogin(id, done));
        try {
            var timeout = Task.Delay(TimeSpan.FromSeconds(_config.GetCVar(OpenDreamCVars.LoginTimeout)));
            if (await Task.WhenAny(done.Task, timeout) != done.Task) {
                _sawmill.Warning($"Login of {request.User} ({source}): the game did not answer in time");
                return NetLoginResult.DenyOther(LoginTimeoutText);
            }

            var result = await done.Task;
            if (result.UserName != null || pending.Retry)
                _loginLimiter.Forgive(source, now);
            _sawmill.Info(result.UserName != null
                ? $"Login of {request.User} ({source}): in as {result.UserName}"
                : $"Login of {request.User} ({source}): refused");
            return result;
        } finally {
            _pendingLogins.Remove(id);
        }
    }

    private void RunLogin(int id, TaskCompletionSource<NetLoginResult> done) {
        if (!Initialized || WorldInstance == null || WorldInstance.Deleted || !GameChecksLogins() ||
            !_pendingLogins.TryGetValue(id, out var pending)) {
            done.TrySetResult(NetLoginResult.DenyOther(LoginFaultText));
            return;
        }

        DreamThread.Run("Login", async state => {
            try {
                done.TrySetResult(await AskGame(state, id, pending));
            } catch (Exception e) {
                _sawmill.Error($"The login check failed: {e}");
            } finally {
                // Also after a runtime error in the game's proc: no one gets in by it
                done.TrySetResult(NetLoginResult.DenyOther(LoginFaultText));
            }

            return DreamValue.Null;
        }).Dispose();
    }

    private async Task<NetLoginResult> AskGame(AsyncNativeProc.AsyncNativeProcState state, int id, PendingLogin pending) {
        var request = pending.Request;
        var key = new DreamValue(request.User);
        var address = new DreamValue(request.RemoteEndPoint.Address.ToString());
        var computerId = new DreamValue(DreamObjectClient.ComputerIdOf(request.User));
        var hashIsOld = false;

        if (request.Proof != null) {
            string? hash;
            using (var stored = await state.Call(WorldInstance.GetProc("od_login_hash"), WorldInstance, null, key, address, computerId)) {
                // Null after a runtime error is not "no account": a first password could replace the real one
                if (state.Thread.RuntimeErrors > 0)
                    return NetLoginResult.DenyOther(LoginFaultText);
                if (!stored.TryGetValueAsString(out hash) && !stored.IsNull || hash != null && !LoginHash.IsHash(hash)) {
                    _sawmill.Error("world.od_login_hash() must return null or a hash that login.new_hash() or --login-hash made");
                    return NetLoginResult.DenyOther(LoginFaultText);
                }
            }

            pending.NoAccount = hash == null;
            pending.PasswordFits = await LoginHash.VerifyAsync(hash, request.Proof);
            hashIsOld = pending.PasswordFits && LoginHash.IsOld(hash!);
        }

        if (!_objectTree.TryGetTreeEntry("/datum/od_login", out var type))
            throw new InvalidOperationException("No /datum/od_login");
        var login = _objectTree.CreateObject(type);
        login.SetVariable("key", key);
        login.SetVariable("address", address);
        login.SetVariable("computer_id", computerId);
        login.SetVariable("password_ok", new DreamValue(pending.PasswordFits ? 1 : 0));
        login.SetVariable("hash_is_old", new DreamValue(hashIsOld ? 1 : 0));
        login.SetVariable("token", request.Token != null ? new DreamValue(request.Token) : DreamValue.Null);
        login.SetVariable("__id", new DreamValue(id));
        using var loginValue = new DreamValue(login);
        using var answer = await state.Call(WorldInstance.GetProc("od_login"), WorldInstance, null, loginValue);
        if (answer.IsNull && state.Thread.RuntimeErrors > 0)
            return NetLoginResult.DenyOther(LoginFaultText);
        return ReadLoginAnswer(answer, pending);
    }

    private NetLoginResult ReadLoginAnswer(DreamValue answer, PendingLogin pending) {
        var request = pending.Request;
        string? key = null, token = null, message = null;
        if (answer.TryGetValueAsString(out var text)) {
            key = text;
        } else if (answer.TryGetValueAsDreamList(out var list)) {
            key = TextOf(list, "key");
            token = TextOf(list, "token");
            message = TextOf(list, "message") ?? TextOf(list, "desc");
            using var retry = list.GetValue(new DreamValue("retry"));
            pending.Retry = key == null && retry.IsTruthy();
        } else if (answer.TryGetValueAsFloat(out var number) && number != 0) {
            key = request.User;
            if (!UsernameHelpers.IsNameValid(key, out _)) {
                _sawmill.Warning($"world.od_login() accepted \"{key}\" as it is, but that is no valid key: return the key as text");
                key = null;
            }
        }

        if (pending.Retry)
            return NetLoginResult.DenyOther(message ?? LoginFaultText);

        if (string.IsNullOrWhiteSpace(key))
            return NetLoginResult.DenyLogin(message ?? (request.Token != null ? LoginTokenDeniedText : LoginDeniedText));

        // The check is the engine's: a game cannot let a wrong password in by mistake. A user with no account yet
        // gets in when the game made the first hash of the password.
        if (request.Proof != null && !pending.PasswordFits && !(pending.NoAccount && pending.NewHashMade)) {
            _sawmill.Warning($"world.od_login() accepted {request.User} with a wrong password: refused. Return null when login.password_ok is 0.");
            return NetLoginResult.DenyLogin(LoginDeniedText);
        }

        key = key.Trim();
        var ckey = DreamProcNativeHelpers.Ckey(key);
        if (ckey.Length == 0 || key.Length > MaxKeyLength || key.AsSpan().ContainsAnyInRange('\0', '\x1f')) {
            _sawmill.Error("world.od_login() gave a key with no letters or digits, or one that is too long");
            return NetLoginResult.DenyOther(LoginFaultText);
        }

        if (token is { Length: > NetLogin.MaxTokenLength }) {
            _sawmill.Error($"world.od_login() gave a token of over {NetLogin.MaxTokenLength} characters: not sent");
            token = null;
        }

        return NetLoginResult.Accept(key, UserIdOfKey(ckey), token);
    }

    private static string? TextOf(DreamList list, string name) {
        using var value = list.GetValue(new DreamValue(name));
        return value.TryGetValueAsString(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;
    }

    /// <summary>The same for a ckey each time, also after a restart: a second login with it takes the place of the first</summary>
    public static NetUserId UserIdOfKey(string ckey) {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes("OpenDream login " + ckey)).AsSpan(0, 16);
        bytes[6] = (byte)(bytes[6] & 0x0F | 0x80); // UUID version 8, big endian
        bytes[8] = (byte)(bytes[8] & 0x3F | 0x80);
        return new NetUserId(new Guid(bytes, bigEndian: true));
    }

    /// <summary>login.new_hash(): null when no login with that id waits, for a token, and for a wrong password</summary>
    public async Task<string?> MakeNewLoginHash(int id) {
        if (!_pendingLogins.TryGetValue(id, out var pending) || pending.Request.Proof is not { } proof ||
            !(pending.PasswordFits || pending.NoAccount))
            return null;

        var hash = await LoginHash.MakeAsync(proof);
        pending.NewHashMade = true;
        return hash;
    }
}
