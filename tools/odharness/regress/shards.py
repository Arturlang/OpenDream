"""client.py --shards N|auto [--slots A,B,C] [case ...]: the client suite in parallel shards, then the quiet phase.

Each shard is its own harness slot (ports, client data, state) and runs from its own copy of the harness
(out/shards/s<slot>/, made again from this tree where a file is newer), so scene folders, compiled jsons and out/
logs are never shared between shards. The first shard runs in this tree. OD_ROOT points every copy at this build.
Shared and never emptied: RscCache (the mobswap cases write and delete only their own 16 files; they are kept in
one shard), golden files (read only), the binaries.

The shards take their next case from one queue (out/shards/queue), the longest cases first, so they end together.
Cases in client.SHARD_GROUPS and client.py's own-client cases (SPENDERS) are taken as one unit. Case times:
out/client_case_times.json, else regress/case_times.json.
After that, on a quiet PC, one at a time in the first shard's tree: the cases in client.QUIET (limits that only hold on
a quiet PC), then each case that failed beside the other shards, once more. One that passes then is counted on its own:
"pass alone only". It leaves the exit code at 0 only for a case in client.TIMED (a limit on time or frames).
Output per shard: out/shards/run_s<slot>.txt, run_quiet.txt, run_alone.txt; the merged report has one block per case
in suite order, a line with every count, and the usual "N/M pass (Ns)" line.
"""
import ctypes, json, os, re, shutil, subprocess, sys, time
from ctypes import wintypes
from pathlib import Path

import ports
from safestart import FLOOR_GB, free_gb, wait_memory

HERE = Path(__file__).resolve().parent
HARNESS = HERE.parent
OUT = HARNESS / "out"
SHARDS = OUT / "shards"
TIMES = OUT / "client_case_times.json"
QUEUE = SHARDS / "queue"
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


class _Display(ctypes.Structure):  # DISPLAY_DEVICEW
    _fields_ = [("cb", wintypes.DWORD), ("name", wintypes.WCHAR * 32), ("text", wintypes.WCHAR * 128),
                ("flags", wintypes.DWORD), ("id", wintypes.WCHAR * 128), ("key", wintypes.WCHAR * 128)]


def screens():
    """The monitors in use. One that goes to sleep or is switched off is taken away by Windows: every client's windows
    move, and a sound device in the monitor goes with it"""
    user, got = ctypes.windll.user32, []
    for i in range(16):
        card, mon = _Display(), _Display()
        card.cb = mon.cb = ctypes.sizeof(_Display)
        if not user.EnumDisplayDevicesW(None, i, ctypes.byref(card), 0):
            break
        if card.flags & 1 and user.EnumDisplayDevicesW(card.name, 0, ctypes.byref(mon), 0):
            got.append(mon.id)
    return got


def units_of(names, times, groups):
    """[[cases kept together]], the longest unit first"""
    order = {c: i for i, c in enumerate(names)}
    units, seen = [], set()
    for g in [*groups, SPENDERS]:
        members = [c for c in names if c in g and c not in seen]
        if members:
            units.append(members)
            seen.update(members)
    units += [[c] for c in names if c not in seen]
    return sorted(units, key=lambda u: (-sum(times.get(c, DEFAULT_SECS) for c in u), order[u[0]]))


def share_plan(trees):
    """Each tree's prestart plan (out/scene_plan.json: the first scene of each case it ran) into all of them: any shard
    can get any case"""
    plan = {}
    for t in trees:
        try:
            plan.update(json.loads((t / "out" / "scene_plan.json").read_text("utf-8")))
        except (OSError, ValueError):
            pass
    for t in trees:
        (t / "out").mkdir(exist_ok=True)
        (t / "out" / "scene_plan.json").write_text(json.dumps(plan, indent=0), "utf-8")


def fill_queue(units):
    shutil.rmtree(QUEUE, ignore_errors=True)
    QUEUE.mkdir(parents=True)
    for i, u in enumerate(units):
        (QUEUE / f"{i:04d}.todo").write_text("\n".join(u), "utf-8")


def take_cases(queue, slot):
    """The cases of the queue for this shard, one after the other. A shard takes a unit by making its .taken file: only
    one can (two shards could both rename the unit's own file)"""
    for f in sorted(Path(queue).glob("*.todo")):
        try:
            with open(f.with_suffix(".taken"), "x") as mark:
                mark.write(str(slot))
        except FileExistsError:
            continue
        yield from f.read_text("utf-8").split()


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
    return n


def blocks(text):
    """{case: (PASS, FAIL or CUT, secs, [lines])} from one client.py output, cut at its "[cap] ... starts" lines.
    CUT: the case ran when its runner ended (the cap, a crash)"""
    got, cur, lines = {}, None, []

    def close():
        if cur:
            res = next((RESULT.match(x) for x in lines if RESULT.match(x) and RESULT.match(x)[2] == cur), None)
            got[cur] = (res[1], int(res[3]), lines) if res else ("CUT", 0, lines)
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


def verdict(names, first, alone, timed):
    """({case: status}, whether the suite passed). first: blocks() of the parallel and quiet phases; alone: of the second
    runs. Status: pass, pass alone only, fail, cut off, not run. Every case has exactly one"""
    status = {}
    for c in names:
        a = first.get(c, ("NONE",))[0]
        if a == "PASS":
            status[c] = "pass"
        elif a in ("FAIL", "CUT") and alone.get(c, ("NONE",))[0] == "PASS":
            status[c] = "pass alone only"
        else:
            status[c] = {"FAIL": "fail", "CUT": "cut off", "NONE": "not run"}[a]
    return status, all(s == "pass" or (s == "pass alone only" and c in timed) for c, s in status.items())


def summary(status):
    """One line whose counts add up to the number of cases"""
    parts = []
    for s in ("pass", "pass alone only", "fail", "cut off", "not run"):
        got = [c for c, x in status.items() if x == s]
        if got or s in ("pass", "fail"):
            parts.append(f"{len(got)} {s}" + (f" ({' '.join(got)})" if got and s != "pass" else ""))
    return f"{len(status)} cases: " + ", ".join(parts)


def run(a, names, quiet, timed, groups):
    t_all = time.time()
    arg = a[a.index("--shards") + 1]
    wait_memory("scene", "(client suite)")
    n = auto_count() if arg == "auto" else max(1, min(MAX_SHARDS, int(arg)))
    slot = int(os.environ.get("ODH_SLOT") or 0)
    raw = a[a.index("--slots") + 1] if "--slots" in a else os.environ.get("ODH_SHARD_SLOTS", "")
    slots = [int(x) for x in raw.split(",") if x.strip()] or [slot + 50 * k for k in range(MAX_SHARDS)]
    if slot not in slots:
        slots = [slot] + slots
    ranges = ports.reserved("tcp") + ports.reserved("udp")
    blocked = [s for s in slots if len(ports.pick(s, ranges)[0]) < len(ports.MOVES)]
    if blocked:
        print(f"shards: left out slots {','.join(map(str, blocked))}: Windows reserves their ports", flush=True)
    slots = [s for s in slots if s not in blocked][:n]
    if not slots:
        print("shards: no slot with free ports, nothing was run")
        return 1
    n = len(slots)
    passthru = [x for x in a if x in ("--timing", "--no-prestart")]
    times = load_times()
    beside = [c for c in names if c not in quiet]
    alone_first = [c for c in names if c in quiet]
    secs = lambda u: sum(times.get(c, DEFAULT_SECS) for c in u) / 60  # noqa: E731
    print(f"shards: {n} on slots {','.join(map(str, slots))} ({free_gb():.1f} GB free); {len(beside)} cases in parallel, "
          f"~{secs(beside) / n:.1f} min; {len(alone_first)} on a quiet PC, ~{secs(alone_first):.1f} min", flush=True)
    SHARDS.mkdir(parents=True, exist_ok=True)
    fill_queue(units_of(beside, times, groups))
    od_root = os.environ.get("OD_ROOT") or str(HARNESS.parents[1])
    trees = {slots[0]: HARNESS}
    for s in slots[1:]:
        t0 = time.time()
        trees[s] = SHARDS / f"s{s}"
        k = mirror(trees[s])
        print(f"shards: harness copy for slot {s}: {k} files new ({time.time() - t0:.1f}s)", flush=True)
    share_plan(trees.values())
    low, seen, changes = [free_gb()], [screens()], []

    def start(s, args, out):
        env = {**os.environ, "ODH_SLOT": str(s), "OD_ROOT": od_root, "ODH_BACKGROUND": "1",
               "PYTHONIOENCODING": "utf-8", "ODH_SHARD_CHILD": "1"}
        f = open(out, "w", encoding="utf-8")
        p = subprocess.Popen([sys.executable, "-I", "-u", str(trees[s] / "regress" / "client.py"), *args, *passthru],
                             cwd=trees[s] / "regress", env=env, stdout=f, stderr=subprocess.STDOUT,
                             stdin=subprocess.DEVNULL)
        return p, f, out

    def watch(runs):
        """Wait for the runs [(process, file, path, tag)]; echo each case result as it comes"""
        pos = {out: 0 for _, _, out, _ in runs}
        while True:
            done = all(p.poll() is not None for p, _, _, _ in runs)
            low[0] = min(low[0], free_gb())
            now = screens()
            if now != seen[0]:
                seen[0] = now
                changes.append(time.time())
                print(f"shards: the monitors changed at {time.time() - t_all:.0f}s: {len(now)} in use", flush=True)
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
                    m = RESULT.match(ln)
                    if m and m[1] == "FAIL" and any(c > time.time() - int(m[3]) - 60 for c in changes):
                        shaken.add(m[2])
                    if m or ln.startswith(("CAPPED", "STOPPED", "memory:", "  probe: slow", "client replaced", "client started")):
                        print(f"[{tag}] {ln}", flush=True)
            if done:
                break
            time.sleep(1)
        for p, f, _, tag in runs:
            f.close()
            codes[tag] = p.returncode

    def phase(cases, tag):
        """The cases one at a time on the first slot: blocks()"""
        if not cases:
            return {}
        print(f"shards: {tag} phase at {time.time() - t_all:.0f}s: {' '.join(cases)}", flush=True)
        out = SHARDS / f"run_{tag}.txt"
        watch([(*start(slots[0], cases, out), tag)])
        return blocks(out.read_text("utf-8", "replace"))

    codes, got, shaken = {}, {}, set()  # shaken: failed in the minute after the monitors changed
    if beside:
        runs = [(*start(s, ["--queue", str(QUEUE)], SHARDS / f"run_s{s}.txt"), f"s{s}") for s in slots]
        watch(runs)
        share_plan(trees.values())
        for _, _, out, _ in runs:
            got.update(blocks(out.read_text("utf-8", "replace")))
    t_par = time.time() - t_all
    # ODH_SERIAL_HOLD: a file that holds the quiet phase back while it exists (the gate's other checks still run)
    hold = os.environ.get("ODH_SERIAL_HOLD")
    if hold and Path(hold).exists():
        print(f"shards: the quiet phase waits for {hold} to go", flush=True)
        while Path(hold).exists():
            time.sleep(1)
    t0 = time.time()
    got.update(phase(alone_first, "quiet"))
    failed = [c for c in names if got.get(c, ("NONE",))[0] in ("FAIL", "CUT", "NONE")
              and (c not in quiet or c in shaken)]
    t_quiet = time.time() - t0
    t0 = time.time()
    alone = phase(failed, "alone")
    t_alone = time.time() - t0
    for c in failed:  # one that no shard came to (a shard crashed) has its first run now
        if c not in got and c in alone:
            got[c] = alone.pop(c)

    status, ok = verdict(names, got, alone, timed | shaken)
    print("\n=== merged report (suite order) ===")
    for c in names:
        s = status[c]
        if s == "not run":
            print(f"FAIL {c} (0s)\n  {c}: not run (shard exit codes {codes})")
            continue
        _, secs_, lines = got[c]
        if s == "cut off":
            print("\n".join([*lines, f"FAIL {c} (0s)", f"  {c}: cut off while it ran (shard exit codes {codes})"]))
        elif s == "pass alone only":
            print("\n".join(alone[c][2]))
            why = next((x.strip() for i, x in enumerate(lines) if i and lines[i - 1].startswith("FAIL ")), "cut off")
            when = "as the monitors changed" if c in shaken else "beside the other shards"
            print(f"  {c}: FAILED {when}, passed alone. It failed with: {why}")
        else:
            print("\n".join(lines))
            if c in alone:
                print(f"  {c}: failed again alone")
    save_times({c: got[c][1] for c in names if got.get(c, ("NONE",))[0] == "PASS"})
    capped = [t for t, c in codes.items() if c == 124]
    for t, c in codes.items():
        if c not in (0, 1):
            print(f"shards: {t} exit code {c}" + (" (capped)" if c == 124 else ""))
    print(f"shards: parallel {t_par:.0f}s, quiet {t_quiet:.0f}s, alone {t_alone:.0f}s; least free memory {low[0]:.1f} GB "
          f"(a start waits under {FLOOR_GB['scene']:g}); outputs in {SHARDS}")
    print(summary(status))
    good = sum(s.startswith("pass") for s in status.values())
    print(f"{good}/{len(names)} pass ({time.time() - t_all:.0f}s)")
    if capped:
        print("CAPPED after a shard reached the cap")
        return 124
    return 0 if ok else 1
