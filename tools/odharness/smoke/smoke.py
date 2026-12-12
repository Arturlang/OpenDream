"""TGMC smoke test: TGMC's unit tests plus tests.dm, run on OpenDream and compared with BYOND. See README.md.

    python -I smoke.py [--game DIR] [--full] [--byond | --od-only] [--save-baseline] [--json OUT]

Builds odsmoke.dme in out/smoke/world (junctions to the game folders) (UNIT_TESTS on, tests.dm included), compiles it when sources changed, runs
it headless and reads data/unit_tests.json plus the runtime and notice lines. The BYOND result is cached until
the dmb changes (--byond forces a run). Exit 1 when OD has a test result, notice or runtime that BYOND does not.
"""
import hashlib, json, os, re, shutil, sys, time
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE.parent / "parity"))
sys.path.insert(0, str(HERE.parent / "perf"))
import perf  # noqa: E402
import procs  # noqa: E402

OUT = HERE.parent / "out" / "smoke"
GAME = Path(r"E:\GithubRepos\TerraGov-Marine-Corps")
TIMEOUT = 600
RUNTIME_RX = re.compile(r"Runtime in (\S*?),(\d+): (.*)")


def opt(a, name, default=None):
    return a[a.index(name) + 1] if name in a else default


WORK = HERE.parent / "out" / "smoke" / "world"


def make_work(game):
    """A folder with junctions to the game's folders and its own odsmoke.dme, so nothing is written to the game's
    root (other builds there pick up stray .dme files). Builds, data/ and logs stay in the work folder."""
    import subprocess
    WORK.mkdir(parents=True, exist_ok=True)
    for entry in game.iterdir():
        if entry.name in (".git", "data", "tmp") or entry.name.startswith("odsmoke"):
            continue
        link = WORK / entry.name
        if entry.is_dir():
            # A junction left by a run with another --game points there: it is made again (os.rmdir takes only
            # the junction, not the folder it points to)
            if link.is_junction() and Path(os.readlink(link)).resolve() != entry.resolve():
                os.rmdir(link)
            if not link.exists():
                subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(entry)], capture_output=True, check=True)
        elif entry.suffix.lower() in (".dll", ".dm", ".dmf", ".toml") and (
                not link.exists() or link.stat().st_mtime != entry.stat().st_mtime):
            shutil.copy2(entry, link)
    (WORK / "data").mkdir(exist_ok=True)
    # Old copies left in the game root by earlier versions of this tool
    for stray in game.glob("odsmoke*"):
        stray.unlink()

    src = (game / "tgmc.dme").read_text("utf-8", "replace")
    shutil.copy(HERE / "tests.dm", WORK / "odsmoke_tests.dm")
    text = "#define UNIT_TESTS\n" + src + '\n#include "odsmoke_tests.dm"\n'
    dme = WORK / "odsmoke.dme"
    if not dme.exists() or dme.read_text("utf-8", "replace") != text:
        dme.write_text(text, "utf-8")
    return WORK


def compile_if_needed(game, engine):
    target = game / ("odsmoke.json" if engine == "od" else "odsmoke.dmb")
    record = None
    if engine == "od":  # by content: fingerprint.py
        fresh, _, record = perf.fingerprint.check(target, game / "odsmoke.dme",
                                                  perf.odh.od_compile_args([], "odsmoke.dme"))
    else:
        newest = max(perf.newest_source(game, "odsmoke.dme"), (HERE / "tests.dm").stat().st_mtime)
        fresh = target.exists() and target.stat().st_mtime > newest
    if fresh:
        return False
    print(f"{engine}: compiling odsmoke.dme", flush=True)
    t0 = time.time()
    (perf.compile_od if engine == "od" else perf.compile_byond)(game, "odsmoke.dme")
    if record:
        record()
    print(f"{engine}: compiled in {time.time() - t0:.0f}s", flush=True)
    return True


def read_lines(paths):
    out = []
    for p in paths:
        if p.exists():
            out += p.read_text("utf-8", "replace").splitlines()
    return out


TEST_LINE_RX = re.compile(r"\b(PASS|FAIL): (/datum/unit_test/\S+)")


def run(game, engine, fast=True, timeout=TIMEOUT):
    logdir = game / "data" / "logs" / f"odsmoke_{engine}"
    shutil.rmtree(logdir, ignore_errors=True)
    result = game / "data" / "unit_tests.json"
    if result.exists():
        result.unlink()
    log = OUT / f"server_{engine}.log"
    target = game / ("odsmoke.json" if engine == "od" else "odsmoke.dmb")
    t0 = time.time()
    params = f"log-directory=odsmoke_{engine}" + ("&odsmoke_fast=1" if fast else "")
    perf.spawn_server(engine, game, target, log, params)
    try:
        while time.time() - t0 < timeout:
            if result.exists():
                time.sleep(0.5)  # let the write finish
                break
            time.sleep(0.5)
    finally:
        procs.stop()
    secs = time.time() - t0
    lines = read_lines([log, *sorted(logdir.rglob("*.log"))])
    if result.exists():
        tests = {k: {"status": v["status"], "message": v.get("message", "")}
                 for k, v in json.loads(result.read_text("utf-8", "replace")).items()}
    else:
        # Timed out or crashed: keep the tests that finished, and mark the run
        tests = {}
        for ln in lines:
            m = TEST_LINE_RX.search(ln)
            if m:
                tests[m.group(2)] = {"status": 0 if m.group(1) == "PASS" else 1, "message": ""}
        tests["(run did not finish)"] = {"status": 1, "message": f"no data/unit_tests.json after {secs:.0f}s, log {log}"}
        print(f"{engine}: did not finish in {secs:.0f}s; {len(tests) - 1} tests done")
    runtimes, notices = set(), set()
    for ln in lines:
        m = RUNTIME_RX.search(ln)
        if m:
            runtimes.add(f"{m.group(1)},{m.group(2)}: {m.group(3).strip()}")
        elif "::notice " in ln:
            # Drop the map title: TGMC picks a random map each boot
            notices.add(re.sub(r",title=[^:]*:", ":", ln[ln.index("::notice "):].strip()))
    print(f"{engine}: {len(tests)} tests, {len(runtimes)} distinct runtimes in {secs:.0f}s", flush=True)
    return {"secs": secs, "tests": tests, "runtimes": sorted(runtimes), "notices": sorted(notices)}


def status_name(s):
    return {0: "PASS", 1: "FAIL", 2: "SKIP"}.get(s, str(s))


def compare(od, by, base):
    """Lines that differ. Each list is one kind of problem."""
    rep = {"od_fail_by_pass": [], "new_fail": [], "new_pass": [], "od_runtime_only": [], "new_runtime": [],
           "notice_diff": []}
    for name, t in sorted(od["tests"].items()):
        b = by["tests"].get(name) if by else None
        if b and t["status"] != b["status"]:
            rep["od_fail_by_pass"].append(f"{name}: OD {status_name(t['status'])}, BYOND {status_name(b['status'])}"
                                          f" | {t['message'].strip()[:200]}")
        old = base["tests"].get(name) if base else None
        if old and old["status"] != t["status"]:
            (rep["new_fail"] if t["status"] == 1 else rep["new_pass"]).append(name)
    if by:
        rep["od_runtime_only"] = sorted(set(od["runtimes"]) - set(by["runtimes"]))
        rep["notice_diff"] = sorted(set(od["notices"]) ^ set(by["notices"]))
    if base:
        rep["new_runtime"] = sorted(set(od["runtimes"]) - set(base["runtimes"]))
    return rep


def main(a):
    game = Path(opt(a, "--game", str(GAME)))
    OUT.mkdir(parents=True, exist_ok=True)
    game = make_work(game)
    fast = "--full" not in a

    by_file = OUT / "byond.json"
    by = json.loads(by_file.read_text()) if by_file.exists() else None
    tests_hash = hashlib.sha1((HERE / "tests.dm").read_bytes() + (b"full" if not fast else b"")).hexdigest()
    by_fresh = by and by.get("tests_hash") == tests_hash
    # --od-only: no BYOND compile or run; compare with byond.json as it is (it may be older than the game)
    if "--od-only" in a:
        pass
    elif compile_if_needed(game, "byond") or "--byond" in a or not by_fresh:
        by = run(game, "byond", fast)
        if by:
            by["tests_hash"] = tests_hash
            by_file.write_text(json.dumps(by, indent=1))

    compile_if_needed(game, "od")
    od = run(game, "od", fast, TIMEOUT if fast else 3600)
    if od is None:
        return 1
    (OUT / "od.json").write_text(json.dumps(od, indent=1))
    base_file = OUT / "od_baseline.json"
    base = json.loads(base_file.read_text()) if base_file.exists() else None
    rep = compare(od, by, base)
    if "--json" in a:
        Path(opt(a, "--json")).write_text(json.dumps(rep, indent=1))

    titles = {"od_fail_by_pass": "test result differs from BYOND", "new_fail": "newly failing (vs baseline)",
              "new_pass": "newly passing (vs baseline)", "od_runtime_only": "runtimes on OD only",
              "new_runtime": "new runtimes (vs baseline)", "notice_diff": "notices that differ from BYOND"}
    for k, title in titles.items():
        if rep[k]:
            print(f"\n{title} ({len(rep[k])}):")
            for ln in rep[k][:40]:
                print("  " + ln)
    if "--save-baseline" in a:
        shutil.copy(OUT / "od.json", base_file)
        print("baseline saved")
    bad = rep["new_fail"] or rep["new_runtime"] or (not base and (rep["od_fail_by_pass"] or rep["od_runtime_only"]))
    print(f"\nsmoke: {'FAIL' if bad else 'OK'} ({len(od['tests'])} tests, OD {od['secs']:.0f}s)")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
    import runcap
    runcap.start("smoke")
    sys.exit(main(sys.argv[1:]))
