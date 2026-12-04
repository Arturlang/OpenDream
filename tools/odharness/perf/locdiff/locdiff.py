"""Differential guard for movement speed work. See case.dm.

    python -I locdiff.py --ref     # run OD, save its lines as out/perf/locdiff_ref.txt (do it on the old code)
    python -I locdiff.py           # run OD, compare with the saved lines

BYOND's lines are not the reference: BYOND lists objs before mobs in turf contents, OD in entry order, and
the hooks then run in another order (a known parity gap). This checks that a change keeps OD's own result.
"""
import shutil, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent.parent / "regress"))
import regress  # noqa: E402

REF = regress.OUT.parent / "perf" / "locdiff_ref.txt"


def main(a):
    d = regress.OUT / "locdiff"
    if d.exists():
        shutil.rmtree(d)
    d.mkdir(parents=True)
    shutil.copy(regress.HERE / "lib.dm", d / "lib.dm")
    shutil.copy(HERE / "case.dm", d / "case.dm")
    (d / "scene.dme").write_text('#include "lib.dm"\n#include "case.dm"\n')
    got = regress.run("od", d)
    if got is None or not got or got[-1].startswith("(no #DONE"):
        print(f"FAIL: no full result, see {d}")
        return 1
    if "--ref" in a:
        REF.write_text("\n".join(got) + "\n", "utf-8")
        print(f"saved {len(got)} lines to {REF}")
        return 0
    want = [x for x in REF.read_text("utf-8").splitlines() if x.strip()]
    if got == want:
        print(f"PASS locdiff ({len(got)} lines)")
        return 0
    for i in range(max(len(want), len(got))):
        w = want[i] if i < len(want) else "(missing)"
        g = got[i] if i < len(got) else "(missing)"
        if w != g:
            print(f"FAIL locdiff at line {i + 1}\n  ref: {w}\n  now: {g}")
            break
    return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
