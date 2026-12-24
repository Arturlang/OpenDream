"""Gate: build what changed, run the checks the change can break, and compare failing cases with the
known failures by name (not by count): the committed gate_known.json. See README.md "Gate".

    python -I gate.py [--checks a,b] [--all] [--accept] [--no-build] [--force]
    python -I gate.py bisect <good> [<bad>] --checks a,b --case TEXT

Checks: sandbox, regress, client, smoke, render, parity:<suite> (default suites: geometry global text vars types),
tground (opt-in only: /tg/ round start with a readied player, MC health; env TGROUND_GAME for the tg copy).
sandbox: the engine's load check over the client (normal build on our engine, launcher build on the official one;
tools/stockengine/stock.py), about 15 s.
A check runs again only when one of its inputs (built binaries, its own tool files) is newer than at its last
run; otherwise its last result is reused. --force runs every selected check. Exit 1 when a case fails that
is not in gate_known.json (no entry for a check: every failing case is new). --accept writes the current
failures there (commit it).

bisect copies this harness out of the tree (old commits may not have it), then runs `git bisect run` with one
step per commit: build (exit 125 = skip when it does not build), run the checks, bad when a failing case
contains TEXT.
"""
import hashlib, json, os, re, shutil, subprocess, sys, threading, time
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import fingerprint  # noqa: E402
from probe import read_state, write_state  # noqa: E402
OD =Path(os.environ.get("OD_ROOT", HERE.parents[1]))
OUT = HERE / "out" / "gate"
STATE = OUT / "state.json"
# The known failures, by check: committed. A failing case not in it fails the gate (with no list, every one).
KNOWN = HERE / "gate_known.json"
BUILDS = OUT / "builds.json"
PARITY_SUITES = ["geometry", "global", "text", "vars", "types"]

# Project -> (build name, output, source roots). Sources newer than the output (or than at its last build) mean
# a build is due. DMCompiler references only Robust.Shared.Maths (not OpenDreamShared).
PROJECTS = {
    "compiler": ("DMCompiler", "bin/DMCompiler/DMCompiler.dll", ["DMCompiler", "RobustToolbox/Robust.Shared.Maths"]),
    "server": ("OpenDreamServer", "bin/Content.Server/OpenDreamRuntime.dll",
               ["OpenDreamRuntime", "OpenDreamServer", "OpenDreamShared", "RobustToolbox/Robust.Server",
                "RobustToolbox/Robust.Shared"]),
    "client": ("OpenDreamClient", "bin/Content.Client/OpenDreamClient.dll",
               ["OpenDreamClient", "OpenDreamShared", "RobustToolbox/Robust.Client", "RobustToolbox/Robust.Shared",
                "RobustToolbox/Robust.Client.WebView"]),
}
SOURCE_EXT = (".cs", ".csproj", ".dm", ".xaml", ".props", ".targets")


def newest(paths, ext=None):
    t = 0.0
    for p in paths:
        p = Path(p)
        if p.is_file():
            t = max(t, p.stat().st_mtime)
            continue
        for root, dirs, files in os.walk(p):
            dirs[:] = [d for d in dirs if d not in ("bin", "obj", ".git", "out", "build", "__pycache__")]
            for f in files:
                if ext is None or f.endswith(ext):
                    t = max(t, os.stat(os.path.join(root, f)).st_mtime)
    return t


def build(names):
    for name in names:
        project, output, roots = PROJECTS[name]
        out = OD / output
        src = newest([OD / r for r in roots], SOURCE_EXT)
        built = read_state(BUILDS)
        if out.exists() and (out.stat().st_mtime >= src or built.get(name) == [str(out), src]):
            continue
        t0 = time.time()
        r = subprocess.run(["dotnet", "build", project, "-c", "Tools", "--nologo", "--no-restore",
                            "-p:RunAnalyzers=false", "-p:NuGetAudit=false"], cwd=OD, capture_output=True, text=True,
                           encoding="utf-8", errors="replace")
        errors = sorted({ln.strip() for ln in r.stdout.splitlines() if re.search(r": error [A-Z]+\d+", ln)})
        if r.returncode or errors:
            print(f"build {project} FAILED:\n" + "\n".join(errors[:15]))
            return False
        # dotnet leaves the dll alone when nothing changed: keep the sources' stamp of this build (no touch; a
        # touch made every compiled json look stale)
        built = read_state(BUILDS)
        built[name] = [str(out), src]
        OUT.mkdir(parents=True, exist_ok=True)
        write_state(BUILDS, built, indent=1)
        print(f"built {project} in {time.time() - t0:.0f}s", flush=True)
    return True


_hash_memo = {}


def bin_id(name):
    """Content hash of a project's built files: the compiler's (fingerprint.compiler_id), else every dll and exe
    in the output folder. A build that wrote the same bytes keeps the id, so the checks are not run again."""
    if name == "compiler":
        return fingerprint.compiler_id()
    h = hashlib.blake2b(digest_size=16)
    for p in sorted((OD / PROJECTS[name][1]).parent.iterdir()):
        if p.suffix not in (".dll", ".exe") or not p.is_file():
            continue
        st = p.stat()
        key = (str(p), st.st_size, st.st_mtime_ns)
        if key not in _hash_memo:
            _hash_memo[key] = fingerprint.read_hash(p)
        h.update(f"{p.name}:{_hash_memo[key]}\n".encode())
    return h.hexdigest()


def bin_stamp(*names):
    return " ".join(bin_id(n) for n in names)


def run_py(args, cwd):
    return subprocess.run([sys.executable, "-I", "-u", *map(str, args)], cwd=cwd, capture_output=True, text=True,
                          encoding="utf-8", errors="replace")


# A failing "case" that says the runner itself failed (exit code, crash, no result, 0 cases). It always fails the
# gate, known or not, and is never accepted (HARNESS-9).
RUNNER = "(runner) "


def tail(r):
    lines = [ln.strip() for ln in ((r.stderr or "") + "\n" + (r.stdout or "")).splitlines() if ln.strip()]
    err = [ln for ln in (r.stderr or "").splitlines() if ln.strip()]
    return (err or lines or ["no output"])[-1][:200]


def runner_error(r, total, fails, codes=(0, 1)):
    """{RUNNER reason} when the run is not a real result, else {}. total: cases run, None when no summary."""
    why = []
    if r.returncode not in codes:
        why.append(f"exit code {r.returncode}")
    if "Traceback (most recent call last)" in (r.stderr or "") + (r.stdout or ""):
        why.append("crashed")
    if total is None:
        why.append("no summary line")
    elif total == 0:
        why.append("0 cases run")
    if r.returncode and not fails and not why:
        why.append(f"exit code {r.returncode} with no failing case")
    return {f"{RUNNER}{', '.join(why)}: {tail(r)}"} if why else set()


def summary(r, pattern):
    """(passed, total) from the runner's summary line, or (None, None)"""
    m = re.search(pattern, r.stdout or "", re.M)
    return (int(m[1]), int(m[2])) if m else (None, None)


# Each check: (projects it needs, extra inputs, runner returning the set of failing case names)
def check_regress():
    r = run_py([HERE / "regress" / "regress.py"], HERE / "regress")
    out = (r.stdout or "").splitlines()
    fails = {ln[5:].strip() for ln in out if ln.startswith("FAIL ")}
    fails |= {ln.strip() for ln in out if re.match(r"^\S+: (no golden|BYOND gave no result)", ln)}
    return fails | runner_error(r, summary(r, r"^(\d+)/(\d+) pass$")[1], fails)


def check_parity(suite):
    # run.py --od-only writes parity_<suite>.txt (__quick is --procs); remove the old one so a failed run shows
    report = HERE / "out" / f"parity_{suite}.txt"
    report.unlink(missing_ok=True)
    r = run_py([HERE / "parity" / "run.py", suite, "--od-only"], HERE / "parity")
    if not report.exists():
        return {f"{RUNNER}no report: {tail(r)}"}
    fails = {ln[7:].strip() for ln in report.read_text("utf-8", "replace").splitlines() if ln.startswith("[fail] ")}
    m = re.search(r"^TOTAL\s+([\d\s]+)$", r.stdout or "", re.M)
    total = sum(map(int, m[1].split())) if m else None
    return fails | runner_error(r, total, fails, codes=(0,))


SMOKE_OUT = HERE / "out" / "smoke"


def check_smoke():
    od_file = SMOKE_OUT / "od.json"
    od_file.unlink(missing_ok=True)  # an old one must not stand for this run
    r = run_py([HERE / "smoke" / "smoke.py"], HERE / "smoke")
    try:
        od = json.loads(od_file.read_text("utf-8"))
    except (OSError, ValueError):
        return {f"{RUNNER}exit code {r.returncode}, no od.json: {tail(r)}"}
    bad = runner_error(r, len(od.get("tests", {})), {"?"})
    if bad:
        return bad
    by_file = SMOKE_OUT / "byond.json"
    by = json.loads(by_file.read_text("utf-8")) if by_file.exists() else {"notices": []}
    fails = {f"test {k}" for k, v in od["tests"].items() if v["status"] == 1}
    fails |= {f"runtime {x}" for x in od["runtimes"]}
    # A test BYOND ran that has no result on OD did not finish there (it left no FAIL either)
    fails |= {f"no result {k}" for k in by.get("tests", {}) if k not in od["tests"]}
    # A notice records a value; it fails only when BYOND logged a different one
    fails |= {f"notice {x}" for x in set(od["notices"]) - set(by["notices"])}
    return fails


def check_client():
    # Shards by free memory (regress/shards.py): one slot alone took 38-41 min, over the 30 min cap
    r = run_py([HERE / "regress" / "client.py", "--shards", os.environ.get("ODH_GATE_SHARDS", "auto")], HERE / "regress")
    fails, case = set(), None
    for ln in (r.stdout or "").splitlines():
        m = re.match(r"(PASS|FAIL) (\S+) \(", ln)
        if m:
            case = m[2] if m[1] == "FAIL" else None
        elif case and ln.startswith(f"  {case}"):
            fails.add(ln.strip())
    return fails | runner_error(r, summary(r, r"^(\d+)/(\d+) pass \(")[1], fails)


def check_render():
    r = run_py([HERE / "parity" / "render.py", "render"], HERE / "parity")
    fails = {ln.strip()[5:75].strip() for ln in (r.stdout or "").splitlines() if ln.strip().startswith("FAIL ")}
    return fails | runner_error(r, summary(r, r"^\S+: (\d+)/(\d+) cells pass")[1], fails, codes=(0,))


def check_sandbox():
    """tools/stockengine/stock.py check: the engine's load check over the normal and the launcher client build"""
    r = run_py([OD / "tools" / "stockengine" / "stock.py", "check"], OD / "tools" / "stockengine")
    out = (r.stdout or "").splitlines()
    fails = {re.sub(r"  @ .*$", "", ln[6:].strip()) for ln in out if ln.startswith("ERROR ")}
    m = re.search(r"^SANDBOX CHECK: (\d+) errors", r.stdout or "", re.M)
    return fails | runner_error(r, 1 if m else None, fails)


# Checks that run only when named in --checks
OPT_IN = {"tground"}
TGROUND_GAME = Path(os.environ.get("TGROUND_GAME", r"E:\GithubRepos\_agent-copies\tg-mcqueue"))


def check_tground():
    """tground/tground.py: a /tg/ round with a readied player, the MC watched for 60 s (TG-41). Opt-in: minutes."""
    r = run_py([HERE / "tground" / "tground.py", "--game", TGROUND_GAME], HERE / "tground")
    out = (r.stdout or "").splitlines()
    fails = {ln.strip()[2:] for ln in out if ln.startswith("  ! ")}
    fails |= {"runtime " + ln.strip()[4:].split(None, 1)[-1] for ln in out if ln.startswith("  NEW ")}
    if not any(ln.startswith("tground: ") for ln in out):
        return {f"{RUNNER}exit code {r.returncode}, no result line: {tail(r)}"}
    return fails | runner_error(r, 1, fails)


def checks():
    c = {
        "regress": (["compiler", "server"], [HERE / "regress"], check_regress),
        "smoke": (["compiler", "server"], [HERE / "smoke", Path(r"E:\GithubRepos\TerraGov-Marine-Corps\code")],
                  check_smoke),
        "client": (["compiler", "server", "client"], [HERE / "regress" / "client.py", HERE / "probe.py", HERE / "clientshot.py",
                                                     HERE / "scenes"], check_client),
        "render": (["compiler", "server", "client"], [HERE / "parity" / "specs" / "render"], check_render),
        "sandbox": (["client"], [OD / "tools" / "stockengine", OD / "tools" / "SandboxCheck",
                                 OD / "OpenDreamClient" / "StockEngine"], check_sandbox),
        # Opt-in (not in the default set): a tg compile and init take minutes
        "tground": (["compiler", "server", "client"], [HERE / "tground", TGROUND_GAME / "code",
                                                       TGROUND_GAME / "tgstation.dme"], check_tground),
    }
    for s in PARITY_SUITES:
        c[f"parity:{s}"] = (["compiler", "server"], [HERE / "parity" / "specs" / s, HERE / "parity" / "golden"],
                            lambda s=s: check_parity(s))
    return c


def load(p):
    return json.loads(p.read_text("utf-8")) if p.exists() else {}


def case_name(x):
    """A failing case's name with no worktree path: regress adds its server log path"""
    x = re.sub(r" \(server log: [^)]*\)$", "", x)
    for root in {str(OD), str(OD).replace("\\", "/")}:
        x = x.replace(root, "<OD>")
    return x


CAP = None  # runcap, set when run as a script


def opt(a, name, default=None):
    return a[a.index(name) + 1] if name in a else default


def gate(a):
    all_checks = checks()
    names = opt(a, "--checks", "").split(",") if "--checks" in a else (
        [n for n in all_checks if n not in OPT_IN] if "--all" in a else ["sandbox", "regress", "client", "smoke", *[f"parity:{s}" for s in PARITY_SUITES]])
    unknown = [n for n in names if n not in all_checks]
    if unknown:
        raise SystemExit(f"unknown checks {unknown}; known: {', '.join(all_checks)}")
    need = sorted({p for n in names for p in all_checks[n][0]})
    if "--no-build" not in a and not build(need):
        return 125
    OUT.mkdir(parents=True, exist_ok=True)
    state, known = read_state(STATE), load(KNOWN)
    worse = False
    t_all = time.time()
    stamps = {n: f"{bin_stamp(*all_checks[n][0])} {newest(all_checks[n][1])}" for n in names}
    stale = [n for n in names if not (state.get(n) and state[n]["stamp"] == stamps[n] and "--force" not in a)]
    # The client check (about 20 min sharded) runs beside the headless checks, so the gate fits the 30 min cap; its
    # serial phase (films and timings) waits for them to end (ODH_SERIAL_HOLD)
    side = [n for n in stale if n in ("regress", "smoke") or n.startswith("parity:")]
    side_run = None
    if "client" in stale and side:
        hold = OUT / f"client_serial{os.environ.get('ODH_SLOT') or ''}.hold"
        hold.write_text("gate", "utf-8")
        import atexit
        atexit.register(hold.unlink, missing_ok=True)  # a gate that fails must not hold the client run
        os.environ["ODH_SERIAL_HOLD"] = str(hold)
        os.environ.setdefault("ODH_SHARD_RESERVE_GB", "2")
        side_run = {"hold": hold}

        def run_client():
            t0 = time.time()
            side_run["fails"] = check_client()
            side_run["secs"] = time.time() - t0
        side_run["thread"] = threading.Thread(target=run_client, daemon=True)
        side_run["thread"].start()
        names = [n for n in names if n != "client"] + ["client"]
        print(f"gate: client check runs beside {', '.join(side)}", flush=True)
    if CAP:
        CAP.plan(names)
    for n in names:
        if CAP:
            CAP.case(n)
        projects, extra, runner = all_checks[n]
        stamp = stamps[n]
        if side_run and n == "client":
            side_run["hold"].unlink(missing_ok=True)
            side_run["thread"].join()
            fails, secs, note = side_run["fails"], side_run["secs"], " (beside the others)"
            state[n] = {"stamp": stamp, "fails": sorted(fails), "secs": secs}
            write_state(STATE, state, indent=1)
        elif n not in stale:
            fails, secs, note = set(state[n]["fails"]), 0.0, " (cached)"
        else:
            t0 = time.time()
            fails = runner()
            secs, note = time.time() - t0, ""
            state[n] = {"stamp": stamp, "fails": sorted(fails), "secs": secs}
            write_state(STATE, state, indent=1)
        if side_run and n in side and all(x in [m for m in names[:names.index(n) + 1]] for x in side):
            side_run["hold"].unlink(missing_ok=True)  # the last headless check is done
        broken = sorted(x for x in fails if x.startswith(RUNNER))
        fails = {case_name(x) for x in fails - set(broken)}
        old = set(known.get(n, []))
        new_fail, new_pass = sorted(fails - old), sorted(old - fails)
        worse |= bool(new_fail or broken)
        if CAP:
            CAP.done(n, not (new_fail or broken), secs)
        print(f"{'FAIL' if new_fail or broken else 'ok  '} {n:18} {len(fails):5} failing, {len(new_fail)} new, "
              f"{len(new_pass) if not broken else '?'} fixed  {secs:5.0f}s{note}", flush=True)
        for x in broken:
            print(f"       ! {x[:300]}")
        for x in new_fail[:15]:
            print(f"       + {x[:160]}")
        for x in new_pass[:5] if not broken else []:
            print(f"       - {x[:160]}")
    if "--accept" in a:
        for n in names:
            known[n] = sorted({case_name(x) for x in state[n]["fails"] if not x.startswith(RUNNER)})
        write_state(KNOWN, known, indent=1)
        print(f"known failures written to {KNOWN.name}: commit it")
    print(f"gate: {'NEW FAILURES' if worse else 'ok'} in {time.time() - t_all:.0f}s")
    if "--case" in a:
        text = opt(a, "--case")
        return 1 if any(text in x for n in names for x in state[n]["fails"]) else 0
    return 1 if worse else 0


def bisect(a):
    good = a[1]
    bad = a[2] if len(a) > 2 and not a[2].startswith("--") else "HEAD"
    if "--case" not in a or "--checks" not in a:
        raise SystemExit("bisect needs --checks and --case TEXT")
    dirty = subprocess.run(["git", "status", "--porcelain", "--untracked-files=no"], cwd=OD, capture_output=True,
                           text=True).stdout.strip()
    if dirty:
        raise SystemExit("bisect needs a clean tree (tracked files). Commit or stash first:\n" + dirty)
    copy = OUT / "harness"
    shutil.rmtree(copy, ignore_errors=True)
    shutil.copytree(HERE, copy, ignore=shutil.ignore_patterns("out", "build", "__pycache__", "state.json", "state.slot*.json"))
    step = [sys.executable, "-I", str(copy / "gate.py"), "--force", *[x for x in a[1:] if x not in (good, bad)]]
    env = dict(os.environ, OD_ROOT=str(OD))
    subprocess.run(["git", "bisect", "start", bad, good], cwd=OD, check=True)
    try:
        subprocess.run(["git", "bisect", "run", *step], cwd=OD, env=env)
        subprocess.run(["git", "bisect", "log"], cwd=OD)
    finally:
        subprocess.run(["git", "bisect", "reset"], cwd=OD)
    return 0


if __name__ == "__main__":
    args = sys.argv[1:]
    import runcap
    CAP = runcap.start("gate")
    sys.exit(bisect(args) if args[:1] == ["bisect"] else gate(args))
