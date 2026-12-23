using Robust.Client.UserInterface.Controls;
using Robust.Shared.Network;

namespace OpenDreamClient.Login;

/// <summary>
/// The official engine has no auth.mode 3 (user name and password): such a server refuses the join with a reason,
/// which the main menu shows as any other.
/// </summary>
public sealed class LoginManager {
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
