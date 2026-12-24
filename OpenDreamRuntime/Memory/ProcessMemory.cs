using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace OpenDreamRuntime.Memory;

/// <summary>Memory of this process and what the machine has free, in bytes; 0 where the system doesn't say</summary>
public readonly record struct ProcessMemory(long WorkingSet, long Private, long MachineFree) {
    public static ProcessMemory Read() {
        try {
            if (OperatingSystem.IsWindows())
                return ReadWindows();
            if (OperatingSystem.IsLinux())
                return FromProcFiles(File.ReadLines("/proc/self/status"), File.ReadLines("/proc/meminfo"));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // No /proc, as in some containers
        }

        return new(Environment.WorkingSet, 0, 0);
    }

    private static ProcessMemory ReadWindows() {
        // Process.PrivateMemorySize64 asks for the numbers of every process on the machine
        var counters = new ProcessMemoryCounters { Size = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
        var own = K32GetProcessMemoryInfo(GetCurrentProcess(), ref counters, counters.Size);
        var machine = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        var all = GlobalMemoryStatusEx(ref machine);
        return new(own ? (long)counters.WorkingSetSize : Environment.WorkingSet, own ? (long)counters.PrivateUsage : 0,
            all ? (long)machine.AvailPhys : 0);
    }

    /// <summary>From the lines of /proc/self/status and /proc/meminfo. Private: anonymous pages, also those swapped out.</summary>
    public static ProcessMemory FromProcFiles(IEnumerable<string> status, IEnumerable<string> meminfo) {
        long rss = 0, anonymous = 0, swapped = 0, available = 0;
        foreach (var line in status) {
            if (TryReadKb(line, "VmRSS:", out var bytes))
                rss = bytes;
            else if (TryReadKb(line, "RssAnon:", out bytes))
                anonymous = bytes;
            else if (TryReadKb(line, "VmSwap:", out bytes))
                swapped = bytes;
        }

        foreach (var line in meminfo) {
            if (TryReadKb(line, "MemAvailable:", out var bytes))
                available = bytes;
        }

        return new(rss, anonymous + swapped, available);
    }

    private static bool TryReadKb(string line, string name, out long bytes) {
        bytes = 0;
        if (!line.StartsWith(name, StringComparison.Ordinal))
            return false;

        var parts = line[name.Length..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var kb))
            return false;

        bytes = kb * 1024;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters {
        public uint Size, PageFaultCount;
        public nuint PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetProcessMemoryInfo(IntPtr process, ref ProcessMemoryCounters counters, uint size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
