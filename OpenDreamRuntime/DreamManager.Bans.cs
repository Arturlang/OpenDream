using System.Threading.Tasks;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;
using Robust.Shared.Network;

namespace OpenDreamRuntime;

public sealed partial class DreamManager {
    /// <summary>Shown to a denied player when IsBanned() gives no "message" or "desc"</summary>
    public const string BannedText = "You are banned from this world.";

    /// <summary>
    /// BYOND: world.IsBanned(key, address, computer_id, type) when a player connects, before the client is made and
    /// before client/New(). A true result denies the login, unless it is a list with "Login" true. A proc that sleeps
    /// holds only this connection: the handshake waits, the ticks go on.
    /// </summary>
    private async Task OnConnecting(NetConnectingArgs args) {
        await _gameLoaded.Task;
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var key = args.UserName;
        var address = args.IP.Address.ToString();
        _taskManager.RunOnMainThread(() => CheckBan(key, address, done));
        using var awake = KeepAwake();
        var deny = await done.Task;
        if (deny != null)
            args.Deny(deny);
    }

    private void CheckBan(string key, string address, TaskCompletionSource<string?> done) {
        // Not running a world (no json, or shutting down): nothing to ask
        if (!Initialized || WorldInstance == null || WorldInstance.Deleted || !WorldInstance.TryGetProc("IsBanned", out var isBanned)) {
            done.TrySetResult(null);
            return;
        }

        DreamThread.Run("IsBanned", async state => {
            try {
                using var result = await state.Call(isBanned, WorldInstance, null, new DreamValue(key),
                    new DreamValue(address), new DreamValue(DreamObjectClient.ComputerIdOf(key)), new DreamValue("seeker"));
                var deny = DenyText(result);
                if (deny != null)
                    _sawmill.Info($"world.IsBanned() denied {key} ({address}): {deny}");
                done.TrySetResult(deny);
            } catch (Exception e) {
                _sawmill.Error($"world.IsBanned() for {key}: {e}");
            } finally {
                // A runtime error in the proc: let them in (as a null result)
                done.TrySetResult(null);
            }

            return DreamValue.Null;
        }).Dispose();
    }

    /// <summary>The text a denied player sees; null when the login is allowed</summary>
    private static string? DenyText(DreamValue result) {
        if (!result.IsTruthy())
            return null;
        if (!result.TryGetValueAsDreamList(out var list))
            return BannedText;

        using (var login = list.GetValue(new DreamValue("Login"))) {
            if (login.IsTruthy())
                return null;
        }

        // The reference names "message"; /tg/ and its forks put the player's text in "desc". "reason" is for the host.
        foreach (var name in new[] { "message", "desc" }) {
            using var text = list.GetValue(new DreamValue(name));
            if (text.TryGetValueAsString(out var s) && !string.IsNullOrWhiteSpace(s))
                return s.Trim();
        }

        return BannedText;
    }
}
