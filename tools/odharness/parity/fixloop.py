"""Edit-build-check loop for runtime fixes: builds OpenDreamServer, then runs run.py's quick mode.
Stops with the compiler errors when the build fails, so a failed build never looks like a test result.

    python -I fixloop.py <suite> <proc globs, comma separated> [--client] [--compiler]

--compiler also builds DMCompiler, for changes to DMStandard.
"""
import re, subprocess, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
REPO = HERE.parent.parent.parent


def build(project):
    r = subprocess.run(["dotnet", "build", project, "-c", "Tools", "--nologo", "--no-restore", "-p:RunAnalyzers=false",
                        "-p:NuGetAudit=false"], cwd=REPO, capture_output=True, text=True, encoding="utf-8", errors="replace")
    errors = sorted({l.strip() for l in r.stdout.splitlines() if re.search(r": error [A-Z]+\d+", l)})
    if r.returncode or errors:
        raise SystemExit(f"{project} build failed:\n" + "\n".join(errors[:20]))
    print(f"{project}: built", flush=True)


def main(a):
    suite, procs = a[0], a[1]
    build("OpenDreamServer")
    if "--client" in a:
        build("OpenDreamClient")
    if "--compiler" in a:
        build("DMCompiler")
    subprocess.run([sys.executable, "-I", "-u", str(HERE / "run.py"), suite, "--procs", procs])


if __name__ == "__main__":
    main(sys.argv[1:])
