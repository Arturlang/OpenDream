"""Build testlib and run test516.dm on OpenDream (and with --byond on BYOND 516 too). See README.md.

    python -I run.py [--byond] [--no-build]
Env ODH_SLOT for the OpenDream run. Needs cargo (x86_64-pc-windows-msvc; i686-pc-windows-msvc for --byond) and
E:/ToolData/AI-tools/opendream/odtest.py and byondtest.py.
"""
import os, subprocess, sys, tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[2]
TOOLS = Path(os.environ.get("OD_AI_TOOLS", r"E:\ToolData\AI-tools\opendream"))
TARGET = Path(tempfile.gettempdir()) / "od_byondapi516_target"


def build(triple):
    if "--no-build" not in sys.argv:
        subprocess.run(["cargo", "build", "--release", "--target", triple], cwd=HERE / "testlib", check=True,
                       env={**os.environ, "CARGO_TARGET_DIR": str(TARGET)})
    return TARGET / triple / "release" / "byondapi516test.dll"


def run(runner, lib, *extra):
    work = Path(tempfile.mkdtemp(prefix="bt516_"))
    test = work / "bt516.dm"
    test.write_text(f'#define BT_LIB "{lib.as_posix()}"\n' + (HERE / "test516.dm").read_text("utf-8"), "utf-8")
    r = subprocess.run([sys.executable, "-I", str(TOOLS / runner), *extra, str(test)], capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    out = r.stdout + r.stderr
    print(f"== {runner}\n" + "\n".join(l for l in out.splitlines() if "lasterror" in l or "RESULT" in l or "RUNTIME" in l))
    return "RESULT PASS" in out


ok = run("odtest.py", build("x86_64-pc-windows-msvc"), str(REPO))
if "--byond" in sys.argv:
    ok = run("byondtest.py", build("i686-pc-windows-msvc")) and ok
print("PASS" if ok else "FAIL")
sys.exit(0 if ok else 1)
