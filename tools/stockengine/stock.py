"""Launcher build: OpenDreamClient compiled against the official engine release, so the stock SS14 launcher loads it.

    python -I stock.py fetch [--from <RobustToolbox clone>]   official engine at OdStockEngineVersion into RobustToolbox.Stock
    python -I stock.py build                                   launcher build into bin/Content.Client.Stock
    python -I stock.py check [--no-build]                      engine content checker over both client builds
    python -I stock.py stay [--seconds N] [--no-build] [--server-cvar k=v]...
                                                               official client vs this tree's server: stays connected
                                                               and keeps acking states (stayworld; ports by ODH_SLOT)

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


STAY_WORLD = HERE / "stayworld"
# A headless FULL_RELEASE client has no GL: the resource preloads need it
STAY_CLIENT_CVARS = ["res.rsipreloadingenabled=false", "res.texturepreloadingenabled=false"]
# Lines in the official client's log that mean it could not read or apply what the server sent
STAY_BAD = re.compile(r"Failed to deserialize|invalid ID|Caught exception|Unhandled exception|\[FATL\]|"
                      r"Disconnected|Sandbox violation", re.I)


def package_into_engine():
    """The launcher build as the launcher would get it, where a FULL_RELEASE client started by hand mounts it"""
    import shutil
    tool = OD / "OpenDreamPackageTool" / "bin" / "Tools" / "net10.0" / "OpenDreamPackageTool.dll"
    if not tool.exists():
        print(f"ERROR stay: {tool} not built (build OpenDream.slnx)")
        return False
    out = OD / "bin" / "stay_pkg"
    shutil.rmtree(out, ignore_errors=True)
    r = run(["dotnet", str(tool), "--client", "--stock-engine", "--skip-build", "--output", str(out)], OD)
    if r.returncode:
        return False
    dest = STOCK / "bin" / "Client" / "Resources"
    shutil.rmtree(dest, ignore_errors=True)
    shutil.copytree(out / "OpenDreamClient", dest)
    return True


def stay(seconds, no_build, server_cvars):
    """An official v<OdStockEngineVersion> client (headless, launcher build of the content) against this tree's server
    (our engine fork) on stayworld: it must stay connected and keep acking game states through a join with a cut
    full state, walking, big enters, new entities and z changes, with no read or apply error in its log."""
    exe = STOCK / "bin" / "Client" / "Robust.Client.exe"
    if not (STOCK / "Robust.Client").exists():
        print(f"SKIP stay: no official engine in {STOCK} (stock.py fetch)")
        return 0
    if not no_build and (build() or not package_into_engine()):
        return 1
    if not exe.exists() or not (STOCK / "bin" / "Client" / "Resources" / "Assemblies" / "OpenDreamClient.dll").exists():
        print(f"ERROR stay: no official client or no launcher content in {STOCK / 'bin' / 'Client'} (run without --no-build)")
        return 1
    sys.path.insert(0, str(HERE.parent / "odharness"))
    import ports
    port, topic = ports.port(26415), ports.port(26417)
    out = OD / "bin" / "stay"
    out.mkdir(parents=True, exist_ok=True)
    server_log, client_log = out / "stay_server.log", out / "stay_client.log"
    r = run([str(OD / "bin" / "DMCompiler" / "DMCompiler.exe"), "--suppress-unimplemented", "world.dme"], STAY_WORLD)
    if r.returncode:
        print("ERROR stay: stayworld does not compile")
        return 1
    cvars = ["net.bindto=127.0.0.1", f"net.port={port}", "status.enabled=false", "auth.mode=0",
             f"opendream.topic_port={topic}", f"opendream.json_path={STAY_WORLD / 'world.json'}",
             "net.pvs_churn_log=5", *server_cvars]
    server = subprocess.Popen([str(OD / "bin" / "Content.Server" / "OpenDreamServer.exe"),
                               *sum((["--cvar", c] for c in cvars), [])], cwd=STAY_WORLD,
                              stdout=open(server_log, "w", encoding="utf-8"), stderr=subprocess.STDOUT)
    client = None
    alive = False
    try:
        t0 = time.time()
        while "-> Ready" not in server_log.read_text("utf-8", "replace"):
            if time.time() - t0 > 90 or server.poll() is not None:
                print(f"ERROR stay: the server did not start; see {server_log}")
                return 1
            time.sleep(0.2)
        env = dict(os.environ, ROBUST_MODULE_ROBUST_CLIENT_WEBVIEW=str(engine_bin(STOCK, "Release")[1]))
        args = [str(exe), "--headless", "--self-contained", "--launcher", "--connect-address", f"127.0.0.1:{port}",
                "--username", "stocktest", "--mount-dir", str(STOCK / "Resources")]
        for cv in STAY_CLIENT_CVARS:
            args += ["--cvar", cv]
        client = subprocess.Popen(args, cwd=exe.parent, env=env, stdout=open(client_log, "w", encoding="utf-8"),
                                  stderr=subprocess.STDOUT)
        end = time.time() + seconds
        while time.time() < end and client.poll() is None:
            time.sleep(0.5)
        alive = client.poll() is None
    finally:
        # Ours only, by PID
        for p in (client, server):
            if p is not None and p.poll() is None:
                subprocess.run(["taskkill", "/PID", str(p.pid), "/T", "/F"], capture_output=True)
                p.wait()
    slog = server_log.read_text("utf-8", "replace").splitlines()
    clog = client_log.read_text("utf-8", "replace").splitlines()
    fails = []
    if not alive:
        fails.append("the official client is not running at the end")
    bad = [ln for ln in clog if STAY_BAD.search(ln)]
    if bad:
        fails.append(f"{len(bad)} error lines in the official client's log, first: {bad[0][:200]}")
    if not any("Received Full GameState" in ln for ln in clog):
        fails.append("the official client applied no full game state")
    acks = [int(m[1]) for ln in slog if "PVS churn" in ln and "stocktest" in ln
            for m in [re.search(r"client acks (\d+)", ln)] if m]
    # Every 5 s window after the first must bring new acks: a client that stopped applying states stops acking
    stalled = sum(1 for a, b in zip(acks, acks[1:]) if b <= a)
    if len(acks) < max(2, int(seconds / 5) - 3) or stalled:
        fails.append(f"state acks by 5 s window {acks}: {stalled} windows with none")
    steps = [ln.split("world.log: ", 1)[1] for ln in slog if "world.log: STAY" in ln]
    cycles = sum(1 for s in steps if "z change back" in s)
    if seconds >= 30 and not cycles:
        fails.append("no big enter and z change finished")
    if any("logout" in s for s in steps):
        fails.append("the server logged the client out")
    print(f"stay: {seconds:.0f} s, client {'running' if alive else 'gone'}, acks {acks[-1] if acks else 0} in "
          f"{len(acks)} windows, cycles {cycles}, client error lines {len(bad)}")
    for f in fails:
        print(f"FAIL stay: {f}")
    print(f"STAY CHECK: {'PASS' if not fails else 'FAIL'} (logs in {out})")
    return 1 if fails else 0


if __name__ == "__main__":
    a = sys.argv[1:]
    cmd = a[0] if a else ""
    if cmd == "fetch":
        sys.exit(fetch(a[a.index("--from") + 1] if "--from" in a else None))
    if cmd == "build":
        sys.exit(build())
    if cmd == "stay":
        secs = float(a[a.index("--seconds") + 1]) if "--seconds" in a else 60
        cvs = [a[i + 1] for i, x in enumerate(a[:-1]) if x == "--server-cvar"]
        sys.exit(stay(secs, "--no-build" in a, cvs))
    if cmd == "check":
        sys.exit(check("--no-build" in a))
    print(__doc__)
    sys.exit(2)
