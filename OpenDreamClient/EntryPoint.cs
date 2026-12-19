using System.Globalization;
using OpenDreamClient.Audio;
using OpenDreamClient.Interface;
using OpenDreamClient.Rendering;
using OpenDreamClient.Rendering.Particles;
using OpenDreamClient.Resources;
using OpenDreamClient.States;
using OpenDreamShared;
using OpenDreamShared.Network.Messages;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.WebView;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace OpenDreamClient;

public sealed partial class EntryPoint : GameClient {
    [Dependency] private IDreamInterfaceManager _dreamInterface = default!;
    [Dependency] private IDreamResourceManager _dreamResource = default!;
    [Dependency] private ILightManager _lightManager = default!;
    [Dependency] private IConfigurationManager _configurationManager = default!;
    [Dependency] private IClientNetManager _netManager = default!;
    [Dependency] private ParticlesManager _particleManager = default!;
    [Dependency] private IEntitySystemManager _entitySystemManager = default!;

    private const string IEUserAgent =
        "Mozilla/4.0 (compatible; MSIE 7.0; Windows NT 6.2; WOW64; Trident/7.0; .NET4.0C; .NET4.0E; .NET CLR 2.0.50727; .NET CLR 3.0.30729; .NET CLR 3.5.30729)";

    public override void PreInit() {
        var config = IoCManager.Resolve<IConfigurationManager>();

        // We share settings with other RT games, such as SS14. Start windowed: only the skin's is-fullscreen
        // (DreamInterfaceManager.SetMainFullscreen) makes the main window fullscreen.
        config.SetCVar(CVars.DisplayWindowMode, 0);

        config.SetCVar(CVars.RenderTileEdges, false);

        // Our pages come from a resource handler at http://127.0.0.1, so Chromium does not see them as loopback pages
        // and asks a Local Network Access permission (CEF shows no prompt: the request waits) for a localhost or LAN
        // address, e.g. tgui's storage iframe on a local webroot. A page from a real loopback server needs none.
        config.OverrideDefault(WCVars.WebLocalNetworkOrigins, "http://127.0.0.1");

        // Page work must not stall game frames. The engine reads this after PreInit.
        config.OverrideDefault(WCVars.WebCefThread, true);

        if (config.GetCVar(OpenDreamCVars.SpoofIEUserAgent)) {
            config.OverrideDefault(WCVars.WebUserAgentOverride, IEUserAgent);
        }
    }

    public override void Init() {
        IComponentFactory componentFactory = IoCManager.Resolve<IComponentFactory>();
        componentFactory.DoAutoRegistrations();

        ClientContentIoC.Register();

        // This needs to happen after all IoC registrations, but before IoC.BuildGraph();
        foreach (var callback in TestingCallbacks) {
            var cast = (ClientModuleTestingCallbacks)callback;
            cast.ClientBeforeIoC?.Invoke();
        }

        IoCManager.BuildGraph();
        IoCManager.InjectDependencies(this);

        _configurationManager.OverrideDefault(CVars.NetPredict, false);
        // Apply each game state when it comes, as BYOND. Robust's default kept 4 states (interp + buffer 2): a key moved
        // the mob ~270 ms later at 20 fps, 130 ms with this. OD glides atoms itself, so interp gave nothing.
        _configurationManager.OverrideDefault(CVars.NetInterp, false);
        _configurationManager.OverrideDefault(CVars.NetBufferSize, 0);
        // A tick with no state moved the clock on and the late state set it back: a slow glide was drawn 1 px back
        // now and then (MISC-18, client case slowball). The time of frames now does not go back.
        _configurationManager.OverrideDefault(CVars.NetMonotonicFrameTime, true);
        _configurationManager.OverrideDefault(CVars.ResAutoScaleEnabled, false); // Fixes weird scaling when sizing windows too small

        // DM worlds assume the client knows about everything BYOND would send it. Large
        // codebases keep tens of thousands of PVS-overridden entities (e.g. per-turf
        // lighting objects shown through vis_contents); at the engine's default budgets
        // (50 new/tick) that backlog takes tens of minutes to stream in, during which
        // in-view objects are starved out of the game state and nothing renders.
        // Not more: a /tg/ z change's 4096 new entities in one state took 30-125 ms to apply. Near chunks go first,
        // so the view fills in the first states and the rest in about a second.
        _configurationManager.OverrideDefault(CVars.NetPVSEntityBudget, 1024);
        _configurationManager.OverrideDefault(CVars.NetPVSEntityEnterBudget, 1024);
        // A movable moved to null (qdel) leaves the client only by the PVS leave message. At Robust's 75 leaves a
        // tick a /tg/ chunk edge (1642 leaves) held them a second: old beam segments stayed drawn (TG-16).
        _configurationManager.OverrideDefault(CVars.NetPVSEntityExitBudget, 8192);
        // The first states of a join compiled thousands of methods on the main thread (/tg/: 130-140 ms of JIT in each
        // of its first two frames): they are compiled on a background thread from the start
        _configurationManager.OverrideDefault(CVars.SysJitWarmup, true);

        IoCManager.Resolve<DreamUserInterfaceStateManager>().Initialize();

        componentFactory.GenerateNetIds();

        _dreamResource.Initialize();

        // Load localization. Needed for some engine texts, such as the ones in Robust ViewVariables.
        IoCManager.Resolve<ILocalizationManager>().LoadCulture(new CultureInfo("en-US"));

        IoCManager.Resolve<IClyde>().SetWindowTitle($"OpenDream {OpenDreamShared.BuildInfo.Commit}");
        Logger.GetSawmill("opendream").Info($"OpenDream client, commit {OpenDreamShared.BuildInfo.Commit}");
    }

    public override void PostInit() {
        _lightManager.Enabled = false;

        // In PostInit() since the engine stylesheet gets set in Init()
        var uimanager = IoCManager.Resolve<IUserInterfaceManager>();
        uimanager.Stylesheet = DreamStylesheet.Make();
        uimanager.MainViewport.Visible = false;

        _dreamInterface.Initialize();
        IoCManager.Resolve<IDreamSoundEngine>().Initialize();

        _netManager.RegisterNetMessage<MsgAllAppearances>(RxAllAppearances);

        if (_configurationManager.GetCVar(CVars.DisplayCompat))
            _dreamInterface.OpenAlert(
                "Compatibility Mode Warning",
                "You are using compatibility mode. Clicking in-game objects is not supported in this mode.",
                "Ok", null, null, null);
    }

    public override void Update(ModUpdateLevel level, FrameEventArgs frameEventArgs) {
        switch (level) {
            case ModUpdateLevel.FramePostEngine:
                _dreamInterface.FrameUpdate(frameEventArgs);
                _particleManager.FrameUpdate(frameEventArgs); //TODO remove when particles RT PR is merged
                break;
            case ModUpdateLevel.PostEngine:
                break;
        }
    }

    private void RxAllAppearances(MsgAllAppearances message) {
        if (!_entitySystemManager.TryGetEntitySystem<ClientAppearanceSystem>(out var clientAppearanceSystem)) {
            Logger.GetSawmill("opendream").Error("Received MsgAllAppearances before initializing entity systems");
            return;
        }

        clientAppearanceSystem.SetAllAppearances(message.AllAppearances);
    }
}
