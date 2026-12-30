using OpenDreamShared;
using Robust.Shared.Configuration;

namespace OpenDreamClient.Login;

// This part is also in the launcher build
public sealed partial class LoginManager {
    [Dependency] private IConfigurationManager _cfg = default!;

    /// <summary>The name the menu fills in for this address</summary>
    public string LastName(string address) {
        var login = _cfg.GetCVar(OpenDreamCVars.LastLoginName);
        if (login.Length > 0 && address.Trim() == _cfg.GetCVar(OpenDreamCVars.LastConnectAddress))
            return login;
        return _cfg.GetCVar(Robust.Shared.CVars.PlayerName);
    }

    public bool IsLastLogin(string address, string user) =>
        user.Length > 0 && user == _cfg.GetCVar(OpenDreamCVars.LastLoginName) && address.Trim() == _cfg.GetCVar(OpenDreamCVars.LastConnectAddress);

    /// <summary>Remembers the address and name for the menu. Called before connecting, so a crash can't lose them.</summary>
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
}
