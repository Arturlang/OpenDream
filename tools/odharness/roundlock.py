"""The lock for "one game round or sharded suite on the PC at a time" (README, "Safe starts").

    python -I roundlock.py take NAME [WAIT_S] | free NAME | show

take: exit 0 when taken, 1 when another owner still holds it after WAIT_S. free: exit 1 when another owner holds it.
The lock is a folder with owner.txt (NAME) and info.json: the owner's PID and start time, the PIDs above it, and the
game server the round started. It is stale only when the owner process and that server are both gone.
Waiters stand in a queue (one file each beside the lock): the lock goes to the one that has waited longest. A waiter
whose process is gone loses its place. Wait with WAIT_S, not in a loop of takes: each take starts at the end.

A take from the command line ends at once, so its owner is the program that ran the shell (the agent's or the
terminal's process). A harness run in the same script as the take counts as the same owner; from another shell, set
ODH_ROUND_LOCK=NAME.
"""
import ctypes, json, os, shutil, sys, tempfile, time, zlib
from ctypes import wintypes
from pathlib import Path

_COPIES = Path("E:/GithubRepos/_agent-copies")
LOCK = Path(os.environ.get("ODH_ROUND_LOCK_DIR")
            or (_COPIES if _COPIES.is_dir() else Path(tempfile.gettempdir())) / ".tg-round.lock")
QUEUE = LOCK.with_name(LOCK.name + ".queue")
NO_INFO_STALE_S = 45 * 60  # a lock made by an older copy of this file, which wrote no PID
SHELLS = {"bash.exe", "sh.exe", "python.exe", "python3.exe", "pythonw.exe", "py.exe", "cmd.exe", "pwsh.exe",
          "powershell.exe", "timeout.exe", "env.exe", "nohup.exe", "time.exe", "tee.exe"}

_k = ctypes.WinDLL("kernel32", use_last_error=True)
_k.OpenProcess.restype = _k.CreateToolhelp32Snapshot.restype = _k.CreateMutexW.restype = wintypes.HANDLE
_k.OpenProcess.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
_k.CreateMutexW.argtypes = (ctypes.c_void_p, wintypes.BOOL, wintypes.LPCWSTR)
_k.GetExitCodeProcess.argtypes = (wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD))
_k.GetProcessTimes.argtypes = (wintypes.HANDLE, *[ctypes.POINTER(wintypes.FILETIME)] * 4)
_k.WaitForSingleObject.argtypes = (wintypes.HANDLE, wintypes.DWORD)
_k.CloseHandle.argtypes = _k.ReleaseMutex.argtypes = (wintypes.HANDLE,)


class _Entry(ctypes.Structure):
    _fields_ = [("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD), ("pid", wintypes.DWORD),
                ("heap", ctypes.c_size_t), ("module", wintypes.DWORD), ("threads", wintypes.DWORD),
                ("parent", wintypes.DWORD), ("pri", ctypes.c_long), ("flags", wintypes.DWORD),
                ("exe", ctypes.c_wchar * 260)]


_k.Process32FirstW.argtypes = _k.Process32NextW.argtypes = (wintypes.HANDLE, ctypes.POINTER(_Entry))


def processes():
    """{pid: (parent pid, exe name)} of every process"""
    snap, e, got = _k.CreateToolhelp32Snapshot(0x2, 0), _Entry(), {}
    e.dwSize = ctypes.sizeof(_Entry)
    ok = _k.Process32FirstW(snap, ctypes.byref(e))
    while ok:
        got[e.pid] = (e.parent, e.exe)
        ok = _k.Process32NextW(snap, ctypes.byref(e))
    _k.CloseHandle(snap)
    return got


def started(pid):
    """A running process's start time (100 ns units), or None when it is gone"""
    h = _k.OpenProcess(0x1000, False, int(pid))  # PROCESS_QUERY_LIMITED_INFORMATION
    if not h:
        return None
    code, times = wintypes.DWORD(), [wintypes.FILETIME() for _ in range(4)]
    ok = _k.GetExitCodeProcess(h, ctypes.byref(code)) and _k.GetProcessTimes(h, *map(ctypes.byref, times))
    _k.CloseHandle(h)
    if not ok or code.value != 259:  # STILL_ACTIVE
        return None
    return times[0].dwHighDateTime << 32 | times[0].dwLowDateTime


def running(proc):
    """proc: [pid, start time]. The start time tells it from a later process with the same PID"""
    return bool(proc) and started(proc[0]) == proc[1]


def ancestors(pid=None):
    """[[pid, start time, exe]] from pid's parent up, as far as each parent is older than its child"""
    pid = pid or os.getpid()
    table, out, born = processes(), [], started(pid)
    while pid in table:
        pid = table[pid][0]
        t = started(pid) if pid else None
        if t is None or born is None or t > born or any(pid == a[0] for a in out):
            break
        out.append([pid, t, table.get(pid, (0, "?"))[1].lower()])
        born = t
    return out


class _Mutex:
    def __enter__(self):
        self.h = _k.CreateMutexW(None, False, f"Local\\odh_lock_{zlib.crc32(str(LOCK).lower().encode()):x}")
        _k.WaitForSingleObject(self.h, 30000)

    def __exit__(self, *_):
        _k.ReleaseMutex(self.h)
        _k.CloseHandle(self.h)


def owner():
    try:
        return (LOCK / "owner.txt").read_text(encoding="utf-8").strip()
    except OSError:
        return ""


def info():
    try:
        return json.loads((LOCK / "info.json").read_text("utf-8"))
    except (OSError, ValueError):
        return {}


def age():
    try:
        return time.time() - ((LOCK / "owner.txt").stat().st_mtime)
    except OSError:
        return 0.0


def waiters():
    """[(ticket file, name)] of the live waiters, the longest wait first"""
    got = []
    for f in sorted(QUEUE.glob("*.json")):
        try:
            t = json.loads(f.read_text("utf-8"))
        except (OSError, ValueError):
            continue
        if running(t["proc"]):
            got.append((f, t["name"]))
        else:
            f.unlink(missing_ok=True)
    return got


def describe():
    line = [n for _, n in waiters()]
    tail = f"; waiting: {', '.join(line)}" if line else ""
    if not LOCK.exists():
        return "free" + tail
    i = info()
    text = f"held by '{owner()}' for {age() / 60:.1f} min"
    if i:
        text += f", PID {i['owner'][0]} {'runs' if running(i['owner']) else 'is gone'}"
        if i.get("game"):
            text += f", server {i['game'][0]} {'runs' if running(i['game']) else 'is gone'}"
    return text + tail


def stale():
    i = info()
    if not i:
        try:
            return time.time() - LOCK.stat().st_mtime > NO_INFO_STALE_S
        except OSError:
            return False
    return not running(i["owner"]) and not running(i.get("game"))


def ours():
    """The lock is this process's, or of a process above it, or taken in the same script"""
    if not LOCK.exists():
        return False
    if os.environ.get("ODH_ROUND_LOCK") and os.environ["ODH_ROUND_LOCK"] == owner():
        return True
    i = info()
    if not i:
        return False
    line = [[os.getpid(), started(os.getpid())], *(a[:2] for a in ancestors())]
    if "shell" in i:  # taken from the command line: the owner above the shell has other shells too
        return any(s[:2] in line for s in i["shell"])
    return i["owner"] in line


def _write(name, i):
    (LOCK / "owner.txt").write_text(name, encoding="utf-8")
    (LOCK / "info.json").write_text(json.dumps(i), "utf-8")


def _take(name, record, ticket):
    with _Mutex():
        first = waiters()[:1]
        if first and first[0][0] != ticket:
            return False
        if LOCK.exists():
            if not stale():
                return False
            print(f"stale lock taken over: {describe()}", flush=True)
            shutil.rmtree(LOCK, ignore_errors=True)
        LOCK.mkdir(parents=True)
        _write(name, record)
        return True


def take(name, wait_s=0.0, record=None, every=5.0):
    """True when taken. Waits up to wait_s for another owner"""
    record = record or {"owner": [os.getpid(), started(os.getpid())]}
    end, said, ticket = time.time() + wait_s, 0.0, None
    try:
        while not _take(name, record, ticket):
            if time.time() >= end:
                return False
            if not ticket:
                with _Mutex():
                    QUEUE.mkdir(parents=True, exist_ok=True)
                    ticket = QUEUE / f"{time.time_ns():020d}_{os.getpid()}.json"
                    ticket.write_text(json.dumps({"name": name, "proc": [os.getpid(), started(os.getpid())]}), "utf-8")
            if time.time() - said > 60:
                said = time.time()
                print(f"round lock: waits, {describe()}", flush=True)
            time.sleep(min(every, max(0.1, end - time.time())))
        return True
    finally:
        if ticket:
            ticket.unlink(missing_ok=True)


def set_game(pid):
    """The game server of the round: the lock stays held while it runs, also when its runner is gone"""
    with _Mutex():
        i = info()
        if i:
            i["game"] = [pid, started(pid)]
            _write(owner(), i)


def free():
    """Free this process's own lock, unless its game server still runs"""
    with _Mutex():
        i = info()
        if i and i["owner"][0] == os.getpid() and running(i["owner"]) and not running(i.get("game")):
            shutil.rmtree(LOCK, ignore_errors=True)
            return True
    return False


def free_stale():
    """Free the lock of a round whose runner and server are gone"""
    with _Mutex():
        if info() and stale():
            shutil.rmtree(LOCK, ignore_errors=True)


def main(a):
    cmd, name = (a[0] if a else "show"), (a[1] if len(a) > 1 else "")
    if cmd == "show":
        print(describe())
    elif cmd == "take" and name:
        above = ancestors()
        shell = []
        for p in above:
            if p[2] not in SHELLS:
                break
            shell.append(p)
        top = above[len(shell)] if len(above) > len(shell) else (above[-1] if above else [os.getpid(), 0, ""])
        if owner() != name and not take(name, float(a[2]) if len(a) > 2 else 0,
                                        {"owner": top[:2], "shell": shell}, 3.0):
            print(describe())
            return 1
        print("taken")
    elif cmd == "free" and name:
        with _Mutex():
            if LOCK.exists() and owner() != name:
                print(f"not yours: {describe()}")
                return 1
            shutil.rmtree(LOCK, ignore_errors=True)
        print("free")
    else:
        print(__doc__)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
