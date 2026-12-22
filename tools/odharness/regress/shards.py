"""client.py --shards N|auto [--slots A,B,C] [case ...]: the client suite in parallel shards, then a serial phase.

Each shard is its own harness slot (ports, client data, state) and runs from its own copy of the harness
(out/shards/s<slot>/, made again from this tree where a file is newer), so scene folders, compiled jsons and out/
logs are never shared between shards. The first shard runs in this tree. OD_ROOT points every copy at this build.
Shared and never emptied: RscCache (the mobswap cases write and delete only their own 16 files; they are kept in
one shard), golden files (read only), the binaries.

Cases in client.TIMED (films and timings) run after the parallel phase, one at a time in the first shard's tree,
so they see the same quiet PC as a serial run. The rest is balanced by recorded case times
(out/client_case_times.json, else regress/case_times.json), groups in client.SHARD_GROUPS stay in one shard, and
each shard keeps suite order. Output per shard: out/shards/run_s<slot>.txt and run_serial.txt; the merged report
has one block per case in suite order and the usual "N/M pass (Ns)" line.
"""
import ctypes, json, os, re, shutil, subprocess, sys, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
HARNESS = HERE.parent
OUT = HARNESS / "out"
SHARDS = OUT / "shards"
TIMES = OUT / "client_case_times.json"
SEED = HERE / "case_times.json"
MAX_SHARDS = 4
FOURTH_SHARD_GB = 8.0
GB_PER_SHARD = 1.5
KEEP_FREE_GB = 1.5
DEFAULT_SECS = 15.0
# Cases that leave the reused client unfit for the next case (own cvars, own client, a stop), from --timing runs:
# the case after each started a new client
SPENDERS = {"connectaddr", "rejoin", "madeicon", "clientlog", "odmenu", "relaunch", "turfcache", "cefquit",
            "alerttext"}
SKIP_TOP = {"out", "__pycache__", "tracy-0.13.1"}
SKIP_NAME = re.compile(r"^(state(\.slot\d+)?\.json|.*\.tmp|scene\.prestart\d+\.json)$|__pycache__")
START = re.compile(r"^\[cap\] client\.py: (\S+) starts")
RESULT = re.compile(r"^(PASS|FAIL) (\S+) \((\d+)s\)$")


def free_gb():
    class MS(ctypes.Structure):
        _fields_ = [("len", ctypes.c_ulong), ("load", ctypes.c_ulong), ("total", ctypes.c_ulonglong),
                    ("avail", ctypes.c_ulonglong), ("pf_total", ctypes.c_ulonglong), ("pf_avail", ctypes.c_ulonglong),
                    ("v_total", ctypes.c_ulonglong), ("v_avail", ctypes.c_ulonglong), ("ext", ctypes.c_ulonglong)]
    m = MS()
    m.len = ctypes.sizeof(MS)
    ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(m))
    return m.avail / 2 ** 30


def auto_count():
    # ODH_SHARD_RESERVE_GB: memory for other runs beside the shards (gate's headless checks)
    reserve = float(os.environ.get("ODH_SHARD_RESERVE_GB") or 0)
    free = free_gb() - reserve
    # The 4th shard only with 8 GB free: the user's own server and programs come first
    if free >= FOURTH_SHARD_GB:
        return MAX_SHARDS
    return max(1, min(MAX_SHARDS - 1, int((free - KEEP_FREE_GB) // GB_PER_SHARD)))


def load_times():
    t = {}
    for f in (SEED, TIMES):
        try:
            t.update(json.loads(f.read_text("utf-8")))
        except (OSError, ValueError):
            pass
    return t


def save_times(new):
    """Each case's time: the mean of the last value and the new one (one slow run moves it half way)"""
    try:
        t = json.loads(TIMES.read_text("utf-8"))
    except (OSError, ValueError):
        t = {}
    for k, v in new.items():
        t[k] = round((t[k] + v) / 2, 1) if k in t else v
    sys.path.insert(0, str(HARNESS))
    from probe import write_state
    write_state(TIMES, t, indent=0)


def plan(names, times, n, timed, groups):
    """([cases per shard], serial cases, [seconds per shard])"""
    order = {c: i for i, c in enumerate(names)}
    par = [c for c in names if c not in timed]
    serial = [c for c in names if c in timed]
    units, seen = [], set()
    for g in groups:
        members = [c for c in par if c in g]
        if members:
            units.append(members)
            seen.update(members)
    units += [[c] for c in par if c not in seen]
    secs = lambda u: sum(times.get(c, DEFAULT_SECS) for c in u)  # noqa: E731
    bins, load = [[] for _ in range(n)], [0.0] * n
    for u in sorted(units, key=lambda u: -secs(u)):
        i = load.index(min(load))
        bins[i] += u
        load[i] += secs(u)
    # A case after which the next one needs a new client (about 10 s) goes to its shard's end
    last = lambda c: (c in SPENDERS, order[c])  # noqa: E731
    return [sorted(b, key=last) for b in bins], serial, load


def mirror(dst):
    """Copy the harness to dst where the source file is newer (a json compiled in the copy is kept)"""
    n = 0
    for root, dirs, files in os.walk(HARNESS):
        rel = Path(root).relative_to(HARNESS)
        if rel == Path("."):
            dirs[:] = [d for d in dirs if d not in SKIP_TOP]
        dirs[:] = [d for d in dirs if d != "__pycache__"]
        (dst / rel).mkdir(parents=True, exist_ok=True)
        for f in files:
            if SKIP_NAME.search(f):
                continue
            s, d = Path(root) / f, dst / rel / f
            try:
                if d.exists() and d.stat().st_mtime_ns >= s.stat().st_mtime_ns:
                    continue
                shutil.copy2(s, d)
                n += 1
            except OSError as e:
                print(f"shards: copy {s} failed: {e}")
    # The prestart plan (next case's server ahead) and case times, so a copy is as fast as this tree
    (dst / "out").mkdir(exist_ok=True)
    for f in ("scene_plan.json",):
        if (OUT / f).exists():
            shutil.copy2(OUT / f, dst / "out" / f)
    return n


def blocks(text):
    """{case: (status, secs, [lines])} from one client.py output, cut at its "[cap] ... starts" lines"""
    got, cur, lines = {}, None, []

    def close():
        if cur:
            res = next((RESULT.match(x) for x in lines if RESULT.match(x) and RESULT.match(x)[2] == cur), None)
            got[cur] = (res[1], int(res[3]), lines) if res else ("FAIL", 0, lines + [f"  {cur}: no result line"])
    for ln in text.splitlines():
        m = START.match(ln)
        if m:
            close()
            cur, lines = m[1], []
            continue
        if re.match(r"^\d+/\d+ pass \(", ln) or ln.startswith("[cap] ") or ln.startswith("CAPPED after"):
            continue
        if cur:
            lines.append(ln)
    close()
    return got


def run(a, names, timed, groups):
    t_all = time.time()
    arg = a[a.index("--shards") + 1]
    n = auto_count() if arg == "auto" else max(1, min(MAX_SHARDS, int(arg)))
    slot = int(os.environ.get("ODH_SLOT") or 0)
    raw = a[a.index("--slots") + 1] if "--slots" in a else os.environ.get("ODH_SHARD_SLOTS", "")
    slots = [int(x) for x in raw.split(",") if x.strip()] or [slot + 50 * k for k in range(MAX_SHARDS)]
    if slot not in slots:
        slots = [slot] + slots
    slots = slots[:n]
    n = len(slots)
    passthru = [x for x in a if x in ("--timing", "--no-prestart")]
    times = load_times()
    bins, serial, load = plan(names, times, n, timed, groups)
    print(f"shards: {n} on slots {','.join(map(str, slots))} ({free_gb():.1f} GB free); parallel "
          + ", ".join(f"s{s} {len(b)} cases ~{l / 60:.1f} min" for s, b, l in zip(slots, bins, load))
          + f"; serial {len(serial)} cases ~{sum(times.get(c, DEFAULT_SECS) for c in serial) / 60:.1f} min", flush=True)
    SHARDS.mkdir(parents=True, exist_ok=True)
    od_root = os.environ.get("OD_ROOT") or str(HARNESS.parents[1])
    trees = {slots[0]: HARNESS}
    for s in slots[1:]:
        t0 = time.time()
        trees[s] = SHARDS / f"s{s}"
        k = mirror(trees[s])
        print(f"shards: harness copy for slot {s}: {k} files new ({time.time() - t0:.1f}s)", flush=True)

    def start(s, cases, out):
        env = {**os.environ, "ODH_SLOT": str(s), "OD_ROOT": od_root, "ODH_BACKGROUND": "1",
               "PYTHONIOENCODING": "utf-8", "ODH_SHARD_CHILD": "1"}
        f = open(out, "w", encoding="utf-8")
        p = subprocess.Popen([sys.executable, "-I", "-u", str(trees[s] / "regress" / "client.py"), *cases, *passthru],
                             cwd=trees[s] / "regress", env=env, stdout=f, stderr=subprocess.STDOUT,
                             stdin=subprocess.DEVNULL)
        return p, f

    def watch(runs):
        """Wait for the runs; echo each case result as it comes"""
        pos = {out: 0 for _, _, out, _ in runs}
        while True:
            done = all(p.poll() is not None for p, _, _, _ in runs)
            for p, f, out, tag in runs:
                try:
                    with open(out, encoding="utf-8", errors="replace") as r:
                        r.seek(pos[out])
                        data = r.read()
                except OSError:
                    continue
                cut = data.rfind("\n") + 1
                pos[out] += len(data[:cut].encode("utf-8"))
                for ln in data[:cut].splitlines():
                    if RESULT.match(ln) or ln.startswith("CAPPED") or ln.startswith("Traceback"):
                        print(f"[{tag}] {ln}", flush=True)
            if done:
                break
            time.sleep(2)
        for _, f, _, _ in runs:
            f.close()

    outs, codes = [], {}
    runs = []
    for s, cases in zip(slots, bins):
        if cases:
            out = SHARDS / f"run_s{s}.txt"
            p, f = start(s, cases, out)
            runs.append((p, f, out, f"s{s}"))
            outs.append(out)
    watch(runs)
    for p, _, out, tag in runs:
        codes[tag] = p.returncode
    t_par = time.time() - t_all
    # ODH_SERIAL_HOLD: a file that holds the serial phase back while it exists (the gate's other checks still run)
    hold = os.environ.get("ODH_SERIAL_HOLD")
    if serial and hold and Path(hold).exists():
        print(f"shards: serial phase waits for {hold} to go", flush=True)
        while Path(hold).exists():
            time.sleep(1)
        print(f"shards: serial phase starts after {time.time() - t_all - t_par:.0f}s of waiting", flush=True)
    if serial:
        out = SHARDS / "run_serial.txt"
        print(f"shards: parallel phase done in {t_par:.0f}s; serial phase: {' '.join(serial)}", flush=True)
        p, f = start(slots[0], serial, out)
        watch([(p, f, out, "serial")])
        codes["serial"] = p.returncode
        outs.append(out)
    got = {}
    for out in outs:
        got.update(blocks(out.read_text("utf-8", "replace")))
    print("\n=== merged report (suite order) ===")
    failed = 0
    new_times = {}
    for c in names:
        if c not in got:
            print(f"FAIL {c} (0s)\n  {c}: not run (shard exit codes {codes})")
            failed += 1
            continue
        status, secs, lines = got[c]
        new_times[c] = secs
        failed += status == "FAIL"
        print("\n".join(lines))
    save_times(new_times)
    capped = [t for t, c in codes.items() if c == 124]
    for t, c in codes.items():
        if c not in (0, 1):
            print(f"shards: {t} exit code {c}" + (" (capped)" if c == 124 else ""))
    print(f"shards: parallel {t_par:.0f}s, serial {time.time() - t_all - t_par:.0f}s; outputs in {SHARDS}")
    print(f"{len(names) - failed}/{len(names)} pass ({time.time() - t_all:.0f}s)")
    if capped:
        print("CAPPED after a shard reached the cap")
        return 124
    return 1 if failed else 0
