"""check.py ARCHIVE [--version X]: unpacks a server archive for this OS, compiles smoke/smoke.dme with its compiler and
briefly runs it on its server. --version is the version the programs must print, like 0.13.0.
For a Linux client archive it only checks that the programs are executable. The exit code is 0 if everything passes."""
import argparse
import os
import re
import shutil
import signal
import subprocess
import sys
import tarfile
import tempfile
import time
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
PROGRAMS = {"client-linux": ("play.sh", "bin/Content.Client/OpenDreamClient", "bin/Content.Client/Robust.Client.WebView"),
            "server-linux": ("OpenDreamServer", "DMCompiler")}
ap = argparse.ArgumentParser()
ap.add_argument("archive", type=Path)
ap.add_argument("--version")
ap.add_argument("--port", type=int, default=26870)
args = ap.parse_args()


def fail(what, output=""):
    print(output)
    raise SystemExit(f"FAIL {args.archive.name}: {what}")


def run(*command):
    done = subprocess.run([str(c) for c in command], capture_output=True, text=True, timeout=120, stdin=subprocess.DEVNULL)
    if done.returncode:
        fail(f"{Path(command[0]).name} ended with code {done.returncode}", done.stdout + done.stderr)
    return done.stdout.strip()


def check_server(root, work):
    exe = ".exe" if os.name == "nt" else ""
    said = [run(root / (name + exe), "--version") for name in ("OpenDreamServer", "DMCompiler")]
    print(*said, sep="\n")
    versions = {s.split()[1] for s in said}
    if len(versions) != 1 or (args.version and versions != {args.version}):
        fail(f"wrong version, wanted {args.version or 'the same from both'}")

    shutil.copy(HERE / "smoke" / "smoke.dme", work)
    run(root / ("DMCompiler" + exe), work / "smoke.dme")
    log = work / "server.log"
    quiet = {"creationflags": subprocess.CREATE_NO_WINDOW} if os.name == "nt" else {}
    with open(log, "wb") as out:
        server = subprocess.Popen([str(root / ("OpenDreamServer" + exe)), "--cvar", f"opendream.json_path={work / 'smoke.json'}",
                                   "--cvar", f"net.port={args.port}", "--cvar", f"opendream.topic_port={args.port + 1}",
                                   "--cvar", "net.bindto=127.0.0.1"],
                                  stdin=subprocess.DEVNULL, stdout=out, stderr=subprocess.STDOUT, **quiet)
    end = time.time() + 60
    while time.time() < end and server.poll() is None and "-> Ready" not in log.read_text("utf-8", "replace"):
        time.sleep(0.2)
    time.sleep(3)
    alive = server.poll() is None
    server.send_signal(signal.SIGTERM)
    try:
        server.wait(20)
    except subprocess.TimeoutExpired:
        server.kill()
        fail("the server doesn't stop", log.read_text("utf-8", "replace"))
    text = log.read_text("utf-8", "replace")
    version = versions.pop()
    if not alive or "-> Ready" not in text:
        fail("the server didn't start", text)
    if f"SMOKE {version} {version}" not in text:
        fail("the world didn't run", text)
    if re.search(r"\[(ERRO|FATL)\]|Unhandled exception", text):
        fail("errors in the server log", text)


with tempfile.TemporaryDirectory(prefix="odcheck", ignore_cleanup_errors=True) as temp:
    # Use a path with a space, since many people have one
    unpacked = Path(temp) / "un packed"
    if args.archive.suffix == ".zip":
        with zipfile.ZipFile(args.archive) as z:
            z.extractall(unpacked)
        root, name = unpacked, "server"
    else:
        with tarfile.open(args.archive) as t:
            name = t.next().name
            for program in PROGRAMS[name]:
                if not t.getmember(f"{name}/{program}").mode & 0o100:
                    fail(f"{program} can't be executed")
            t.extractall(unpacked, filter="data")
        root = unpacked / name
    if name.startswith("server"):
        check_server(root, Path(temp))
print(f"ok   {args.archive.name}")
