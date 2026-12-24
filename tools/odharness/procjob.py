"""A Windows job around a harness run: every process the run starts, detached ones too, is in it, and Windows ends
them all when the run's own process ends or is killed."""
import ctypes, os, time
from ctypes import wintypes

KILL_ON_CLOSE = 0x2000
_k = ctypes.WinDLL("kernel32", use_last_error=True)
_k.CreateJobObjectW.restype = _k.GetCurrentProcess.restype = _k.OpenProcess.restype = wintypes.HANDLE
_k.CreateJobObjectW.argtypes = (ctypes.c_void_p, wintypes.LPCWSTR)
_k.AssignProcessToJobObject.argtypes = (wintypes.HANDLE, wintypes.HANDLE)
_k.SetInformationJobObject.argtypes = (wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD)
_k.QueryInformationJobObject.argtypes = (wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD, ctypes.c_void_p)
_k.OpenProcess.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
_k.TerminateProcess.argtypes = (wintypes.HANDLE, wintypes.UINT)
_k.WaitForSingleObject.argtypes = (wintypes.HANDLE, wintypes.DWORD)
_k.CloseHandle.argtypes = (wintypes.HANDLE,)


class _Limits(ctypes.Structure):  # JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    _fields_ = [("process_time", ctypes.c_int64), ("job_time", ctypes.c_int64), ("flags", wintypes.DWORD),
                ("min_ws", ctypes.c_size_t), ("max_ws", ctypes.c_size_t), ("active", wintypes.DWORD),
                ("affinity", ctypes.c_size_t), ("priority", wintypes.DWORD), ("scheduling", wintypes.DWORD),
                ("io", ctypes.c_ulonglong * 6), ("process_memory", ctypes.c_size_t), ("job_memory", ctypes.c_size_t),
                ("peak_process", ctypes.c_size_t), ("peak_job", ctypes.c_size_t)]


class _Pids(ctypes.Structure):  # JOBOBJECT_BASIC_PROCESS_ID_LIST
    _fields_ = [("assigned", wintypes.DWORD), ("listed", wintypes.DWORD), ("pids", ctypes.c_size_t * 4096)]


class Job:
    def __init__(self):
        self.handle = _k.CreateJobObjectW(None, None)
        self._limit(KILL_ON_CLOSE)
        self.ok = bool(_k.AssignProcessToJobObject(self.handle, _k.GetCurrentProcess()))
        if not self.ok:
            print(f"procjob: not in a job (error {ctypes.get_last_error()}): a killed run can leave processes", flush=True)

    def _limit(self, flags):
        info = _Limits()
        info.flags = flags
        _k.SetInformationJobObject(self.handle, 9, ctypes.byref(info), ctypes.sizeof(info))

    def keep(self):
        """The processes outlive this one"""
        self._limit(0)

    def others(self):
        got = _Pids()
        if not self.ok or not _k.QueryInformationJobObject(self.handle, 3, ctypes.byref(got), ctypes.sizeof(got), None):
            return []
        return [int(p) for p in got.pids[:got.listed] if p != os.getpid()]

    def stop_others(self, secs=20.0):
        """Stop every other process of the job. (PIDs stopped, PIDs still there after secs)"""
        stopped, end = [], time.time() + secs
        while True:
            left = self.others()
            if not left or time.time() > end:
                return stopped, left
            handles = []
            for pid in left:
                h = _k.OpenProcess(0x0001 | 0x00100000, False, pid)  # TERMINATE, SYNCHRONIZE
                if h:
                    _k.TerminateProcess(h, 1)
                    handles.append(h)
                    if pid not in stopped:
                        stopped.append(pid)
            for h in handles:
                _k.WaitForSingleObject(h, 5000)
                _k.CloseHandle(h)
            time.sleep(0.05)
