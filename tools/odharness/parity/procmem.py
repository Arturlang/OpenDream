"""Process memory for the harness: private bytes of a process by PID (Win32, no PowerShell), and a log of peaks.

Private bytes is what Task Manager shows as a process's memory. The harness samples the OpenDream server while
a suite runs, prints the case that was running when memory passed each threshold, and stops a server that
passes MEM_LIMIT_MB (env ODH_MEM_LIMIT_MB, default 4096) so a runaway case is skipped as "memory".
"""
import ctypes, os, time
from ctypes import wintypes
from pathlib import Path

THRESHOLDS_MB = (1024, 2048, 4096, 8192)
MEM_LIMIT_MB = int(os.environ.get("ODH_MEM_LIMIT_MB", "4096"))
LOG = Path(__file__).resolve().parent.parent / "out" / "parity_memory.log"

PROCESS_QUERY_LIMITED_INFORMATION = 0x1000


class _Counters(ctypes.Structure):
    _fields_ = [("cb", wintypes.DWORD), ("PageFaultCount", wintypes.DWORD),
                ("PeakWorkingSetSize", ctypes.c_size_t), ("WorkingSetSize", ctypes.c_size_t),
                ("QuotaPeakPagedPoolUsage", ctypes.c_size_t), ("QuotaPagedPoolUsage", ctypes.c_size_t),
                ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t), ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
                ("PagefileUsage", ctypes.c_size_t), ("PeakPagefileUsage", ctypes.c_size_t),
                ("PrivateUsage", ctypes.c_size_t)]


_kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
_kernel32.OpenProcess.restype = wintypes.HANDLE
_kernel32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
_kernel32.K32GetProcessMemoryInfo.argtypes = [wintypes.HANDLE, ctypes.POINTER(_Counters), wintypes.DWORD]
_kernel32.CloseHandle.argtypes = [wintypes.HANDLE]


def private_mb(pid):
    """Private memory of the process in MB, or None when it cannot be read (for example, it has exited)."""
    if not pid:
        return None
    handle = _kernel32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, int(pid))
    if not handle:
        return None
    try:
        counters = _Counters()
        counters.cb = ctypes.sizeof(_Counters)
        if not _kernel32.K32GetProcessMemoryInfo(handle, ctypes.byref(counters), counters.cb):
            return None
        return counters.PrivateUsage / 2**20
    finally:
        _kernel32.CloseHandle(handle)


_kernel32.GetProcessTimes.argtypes = [wintypes.HANDLE] + [ctypes.POINTER(wintypes.FILETIME)] * 4


def cpu_seconds(pid):
    """User + kernel CPU time of the process in seconds, or None when it cannot be read."""
    if not pid:
        return None
    handle = _kernel32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, int(pid))
    if not handle:
        return None
    try:
        t = [wintypes.FILETIME() for _ in range(4)]
        if not _kernel32.GetProcessTimes(handle, *map(ctypes.byref, t)):
            return None
        return sum((f.dwHighDateTime << 32 | f.dwLowDateTime) for f in t[2:]) / 1e7
    finally:
        _kernel32.CloseHandle(handle)


class Watch:
    """Peak tracking for one process. note() takes a sample and returns True when the process is over the limit."""

    def __init__(self, label):
        self.label, self.peak, self.passed = label, 0.0, set()

    def note(self, pid, current_case=None):
        mb = private_mb(pid)
        if mb is None:
            return False
        self.peak = max(self.peak, mb)
        for t in THRESHOLDS_MB:
            if mb >= t and t not in self.passed:
                self.passed.add(t)
                log(f"{self.label}: passed {t} MB ({mb:.0f} MB)" + (f" during {current_case}" if current_case else ""))
        return mb >= MEM_LIMIT_MB


def log(line):
    line = f"{time.strftime('%Y-%m-%d %H:%M:%S')} {line}"
    print(line, flush=True)
    LOG.parent.mkdir(parents=True, exist_ok=True)
    with open(LOG, "a", encoding="utf-8") as f:
        f.write(line + "\n")
