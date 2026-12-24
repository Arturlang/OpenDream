"""Checks before each game start (README, "Safe starts"): free memory, and the round lock for a real game round.

odh.spawn waits for the memory of every server and client it starts, and takes the round lock for a real game's server.
The runner keeps the lock until it ends. A sharded client.py run takes it for its whole duration.
"""
import atexit, ctypes, os, sys, time
from pathlib import Path

import roundlock

# Free GB before a start. round: a /tg/ round's server and client take about 7 GB
FLOOR_GB = {"scene": 3.0, "round": 9.0}
MEM_WAIT_S = 600.0
LOCK_WAIT_S = 1800.0
ROUND_JSON_MB = 15.0  # compiled games: TGMC 23 to 26 MB, /tg/ 77 MB, a test scene under 5


class _Status(ctypes.Structure):
    _fields_ = [("len", ctypes.c_ulong), ("load", ctypes.c_ulong)] + [(n, ctypes.c_ulonglong) for n in (
        "total", "avail", "pf_total", "pf_avail", "v_total", "v_avail", "ext")]


def free_gb():
    m = _Status()
    m.len = ctypes.sizeof(m)
    ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(m))
    # Tests set the value
    return float(os.environ.get("ODH_TEST_FREE_GB") or m.avail / 2 ** 30)


def by_hand():
    """A person at a terminal (play.cmd): told about low memory, never held up"""
    return bool(sys.stdout and sys.stdout.isatty())


def wait_memory(kind, what=""):
    """Wait until FLOOR_GB[kind] is free; SystemExit after ODH_MEM_WAIT_S (600 s)"""
    floor, free = FLOOR_GB[kind], free_gb()
    if free >= floor:
        return
    if by_hand():
        print(f"low memory: {free:.1f} GB free")
        return
    wait = float(os.environ.get("ODH_MEM_WAIT_S") or MEM_WAIT_S)
    print(f"memory: {free:.1f} GB free, a {kind} start needs {floor:g} GB: waits up to {wait:.0f} s {what}", flush=True)
    t0 = time.time()
    while free < floor:
        if time.time() - t0 >= wait:
            raise SystemExit(f"NOT STARTED: {free:.1f} GB free after {wait:.0f} s of waiting, a {kind} start needs "
                             f"{floor:g} GB {what}")
        time.sleep(min(5.0, max(0.1, wait / 10)))
        free = free_gb()
    print(f"memory: {free:.1f} GB free after {time.time() - t0:.0f} s", flush=True)


def is_round(path):
    """A compiled game (.json, .dmb) as large as a real one"""
    if Path(path).suffix not in (".json", ".dmb"):
        return False
    try:
        return Path(path).stat().st_size > ROUND_JSON_MB * 2 ** 20
    except OSError:
        return False


def take_lock(name):
    """True when taken here, False when this run (or the script around it) has it already; SystemExit after the wait"""
    if roundlock.ours():
        return False
    wait = float(os.environ.get("ODH_LOCK_WAIT_S") or LOCK_WAIT_S)
    if not roundlock.take(name, wait):
        raise SystemExit(f"NOT STARTED: the round lock is {roundlock.describe()} after {wait:.0f} s of waiting. If you "
                         "took it yourself in another shell, set ODH_ROUND_LOCK to its name")
    # Not while the round's server still runs (--keep, or play): then odh.py stop frees it
    atexit.register(roundlock.free)
    return True
