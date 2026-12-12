"""Regression worlds for bugs found in real games. See README.md.

    python -I regress.py [case ...] [--golden]

Each cases/<name>/case.dm is built with lib.dm into its own world, run on OpenDream, and its lines are
compared with golden/<name>.txt (the BYOND result). --golden runs BYOND first and saves its result.
"""
import atexit, shutil, sys, time
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE.parent / "parity"))
sys.path.insert(0, str(HERE.parent / "perf"))
import perf  # noqa: E402
import procs  # noqa: E402

OUT = HERE.parent / "out" / "regress"
TIMEOUT = 30
LONG = {"od_board": 60, "od_drift_board": 120}  # Cases that walk many ticks


# Kept from the last run: the json is compiled again only when its fingerprint differs (fingerprint.py)
KEEP = ("scene.json", "scene.json.fp")


def build(case):
    d = OUT / case
    d.mkdir(parents=True, exist_ok=True)
    for f in d.iterdir():
        if f.name not in KEEP:
            shutil.rmtree(f) if f.is_dir() else f.unlink()
    shutil.copy(HERE / "lib.dm", d / "lib.dm")
    for f in (HERE / "cases" / case).iterdir():  # case.dm plus any icons it uses
        shutil.copy(f, d / f.name)
    if not (d / "scene.dme").exists():  # a case can give its own (include order matters to it)
        (d / "scene.dme").write_text('#include "lib.dm"\n#include "case.dm"\n')
    return d


def run(engine, d):
    res = d / f"regress_{engine}.txt"
    if res.exists():
        res.unlink()
    if engine == "od":
        fresh, _, record = perf.fingerprint.check(d / "scene.json", d / "scene.dme",
                                                  perf.odh.od_compile_args([], "scene.dme"))
        if not fresh:
            perf.compile_od(d, "scene.dme")
            record()
    else:
        perf.compile_byond(d, "scene.dme")
    target = d / ("scene.json" if engine == "od" else "scene.dmb")
    t0 = time.time()
    try:
        perf.spawn_server(engine, d, target, d / f"server_{engine}.log")
        while time.time() - t0 < LONG.get(d.name, TIMEOUT):
            if res.exists() and "#DONE" in res.read_text("utf-8", "replace"):
                break
            time.sleep(0.1)
    finally:
        procs.stop()
    if not res.exists():
        return None
    lines = [x for x in res.read_text("utf-8", "replace").splitlines() if x.strip()]
    return lines[:lines.index("#DONE")] if "#DONE" in lines else lines + ["(no #DONE: timeout or crash)"]


def main(a):
    atexit.register(procs.kill_started)  # no server outlives a crash (HARNESS-9)
    cases = [x for x in a if not x.startswith("--")] or sorted(p.name for p in (HERE / "cases").iterdir())
    (HERE / "golden").mkdir(exist_ok=True)
    failed = 0
    for case in cases:
        d = build(case)
        golden = HERE / "golden" / f"{case}.txt"
        if "--golden" in a:
            by = run("byond", d)
            if by is None:
                print(f"{case}: BYOND gave no result, see {d}")
                failed += 1
                continue
            golden.write_text("\n".join(by) + "\n", "utf-8")
        if not golden.exists():
            print(f"{case}: no golden, run with --golden")
            failed += 1
            continue
        want = [x for x in golden.read_text("utf-8").splitlines() if x.strip()]
        got = run("od", d)
        if got == want:
            print(f"PASS {case}")
            continue
        failed += 1
        print(f"FAIL {case} (server log: {d / 'server_od.log'})")
        if got is None:
            print("  OD gave no result")
            continue
        for i in range(max(len(want), len(got))):
            w = want[i] if i < len(want) else "(missing)"
            g = got[i] if i < len(got) else "(missing)"
            if w != g:
                print(f"  BYOND: {w}\n  OD:    {g}")
    print(f"{len(cases) - failed}/{len(cases)} pass")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
