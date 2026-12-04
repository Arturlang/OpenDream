"""Differential guards for speed work: OD's result now against OD's own old result.

    python -I refdiff.py newdeldiff --ref     # on the old code: save OD's lines as out/perf/<name>_ref.txt
    python -I refdiff.py newdeldiff icondiff  # after a change: the lines must be the same

Each guard is a folder here with case.dm (it defines regress_run(), see regress/lib.dm). parity/fixtures/test.dmi
is copied next to it. The reference is OD's old result, not BYOND's: the guard checks that a speed change keeps
behaviour, not parity.
"""
import shutil, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "regress"))
import regress  # noqa: E402


def check(name, save):
    ref = regress.OUT.parent / "perf" / f"{name}_ref.txt"
    d = regress.OUT / name
    if d.exists():
        shutil.rmtree(d)
    d.mkdir(parents=True)
    shutil.copy(regress.HERE / "lib.dm", d / "lib.dm")
    shutil.copy(HERE / name / "case.dm", d / "case.dm")
    shutil.copy(HERE.parent / "parity" / "fixtures" / "test.dmi", d / "test.dmi")
    (d / "scene.dme").write_text('#include "lib.dm"\n#include "case.dm"\n')
    got = regress.run("od", d)
    if got is None or not got or got[-1].startswith("(no #DONE"):
        print(f"FAIL {name}: no full result, see {d}")
        return False
    if save:
        ref.write_text("\n".join(got) + "\n", "utf-8")
        print(f"saved {len(got)} lines to {ref}")
        return True
    want = [x for x in ref.read_text("utf-8").splitlines() if x.strip()]
    if got == want:
        print(f"PASS {name} ({len(got)} lines)")
        return True
    for i in range(max(len(want), len(got))):
        w = want[i] if i < len(want) else "(missing)"
        g = got[i] if i < len(got) else "(missing)"
        if w != g:
            print(f"FAIL {name} at line {i + 1}\n  ref: {w}\n  now: {g}")
            break
    return False


def main(a):
    names = [x for x in a if not x.startswith("--")]
    ok = all([check(n, "--ref" in a) for n in names])
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
