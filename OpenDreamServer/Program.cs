using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenDreamShared;
using Robust.Server;

namespace OpenDreamServer;

internal static class Program {
    private static int Main(string[] args) {
        if (Array.IndexOf(args, OpenDreamRuntime.Login.LoginHashTool.Option) >= 0)
            return OpenDreamRuntime.Login.LoginHashTool.Run(args);

        if (Array.IndexOf(args, "--version") >= 0) {
            Console.WriteLine(BuildInfo.Line("OpenDreamServer"));
            return 0;
        }

        if (Array.IndexOf(args, "--help") >= 0) {
            Console.WriteLine("OpenDreamServer --version: show the OpenDream version and exit");
            ContentStart.StartLibrary(args, new ServerOptions());
            return 0;
        }

        // The server itself: started by the host below, or with --no-reboot-host (a watchdog such as TGS restarts it)
        if (Environment.GetEnvironmentVariable(ServerReboot.ChildEnv) == "1" || Array.IndexOf(args, "--no-reboot-host") >= 0) {
            var serverArgs = Array.FindAll(args, a => a != "--no-reboot-host");
            KeepTimerResolution();
            ContentStart.StartLibrary(serverArgs, new ServerOptions {
                ContentModulePrefix = "OpenDream"
            });
            return Environment.ExitCode;
        }

        return Host(args);
    }

    /// <summary>
    /// Runs the server as a child with the same arguments, in this console, and again each time it ends for a
    /// world.Reboot() (exit code <see cref="ServerReboot.ExitCode"/>): a terminal keeps its server, and a new game
    /// json on disk is read, as BYOND reads a new dmb at a reboot. Any other end ends this process with its code.
    /// </summary>
    private static int Host(string[] args) {
        // Ctrl+C goes to all processes of the console: the server stops itself, this waits for it
        var stopping = false;
        Console.CancelKeyPress += (_, e) => {
            e.Cancel = true;
            stopping = true;
        };
        var job = KillOnCloseJob();
        // No console (the harness and editors start the server detached): the world gets none either. A console
        // program started without one gets a new console, and Windows gave it to the user's terminal: a window on
        // the desktop at each start.
        // A console with no window (a shell started with CREATE_NO_WINDOW) is a console: the world shares it.
        var detached = OperatingSystem.IsWindows() && GetConsoleProcessList(new uint[1], 1) == 0;
        for (int boot = 0; ; boot++) {
            if (detached) {
                var code = RunDetached(args, job, boot, out var pid);
                if (code != ServerReboot.ExitCode)
                    return code;
                if (stopping)
                    return 0;
                Console.WriteLine($"[OpenDream] world.Reboot(): starting the server again (the last one was process {pid})");
                continue;
            }

            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            // Started as "dotnet OpenDreamServer.dll": the dll goes first again
            if (System.IO.Path.GetFileNameWithoutExtension(Environment.ProcessPath!) == "dotnet")
                info.ArgumentList.Add(typeof(Program).Assembly.Location);
            foreach (var arg in args)
                info.ArgumentList.Add(arg);
            info.Environment[ServerReboot.ChildEnv] = "1";
            info.Environment[ServerReboot.HostPidEnv] = Environment.ProcessId.ToString();
            info.Environment[ServerReboot.BootEnv] = boot.ToString();
            // A console is shared as it is; output to a file or pipe (a test harness, an editor) is not handed to the
            // child by Windows: copied from it here
            var pipeOut = Console.IsOutputRedirected;
            var pipeErr = Console.IsErrorRedirected;
            info.RedirectStandardOutput = pipeOut;
            info.RedirectStandardError = pipeErr;
            using var child = Process.Start(info)!;
            if (job != IntPtr.Zero)
                AssignProcessToJobObject(job, child.Handle);
            var copies = new System.Collections.Generic.List<System.Threading.Tasks.Task>();
            if (pipeOut)
                copies.Add(child.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardOutput()));
            if (pipeErr)
                copies.Add(child.StandardError.BaseStream.CopyToAsync(Console.OpenStandardError()));
            child.WaitForExit();
            System.Threading.Tasks.Task.WaitAll(copies.ToArray());
            if (child.ExitCode != ServerReboot.ExitCode)
                return child.ExitCode;
            // Ctrl+C in a reboot: no new server
            if (stopping)
                return 0;
            Console.WriteLine($"[OpenDream] world.Reboot(): starting the server again (the last one was process {child.Id})");
        }
    }

    /// <summary>
    /// Windows, this process without a console: the world as a child with DETACHED_PROCESS (no console, no window),
    /// its stdin/stdout/stderr this process's own (the harness's log file, an editor's pipe), as the server wrote
    /// before it had a host. The exit code of the child; its pid in <paramref name="pid"/>.
    /// </summary>
    private static int RunDetached(string[] args, IntPtr job, int boot, out int pid) {
        var exe = Environment.ProcessPath!;
        var line = new System.Text.StringBuilder(Quote(exe));
        if (System.IO.Path.GetFileNameWithoutExtension(exe) == "dotnet")
            line.Append(' ').Append(Quote(typeof(Program).Assembly.Location));
        foreach (var arg in args)
            line.Append(' ').Append(Quote(arg));

        var env = new System.Text.StringBuilder();
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables()) {
            var key = (string)e.Key;
            if (key != ServerReboot.ChildEnv && key != ServerReboot.HostPidEnv && key != ServerReboot.BootEnv)
                env.Append(key).Append('=').Append(e.Value).Append('\0');
        }

        env.Append(ServerReboot.ChildEnv).Append("=1\0");
        env.Append(ServerReboot.HostPidEnv).Append('=').Append(Environment.ProcessId).Append('\0');
        env.Append(ServerReboot.BootEnv).Append('=').Append(boot).Append('\0');
        env.Append('\0');

        var startup = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>(), dwFlags = 0x100 }; // STARTF_USESTDHANDLES
        startup.hStdInput = Inheritable(GetStdHandle(-10));
        startup.hStdOutput = Inheritable(GetStdHandle(-11));
        startup.hStdError = Inheritable(GetStdHandle(-12));
        const uint flags = 0x8 | 0x400; // DETACHED_PROCESS | CREATE_UNICODE_ENVIRONMENT
        if (!CreateProcess(null!, line, IntPtr.Zero, IntPtr.Zero, true, flags, env.ToString(), Environment.CurrentDirectory,
                ref startup, out var info))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Cannot start the world process");

        pid = info.dwProcessId;
        if (job != IntPtr.Zero)
            AssignProcessToJobObject(job, info.hProcess);
        CloseHandle(info.hThread);
        WaitForSingleObject(info.hProcess, 0xFFFFFFFF);
        GetExitCodeProcess(info.hProcess, out var code);
        CloseHandle(info.hProcess);
        return unchecked((int)code);
    }

    // The child gets a std handle only when it can inherit it
    private static IntPtr Inheritable(IntPtr handle) {
        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            return IntPtr.Zero;
        SetHandleInformation(handle, 1, 1); // HANDLE_FLAG_INHERIT
        return handle;
    }

    // One argument as the C runtime reads it back (CommandLineToArgvW rules)
    private static string Quote(string arg) {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '"']) < 0)
            return arg;

        var s = new System.Text.StringBuilder("\"");
        var slashes = 0;
        foreach (var c in arg) {
            if (c == '\\') {
                slashes++;
                continue;
            }

            s.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            slashes = 0;
            s.Append(c);
        }

        s.Append('\\', slashes * 2).Append('"');
        return s.ToString();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo {
        public int cb;
        public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, System.Text.StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, string environment, string currentDirectory,
        ref StartupInfo startupInfo, out ProcessInformation processInformation);

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList(uint[] processes, uint count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int which);

    [DllImport("kernel32.dll")]
    private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint code);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    // Windows: the server dies with this process, also when this one is killed (no server left on the port)
    private static IntPtr KillOnCloseJob() {
        if (!OperatingSystem.IsWindows())
            return IntPtr.Zero;

        var job = CreateJobObject(IntPtr.Zero, null!);
        if (job == IntPtr.Zero)
            return IntPtr.Zero;

        var limits = new JobObjectExtendedLimitInformation();
        limits.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        var size = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
        var ptr = Marshal.AllocHGlobal(size);
        try {
            Marshal.StructureToPtr(limits, ptr, false);
            if (!SetInformationJobObject(job, 9, ptr, (uint)size)) // JobObjectExtendedLimitInformation
                return IntPtr.Zero;
        } finally {
            Marshal.FreeHGlobal(ptr);
        }

        return job;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string name);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    // Windows 11 ignores timeBeginPeriod for a process with no visible window, and a detached server has none: its
    // ticks then slept to the 15.6 ms timer and came unevenly
    private static void KeepTimerResolution() {
        if (!OperatingSystem.IsWindows())
            return;

        var state = new PowerThrottlingState {
            Version = 1, // PROCESS_POWER_THROTTLING_CURRENT_VERSION
            ControlMask = 0x4, // PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION
            StateMask = 0 // off: the resolution asked for is kept
        };
        // ProcessPowerThrottling = 4. Fails on Windows before 10 1709: nothing to keep there.
        SetProcessInformation(GetCurrentProcess(), 4, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState {
        public uint Version, ControlMask, StateMask;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PowerThrottlingState info,
        uint size);
}
