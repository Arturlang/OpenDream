using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs.DebugAdapter;
using OpenDreamShared;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.Timing;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Robust.Shared.GameObjects;

[module: System.Runtime.CompilerServices.SkipLocalsInit]

namespace OpenDreamRuntime {
    public sealed partial class EntryPoint : GameServer {
        [Dependency] private IEntitySystemManager _entitySystemManager = default!;
        [Dependency] private DreamManager _dreamManager = default!;
        [Dependency] private IConfigurationManager _configManager = default!;
        [Dependency] private IPrototypeManager _prototypeManager = default!;
        [Dependency] private IDreamDebugManager _debugManager = default!;
        [Dependency] private ServerInfoManager _serverInfoManager = default!;

        private ServerVerbSystem? _serverVerbSystem;
        private string? _testStartFile; // see OpenDreamCVars.TestStartFile

        /// <summary>
        /// Says out loud whether this server was built with optimisations. A server built
        /// in the Debug configuration runs roughly four and a half times slower than one
        /// built in Tools - a full Bubberstation init went from 363 seconds to 81, which
        /// is BYOND's own time - and nothing else about it looks wrong, so it is worth
        /// one line at startup rather than an afternoon with a profiler.
        ///
        /// It reflects on the loaded assemblies rather than checking #if DEBUG, because
        /// the case that actually happens is a mismatch: a plain `dotnet build` defaults
        /// to Debug and overwrites part of an otherwise optimised bin.
        /// </summary>
        private static void LogBuildConfiguration() {
            var sawmill = Logger.GetSawmill("opendream");
            sawmill.Info($"OpenDream server {BuildInfo.Version}, commit {BuildInfo.Commit}");
            var unoptimised = new List<string>();

            foreach (var assembly in new[] {typeof(EntryPoint).Assembly, typeof(IEntityManager).Assembly}) {
                var debuggable = assembly.GetCustomAttribute<DebuggableAttribute>();
                if (debuggable?.IsJITOptimizerDisabled == true)
                    unoptimised.Add(assembly.GetName().Name ?? "<unknown>");
            }

            if (unoptimised.Count == 0) {
                sawmill.Info("Build: optimised.");
                return;
            }

            sawmill.Warning(
                $"Build: UNOPTIMISED ({string.Join(", ", unoptimised)}). This is a Debug build and " +
                "will run several times slower than a Tools or Release one. Rebuild with " +
                "\"dotnet build OpenDreamServer -c Tools\" or ./build.ps1 - a plain \"dotnet build\" " +
                "defaults to Debug.");
        }

        public override void Init() {
            LogBuildConfiguration();

            IComponentFactory componentFactory = IoCManager.Resolve<IComponentFactory>();
            componentFactory.DoAutoRegistrations();

            ServerContentIoC.Register();

            // This needs to happen after all IoC registrations, but before IoC.BuildGraph();
            foreach (var callback in TestingCallbacks) {
                var cast = (ServerModuleTestingCallbacks) callback;
                cast.ServerBeforeIoC?.Invoke();
            }

            IoCManager.BuildGraph();
            IoCManager.InjectDependencies(this);
            componentFactory.GenerateNetIds();

            _configManager.OverrideDefault(CVars.NetLogLateMsg, false); // Disable since disabling prediction causes timing errors otherwise.
            _configManager.OverrideDefault(CVars.GameAutoPauseEmpty, false); // DreamObjectWorld sets this appropriately but we need to keep it disabled til then or it won't be reached
            _configManager.OverrideDefault(CVars.DiscordRichPresenceSecondIconId, "opendream");
            // BYOND's 3D sounds fall off as falloff / distance past the falloff distance (inverse, clamped)
            _configManager.OverrideDefault(CVars.AudioAttenuation, (int)Robust.Shared.Audio.Attenuation.InverseDistanceClamped);
            // BYOND has no limit on joins again. The engine's 3 a minute (one forgotten each minute) blocked the
            // fourth Reconnect for minutes. Now 30, one forgotten each 10 s.
            _configManager.OverrideDefault(CVars.NetMaxRapidConnections, 30);
            _configManager.OverrideDefault(CVars.NetRapidConnectionWindow, 10.0);
            // Each z-level is a grid for all of the round: a ship level with no tiles yet (or docked) stays
            _configManager.OverrideDefault(CVars.GameDeleteEmptyGrids, false);
            // Like BYOND, a slow tick delays the next ones. Catching up made walking mobs take two steps with no input in
            // between.
            _configManager.OverrideDefault(CVars.GameMaxQueuedTicks, 1);
            // Chunks at the view edge kept their entities only while inside the line: each step to and fro sent
            // hundreds out and back (/tg/ walking: 700 a second)
            _configManager.OverrideDefault(CVars.NetPvsLeaveMargin, 8f);
            // The client takes names from the looks: entity names and descriptions were 45 % of a /tg/ join's state
            // bytes (PERF-28)
            _configManager.OverrideDefault(CVars.NetMetaText, false);
            // The client asks for 1024 entering entities a tick; the engine's cap of 250 unacked ones held a body
            // swap's new HUD and image back by ticks. Four ticks of that budget still bound a burst on high ping.
            _configManager.OverrideDefault(CVars.NetPvsUnackedEnterBudget, 4096);
            // States over 512 bytes (those with entering entities) go reliably and count as acked when sent. Sent
            // unreliably, their entering entities went again in each state until the ack (3x the entities at 100 ms
            // lag, +25% bytes in play), and a 30-fragment state on a lossy link arrived whole once in many tries
            // (3.6 s stalls). Small delta states stay unreliable.
            _configManager.OverrideDefault(CVars.NetStateReliableBytes, 512);
            // File downloads (resource and preload channels) by loss: 8 channels of full windows overfilled a
            // 300 KB/s link's queue, and a 2.6 MB TGUI bundle took 12-30 s, not the link's 9 s
            _configManager.OverrideDefault(CVars.NetCongestionFromChannel, OpenDreamShared.Network.Messages.MsgResource.FirstChannel);
            _configManager.SetCVar(CVars.GridSplitting, false); // Grid splitting should never be used
            _configManager.SetCVar(CVars.GameDeleteEmptyGrids, false); // A ship level's grid is empty while it is docked
            if(string.IsNullOrEmpty(_configManager.GetCVar(OpenDreamCVars.JsonPath))) //if you haven't set the jsonpath cvar, set it to the first valid file path passed as an arg
                foreach (string arg in Environment.GetCommandLineArgs().Skip(1)) //skip the first element, because it's just the server's exe path
                    if(File.Exists(arg)){
                        _configManager.SetCVar(OpenDreamCVars.JsonPath, arg);
                        break;
                    }

            if (_configManager.GetCVar(OpenDreamCVars.TracyEnable)) {
                var delay = _configManager.GetCVar(OpenDreamCVars.TracyDelay);
                if (delay > 0)
                    Timer.Spawn(TimeSpan.FromSeconds(delay), Profiler.Activate);
                else
                    Profiler.Activate();
            }

            _prototypeManager.LoadDirectory(new ResPath("/Resources/Prototypes"));

            _serverInfoManager.Initialize();
            ServerRebooter.WatchHost();
        }

        public override void PostInit() {
            CheckClientBuilds();
            _serverVerbSystem = _entitySystemManager.GetEntitySystem<ServerVerbSystem>();

            int debugAdapterPort = _configManager.GetCVar(OpenDreamCVars.DebugAdapterLaunched);
            if (debugAdapterPort == 0) {
                if (!_dreamManager.PreInitialize(_configManager.GetCVar(OpenDreamCVars.JsonPath)))
                    return;
                _testStartFile = _configManager.GetCVar(OpenDreamCVars.TestStartFile);
                if (string.IsNullOrEmpty(_testStartFile)) {
                    _testStartFile = null;
                    _dreamManager.StartWorld();
                } else
                    Logger.GetSawmill("opendream").Info("test start: waiting for the start file");
            } else {
                // The debug manager is responsible for running _dreamManager.PreInitialize() and .StartWorld()
                _dreamManager.HoldConnections();
                _debugManager.Initialize(debugAdapterPort);
            }
        }

        protected override void Dispose(bool disposing) {
            // Write every savefile to disk
            foreach (var savefile in DreamObjectSavefile.Savefiles.ToArray()) { //ToArray() to avoid modifying the collection while iterating over it
                try {
                    savefile.Close();
                } catch (Exception e) {
                    Logger.GetSawmill("opendream").Error($"Exception while flushing savefile '{savefile.Resource?.ResourcePath ?? "<unknown>"}', data has been lost. {e}");
                }
            }

            _dreamManager.Shutdown();
            _debugManager.Shutdown();
            ByondApi.ByondApi.Shutdown();
        }

        public override void Update(ModUpdateLevel level, FrameEventArgs frameEventArgs) {
            // Runs even while the game is paused
            if (level == ModUpdateLevel.InputPostEngine)
                _dreamManager.StayAwake();

            // Verbs and clicks run in the engine's tick, before PostEngine: the tick starts here for them (TG-44)
            if (level == ModUpdateLevel.PreEngine)
                _dreamManager.BeginTick();

            if (level == ModUpdateLevel.PostEngine) {
                if (_testStartFile != null && !_dreamManager.Initialized && File.Exists(_testStartFile)) {
                    _testStartFile = null;
                    _dreamManager.StartWorld();
                    Logger.GetSawmill("opendream").Info("test start: world started");
                }

                _serverVerbSystem?.RunRepeatingVerbs();
                _dreamManager.Update();
                _debugManager.Update();
            }
        }
    }
}
