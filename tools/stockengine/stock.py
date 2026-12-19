"""Launcher build: OpenDreamClient compiled against the official engine release, so the stock SS14 launcher loads it.

    python -I stock.py fetch [--from <RobustToolbox clone>]   official engine at OdStockEngineVersion into RobustToolbox.Stock
    python -I stock.py build                                   launcher build into bin/Content.Client.Stock
    python -I stock.py check [--no-build]                      engine content checker over both client builds

check runs each engine's own loader check (type whitelist and ILVerify, tools/SandboxCheck) the way a sandboxed client
does at load:
  - normal build (bin/Content.Client) against our fork engine (RobustToolbox): sandbox faults such as collection
    expressions or u8 literals, which otherwise show only as a client that dies at load;
  - launcher build (bin/Content.Client.Stock) against the official engine: also every fork-only engine member.
Prints one "ERROR <build>: <message>" line per fault and "SANDBOX CHECK: N errors"; exit 1 on any error. With no
RobustToolbox.Stock the launcher part is skipped ("SKIP launcher").
Env OD_STOCK_ROBUST: another official engine checkout to use instead of RobustToolbox.Stock.
"""
import os, re, subprocess, sys, time
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = Path(__file__).resolve().parent
OD = Path(os.environ.get("OD_ROOT", HERE.parents[1]))
STOCK = Path(os.environ.get("OD_STOCK_ROBUST", OD / "RobustToolbox.Stock"))
FORK = OD / "RobustToolbox"
CHECKER_PROJECT = OD / "tools" / "SandboxCheck" / "SandboxCheck.csproj"
CHECKER = OD / "bin" / "SandboxCheck" / "SandboxCheck.dll"
UPSTREAM = "https://github.com/space-wizards/RobustToolbox.git"
# Official engine releases are built so (and the launcher build of the client with them)
RELEASE = ["-c", "Release", "-p:FullRelease=True"]
DOTNET_FLAGS = ["-p:NuGetAudit=false", "-p:UseSharedCompilation=false", "-v", "q", "--nologo"]
ENV = dict(os.environ, MSBUILDDISABLENODEREUSE="1")


def version():
    text = (OD / "Directory.Build.props").read_text("utf-8")
    return re.search(r"<OdStockEngineVersion>([^<]+)</OdStockEngineVersion>", text)[1]


def run(args, cwd, quiet=False):
    r = subprocess.run(args, cwd=cwd, env=ENV, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if r.returncode and not quiet:
        errors = sorted({ln.strip() for ln in r.stdout.splitlines() if re.search(r": error [A-Z]+\d+", ln)})
        print("\n".join(errors[:20]) or (r.stdout + r.stderr)[-2000:])
    return r


def fetch(source):
    tag = f"v{version()}"
    if not STOCK.exists():
        if run(["git", "clone", "--no-checkout", source or UPSTREAM, str(STOCK)], OD).returncode:
            return 1
    git = ["git", "-C", str(STOCK)]
    if run(git + ["rev-parse", "-q", "--verify", f"refs/tags/{tag}"], OD, quiet=True).returncode:
        run(git + ["fetch", UPSTREAM, "tag", tag, "--no-tags"], OD)
    if run(git + ["checkout", "-q", "--detach", tag], OD).returncode:
        return 1
    # Submodules from the official repositories named in the tag's .gitmodules
    if run(git + ["submodule", "update", "--init", "--recursive"], OD).returncode:
        return 1
    head = run(git + ["log", "-1", "--format=%h %s"], OD).stdout.strip()
    print(f"official engine {tag} in {STOCK}: {head}")
    return 0


def engine_bin(root, config):
    """(engine dir, WebView module dir) of a built engine tree"""
    return root / "bin" / "Client", root / "Robust.Client.WebView" / "bin" / config / "net10.0"


def build():
    if not (STOCK / "Robust.Client").exists():
        print(f"no official engine in {STOCK}: run stock.py fetch")
        return 1
    t0 = time.time()
    r = run(["dotnet", "build", str(OD / "OpenDreamClient" / "OpenDreamClient.csproj"), *RELEASE,
             "-p:OdStockEngine=true", f"-p:OdRobustDir={STOCK}{os.sep}", *DOTNET_FLAGS], OD)
    if r.returncode:
        print("launcher build FAILED")
        return 1
    print(f"launcher build in {OD / 'bin' / 'Content.Client.Stock'} ({time.time() - t0:.0f} s)")
    return 0


def checker():
    src = max(p.stat().st_mtime for p in CHECKER_PROJECT.parent.glob("*.cs*"))
    if CHECKER.exists() and CHECKER.stat().st_mtime >= src:
        return True
    r = run(["dotnet", "build", str(CHECKER_PROJECT), "-c", "Release", "-o", str(CHECKER.parent), *DOTNET_FLAGS], OD)
    return r.returncode == 0


def check_one(name, engine, module, content):
    dlls = [content / "OpenDreamShared.dll", content / "OpenDreamClient.dll"]
    missing = [str(p) for p in dlls if not p.exists()] + [str(p) for p in (engine, module) if not p.exists()]
    if missing:
        print(f"ERROR {name}: not built: {', '.join(missing)}")
        return 1
    r = run(["dotnet", str(CHECKER), "--engine", str(engine), "--module", str(module), *map(str, dlls)], OD,
            quiet=True)
    errors = [ln[6:] for ln in r.stdout.splitlines() if ln.startswith("ERROR ")]
    for e in errors:
        print(f"ERROR {name}: {e}")
    if r.returncode not in (0, 1) or (r.returncode == 1 and not errors):
        print(f"ERROR {name}: checker exit {r.returncode}: {(r.stdout + r.stderr)[-500:]}")
        return max(1, len(errors))
    print(f"{name}: {'PASS' if not errors else f'{len(errors)} errors'}")
    return len(errors)


def engine_version(root):
    props = root / "MSBuild" / "Robust.Engine.Version.props"
    m = re.search(r"<Version>([^<]+)</Version>", props.read_text("utf-8")) if props.exists() else None
    return m[1] if m else None


def check(no_build):
    t0 = time.time()
    if not checker():
        print("ERROR checker: tools/SandboxCheck does not build")
        return 1
    errors = 0
    # A server with no build.json advertises its own engine's version: the launcher must fetch the one we build on
    want = version()
    for name, root in (("fork engine", FORK), ("official engine", STOCK)):
        got = engine_version(root)
        if got is not None and got != want:
            print(f"ERROR version: {name} is {got}, OdStockEngineVersion is {want}")
            errors += 1
    # Normal build against our fork engine: the Tools build the harness runs, else Release
    for config in ("Tools", "Release"):
        engine, module = engine_bin(FORK, config)
        if module.exists():
            errors += check_one("normal", engine, module, OD / "bin" / "Content.Client")
            break
    else:
        print("ERROR normal: no built fork engine (build OpenDream.slnx first)")
        errors += 1
    if not (STOCK / "Robust.Client").exists():
        print(f"SKIP launcher: no official engine in {STOCK} (stock.py fetch)")
    elif not no_build and build():
        errors += 1
    else:
        engine, module = engine_bin(STOCK, "Release")
        errors += check_one("launcher", engine, module, OD / "bin" / "Content.Client.Stock")
    print(f"SANDBOX CHECK: {errors} errors ({time.time() - t0:.0f} s)")
    return 1 if errors else 0


if __name__ == "__main__":
    a = sys.argv[1:]
    cmd = a[0] if a else ""
    if cmd == "fetch":
        sys.exit(fetch(a[a.index("--from") + 1] if "--from" in a else None))
    if cmd == "build":
        sys.exit(build())
    if cmd == "check":
        sys.exit(check("--no-build" in a))
    print(__doc__)
    sys.exit(2)
