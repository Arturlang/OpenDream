namespace OpenDreamShared;

/// <summary>
/// world.Reboot(): the server process (OpenDreamServer's host) starts the server again; clients told by the reason
/// of their disconnect join again on their own.
/// </summary>
public static class ServerReboot {
    /// <summary>Exit code of a server that ends for a world.Reboot(): its host starts it again</summary>
    public const int ExitCode = 75;

    /// <summary>Set by the host in its server's environment: "1"</summary>
    public const string ChildEnv = "OPENDREAM_SERVER_CHILD";

    /// <summary>The host's process id, in its server's environment: the server stops when the host is gone</summary>
    public const string HostPidEnv = "OPENDREAM_SERVER_HOST_PID";

    /// <summary>How many world reboots the host has done before this server: "0" for the first</summary>
    public const string BootEnv = "OPENDREAM_SERVER_BOOT";

    /// <summary>In the disconnect reason of a reboot: the client joins again (not for shutdown(), a kick or a ban)</summary>
    public const string DisconnectReason = "The world is rebooting";
}
