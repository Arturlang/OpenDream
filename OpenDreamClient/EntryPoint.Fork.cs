using Robust.Client.WebView;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Serialization;

namespace OpenDreamClient;

/// <summary>Defaults of cvars only our engine fork has (the launcher build leaves this file out)</summary>
public sealed partial class EntryPoint {
    partial void PreInitForkCVars(IConfigurationManager config) {
        // Our pages come from a resource handler at http://127.0.0.1, so Chromium does not see them as loopback pages
        // and asks a Local Network Access permission (CEF shows no prompt: the request waits) for a localhost or LAN
        // address, e.g. tgui's storage iframe on a local webroot. A page from a real loopback server needs none.
        config.OverrideDefault(WCVars.WebLocalNetworkOrigins, "http://127.0.0.1");

        // Page work must not stall game frames. The engine reads this after PreInit.
        config.OverrideDefault(WCVars.WebCefThread, true);
    }

    partial void InitForkCVars(IConfigurationManager config) {
        // A tick with no state moved the clock on and the late state set it back: a slow glide was drawn 1 px back
        // now and then (MISC-18, client case slowball). The time of frames now does not go back.
        config.OverrideDefault(CVars.NetMonotonicFrameTime, true);
        // The first states of a join compiled thousands of methods on the main thread (/tg/: 130-140 ms of JIT in each
        // of its first two frames): they are compiled on a background thread from the start
        config.OverrideDefault(CVars.SysJitWarmup, true);
    }

    partial void TellServersBuild() {
        var types = IoCManager.Resolve<IRobustSerializer>().GetSerializableTypesHashString();
        _netManager.ClientBuild = OpenDreamShared.BuildInfo.Handshake(OpenDreamShared.BuildInfo.Name, types);
    }
}
