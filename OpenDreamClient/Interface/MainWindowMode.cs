using Robust.Client.Graphics;
using Robust.Shared;
using Robust.Shared.Configuration;

namespace OpenDreamClient.Interface;

/// <summary>
/// The main window's mode (display.windowmode). The client config file is shared with SS14; under the launcher it is
/// the player's own SS14 file. The launcher build sets the mode as a default: a default is not written when the
/// config is saved, so the player's SS14 window mode is never changed (a mode the player saved stays in force).
/// </summary>
internal static class MainWindowMode {
    public static void Set(IConfigurationManager cfg, WindowMode mode) {
#if OD_STOCK_ENGINE
        cfg.OverrideDefault(CVars.DisplayWindowMode, (int)mode);
#else
        cfg.SetCVar(CVars.DisplayWindowMode, (int)mode);
#endif
    }
}
