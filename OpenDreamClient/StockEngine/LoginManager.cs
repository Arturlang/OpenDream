using Robust.Client.UserInterface.Controls;
using Robust.Shared.Network;

namespace OpenDreamClient.Login;

/// <summary>
/// Stub for the official engine, which doesn't support auth.mode 3. The main menu just shows the server's refusal.
/// </summary>
public sealed partial class LoginManager {
    public bool KeyChanged => false;
    public bool Asking => false;
    public string AskedAddress => string.Empty;
    public string AskedUser => string.Empty;
    public string Fingerprint => string.Empty;
    public bool Stay { get; set; }

    public event Action? Changed {
        add { }
        remove { }
    }

    public void Initialize() { }
    public static void MakePasswordBox(LineEdit box) { }
    public string? SavedUser(string address) => null;
    public void LogOut(string address) { }
    public void StopAsking() { }
    public void TrustNewKey() { }
    public bool HandleFailure(NetConnectFailArgs args) => false;

    public bool JoinWithPassword(string user, string password, out string? problem) {
        problem = null;
        return false;
    }
}
