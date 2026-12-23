using System.Diagnostics;
using System.Threading.Tasks;
using OpenDreamShared;
using Robust.Server;
using Robust.Shared;
using Robust.Shared.Asynchronous;
using Robust.Shared.Configuration;

namespace OpenDreamRuntime;

/// <summary>
/// world.Reboot(): the world is made again from scratch by a new server process. OpenDreamServer's host (its parent
/// process) starts it again when this one ends with <see cref="ServerReboot.ExitCode"/>. The clients are told by the
/// reason of their disconnect and join again; shutdown() gives another reason and they do not.
/// </summary>
public static class ServerRebooter {
    /// <summary>For tests: called in place of the reboot, with the reason</summary>
    public static System.Action<int>? TestReboot;

    /// <summary>A reboot's shutdown runs: the world's deletion keeps its reason</summary>
    public static bool Rebooting { get; private set; }

    /// <summary>The server runs under OpenDreamServer's host, which starts it again</summary>
    public static bool UnderHost => System.Environment.GetEnvironmentVariable(ServerReboot.ChildEnv) == "1";

    /// <summary>How many world reboots came before this server process (its host counts them)</summary>
    public static int Boot => int.TryParse(System.Environment.GetEnvironmentVariable(ServerReboot.BootEnv), out var boot) ? boot : 0;

    public static void Reboot(int reason) {
        if (TestReboot != null) {
            TestReboot(reason);
            return;
        }

        // The debugger learns that the connection ends for a reboot, not a crash
        IoCManager.Resolve<Procs.DebugAdapter.IDreamDebugManager>().HandleReboot(reason);
        var cfg = IoCManager.Resolve<IConfigurationManager>();
        var server = IoCManager.Resolve<IBaseServer>();
        var restart = UnderHost && !cfg.GetCVar(OpenDreamCVars.RebootExit);
        // The reason text tells the clients to join again, also when a watchdog starts the server
        var text = $"{ServerReboot.DisconnectReason} (reason {reason})";
        IoCManager.Resolve<ITaskManager>().RunOnMainThread(() => {
            Rebooting = true;
            if (restart)
                System.Environment.ExitCode = ServerReboot.ExitCode;
            else
                Logger.GetSawmill("opendream").Info("world.Reboot(): the process ends (opendream.reboot_exit, or no OpenDreamServer host to start it again)");
            server.Shutdown(text);
        });
    }

    /// <summary>The reason the clients get when the world ends: a watchdog (TGS) starts the server again, so they join again</summary>
    public static string EndReason(string reason) {
        var token = IoCManager.Resolve<IConfigurationManager>().GetCVar(CVars.WatchdogToken);
        return string.IsNullOrEmpty(token) ? reason : $"{ServerReboot.DisconnectReason} ({reason}, under a watchdog)";
    }

    /// <summary>The host gone (killed): this server stops too, so no server is left without its console</summary>
    public static void WatchHost() {
        if (!int.TryParse(System.Environment.GetEnvironmentVariable(ServerReboot.HostPidEnv), out var pid))
            return;

        Process host;
        try {
            host = Process.GetProcessById(pid);
        } catch (System.ArgumentException) {
            return;
        }

        var tasks = IoCManager.Resolve<ITaskManager>();
        var server = IoCManager.Resolve<IBaseServer>();
        Task.Run(() => {
            host.WaitForExit();
            tasks.RunOnMainThread(() => server.Shutdown("OpenDreamServer's host process ended"));
        });
    }
}
