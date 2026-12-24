"""Hard wall-clock cap for every harness test run (README "Time rules").

    cap = runcap.start("client", cases)   # at the top of a runner's main
    cap.case(name)                        # at each case start: progress line
    cap.done(name, ok, secs)              # at each case end

Default 30 min. ODH_MAX_MINUTES lowers it (fractions allowed, e.g. 0.05 = 3 s for the harness_check case). A value
above 30 is refused unless ODH_MAX_MINUTES_FORCE=1: that is for a run the user has agreed to; agents never set it.

A watchdog thread ends the run at the deadline, also while a case hangs in a child: it kills the child processes
this runner started (subprocess calls are recorded here) and the slot's harness PIDs that were not in the state
files at the start (scene processes too: the suite stops those at its end anyway), prints the report and exits
with CAP_EXIT. A runner started under a capped runner (gate -> client.py, shards) gets the parent's deadline
less a margin (ODH_CAP_DEADLINE), so the inner report comes first.

The runner puts itself in a Windows job (procjob.py): every process it starts, at any depth and detached too, is in
it. At the cap all of them are stopped before the report; when the runner itself is killed, Windows ends them. A run
with --keep leaves them only after a normal end. A runner whose shell was killed (a stopped background task) ends too.
"""
import atexit, os, re, subprocess, sys, threading, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import procjob  # noqa: E402
import roundlock  # noqa: E402
from probe import read_state, state_file  # noqa: E402

CAP_EXIT = 124
STOPPED_EXIT = 125
DEFAULT_MIN = 30.0
MARGIN_S = 20  # an inner runner stops this much before its parent
PID_KEY = re.compile(r"(^|_)(client2?|server)$")

_children = []
_lock = threading.Lock()
_Popen = subprocess.Popen


_fired = threading.Event()
_above = roundlock.ancestors()[:1]  # read at once: a run can wait long for the round lock first


class _RecordingPopen(_Popen):
    def __init__(self, *a, **k):
        if _fired.is_set():
            raise RuntimeError("run capped: no new process")
        super().__init__(*a, **k)
        with _lock:
            _children.append(self.pid)


def limit_minutes(env=None):
    """The cap in minutes, or SystemExit with the reason"""
    env = os.environ if env is None else env
    raw = env.get("ODH_MAX_MINUTES", "").strip()
    if not raw:
        return DEFAULT_MIN
    try:
        m = float(raw)
    except ValueError:
        raise SystemExit(f"ODH_MAX_MINUTES={raw!r} is not a number")
    if m <= 0:
        raise SystemExit(f"ODH_MAX_MINUTES={raw} must be above 0")
    if m > DEFAULT_MIN and env.get("ODH_MAX_MINUTES_FORCE") != "1":
        raise SystemExit(f"ODH_MAX_MINUTES={raw} refused: the cap is {DEFAULT_MIN:g} min. A run that needs more is "
                         "reported to the main session, which asks the user; only the user sets "
                         "ODH_MAX_MINUTES_FORCE=1. Split the run (client.py --shards, tgboard --budget/--resume).")
    return m


def _state_files():
    return [state_file(HERE / "state.json"), state_file(HERE / "parity" / "state.json"),
            state_file(HERE / "out" / "scene_spare.json")]


def _state_pids():
    got = {}
    for f in _state_files():
        for k, v in read_state(f).items():
            if isinstance(v, int) and v > 0 and PID_KEY.search(k):
                got[(str(f), k)] = v
    return got


def _alive(pid):
    import ctypes
    k = ctypes.WinDLL("kernel32")
    h = k.OpenProcess(0x1000, False, int(pid))
    if not h:
        return False
    code = ctypes.c_ulong()
    ok = k.GetExitCodeProcess(h, ctypes.byref(code))
    k.CloseHandle(h)
    return bool(ok) and code.value == 259


def _kill(pid):
    import ctypes
    k = ctypes.WinDLL("kernel32")
    h = k.OpenProcess(0x0001 | 0x00100000, False, int(pid))
    if h:
        k.TerminateProcess(h, 1)
        k.WaitForSingleObject(h, 5000)
        k.CloseHandle(h)


def _fmt(s):
    return f"{s / 60:.1f} min"


class Cap:
    def __init__(self, name, cases, minutes, quiet=False):
        self.name, self.minutes, self.quiet = name, minutes, quiet
        self.t0 = time.time()
        deadline = self.t0 + minutes * 60
        inherited = os.environ.get("ODH_CAP_DEADLINE")
        if inherited:
            try:
                deadline = min(deadline, float(inherited) - MARGIN_S)
            except ValueError:
                pass
        self.deadline = deadline
        os.environ["ODH_CAP_DEADLINE"] = f"{deadline:.3f}"
        self.cases = list(cases or [])
        self.results = {}  # name: (ok, secs)
        self.current = None
        self.fired = threading.Event()
        self.extra_stop = []  # callables run at the cap (a runner's own cleanup)
        self.start_pids = _state_pids()
        subprocess.Popen = _RecordingPopen
        self.job = procjob.Job()
        if "--keep" in sys.argv:
            atexit.register(self.job.keep)
        # A program that starts a runner and ends is no reason to stop; a shell waits for its command
        self.shell = _above[0] if _above and _above[0][2] in ("bash.exe", "sh.exe", "python.exe") else None
        self._stop = threading.Event()
        atexit.register(self._hold)
        threading.Thread(target=self._watch, daemon=True, name="runcap").start()

    def remaining(self):
        return self.deadline - time.time()

    def _hold(self):
        """The runner's own thread goes no further once the cap was reached: the report and the exit code come from
        fire()"""
        if self.fired.is_set():
            time.sleep(120)

    def plan(self, cases):
        self.cases = list(cases)

    def case(self, name):
        self._hold()
        self.current = name
        if not self.quiet:
            el = time.time() - self.t0
            print(f"[cap] {self.name}: {name} starts, {_fmt(el)} gone, {_fmt(max(0, self.remaining()))} left",
                  flush=True)

    def done(self, name, ok, secs=None):
        self._hold()
        self.results[name] = (ok, secs)
        if self.current == name:
            self.current = None

    def finish(self):
        self._stop.set()

    def _watch(self):
        while not self._stop.wait(min(1.0, max(0.05, self.remaining()))):
            if time.time() >= self.deadline:
                self.fire()
                return
            if self.shell and not roundlock.running(self.shell):
                self.fire("the shell that started this run is gone")
                return

    def fire(self, why=None):
        if self.fired.is_set():
            return
        self.fired.set()
        _fired.set()
        # The report is the state at the cap: a case unblocked by the kills below must not print or go on
        current, results = self.current, dict(self.results)
        real_out = sys.stdout
        sys.stdout = sys.stderr = open(os.devnull, "w")
        stopped = []
        for _ in range(2):  # again: a process started while the first pass ran
            with _lock:
                kids = list(_children)
            for pid in kids:
                if pid not in stopped and _alive(pid):
                    _kill(pid)
                    stopped.append(pid)
        for (f, k), pid in _state_pids().items():
            if (self.start_pids.get((f, k)) != pid or k.startswith("scene")) and _alive(pid):
                _kill(pid)
                stopped.append(pid)
        more, left = self.job.stop_others()
        stopped += [pid for pid in more if pid not in stopped]
        for fn in self.extra_stop:
            try:
                fn()
            except Exception as e:  # noqa: BLE001 - the report must still come
                print(f"[cap] cleanup failed: {e}")
        roundlock.free()
        el = time.time() - self.t0
        eff = round((self.deadline - self.t0) / 60, 2)
        out = [f"[cap] {self.name}: {why or 'wall-clock cap reached'} after {_fmt(el)} (cap {eff:g} min)"]
        out.append(f"[cap] running: {current or '(between cases)'}")
        for n, (ok, s) in results.items():
            out.append(f"[cap] done: {'PASS' if ok else 'FAIL'} {n}" + (f" ({s:.0f}s)" if s is not None else ""))
        rest = [c for c in self.cases if c not in results and c != current]
        out.append(f"[cap] not run ({len(rest)}): {' '.join(rest)}")
        out.append(f"[cap] stopped PIDs: {' '.join(map(str, stopped)) or 'none'}")
        out.append(f"[cap] still running: {' '.join(map(str, left)) or 'none'}")
        out.append("[cap] split the run (client.py --shards N, a case list, tgboard --budget/--resume); a run that "
                   "needs more than 30 min is reported to the main session, which asks the user")
        out.append(f"STOPPED: {why}" if why else f"CAPPED after {eff:g} min")
        try:
            real_out.write("\n".join(out) + "\n")
            real_out.flush()
        except Exception:  # noqa: BLE001
            pass
        os._exit(STOPPED_EXIT if why else CAP_EXIT)


def start(name, cases=None, quiet=False):
    try:
        minutes = limit_minutes()
    except SystemExit as e:
        print(f"runcap: {e}", flush=True)
        sys.exit(2)
    if minutes > DEFAULT_MIN:
        print(f"WARNING: cap raised to {minutes:g} min by ODH_MAX_MINUTES_FORCE=1 (user-approved runs only)",
              flush=True)
    return Cap(name, cases, minutes, quiet)
