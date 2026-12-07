"""pack.py --out DIR [--src DIR] [--label TEXT]: release archives from a checkout with a Release build.

Makes in --out:
  OpenDream-client-windows-<label>.zip   folder client: play.bat
  OpenDream-server-windows-<label>.zip   folder server: compile.bat, start-server.bat
  OpenDream-client-linux-<label>.tar.gz  folder client-linux: play.sh (only if the Linux client was built)

Build first, in the checkout (--src, default: this repository):
  dotnet build DMCompiler/DMCompiler.csproj -c Release
  dotnet build OpenDreamServer/OpenDreamServer.csproj -c Release
  dotnet build OpenDreamClient/OpenDreamClient.csproj -c Release
  dotnet build OpenDreamClient -c Release -r linux-x64 --self-contained false -p:TargetOS=Linux

The folders keep the layout of a checkout (bin/..., Resources, RobustToolbox/Resources): the engine finds its
resources from there. The Linux archive is a tar.gz: it keeps the executable bits.
"""
import argparse
import shutil
import subprocess
import tarfile
import time
from pathlib import Path

ap = argparse.ArgumentParser()
ap.add_argument("--src", default=str(Path(__file__).resolve().parents[2]))
ap.add_argument("--out", required=True)
ap.add_argument("--label", default="")
args = ap.parse_args()

SRC = Path(args.src).resolve()
OUT = Path(args.out).resolve()
sha = subprocess.run(["git", "-C", str(SRC), "rev-parse", "--short=8", "HEAD"],
                     capture_output=True, text=True).stdout.strip() or "unknown"
label = args.label or sha
date = time.strftime("%Y-%m-%d")

KEEP_RUNTIMES = {"win-x64", "win"}
LANG_DIRS = {"cs", "de", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "tr", "zh-Hans", "zh-Hant"}
# linux-x64: the Linux build inside the Windows client folder gives two OpenDreamClient assemblies (no start)
SKIP_DIRS = {"linux-x64", "data", "logs"} | LANG_DIRS
LINUX_EXEC = {"OpenDreamClient", "Robust.Client.WebView", "play.sh", "chrome-sandbox"}
CRLF = chr(13) + chr(10)
LF = chr(10)

PLAY_BAT = """@echo off
rem play.bat [address[:port]] [name]. Needs the .NET 10 runtime (x64).
setlocal
set SERVER=%~1
if "%SERVER%"=="" set /p SERVER=Server address (IP or IP:port):
set NAME=%~2
if "%NAME%"=="" set /p NAME=Player name:
if "%SERVER::=%"=="%SERVER%" set SERVER=%SERVER%:26400
cd /d "%~dp0bin/Content.Client"
start "" OpenDreamClient.exe --connect --connect-address udp://%SERVER% --username "%NAME%"
"""

COMPILE_BAT = """@echo off
rem compile.bat [compiler options] game.dme : writes game.json next to the .dme.
rem tg-family code: compile.bat --suppress-unimplemented --define CBT C:/path/game.dme
"%~dp0bin/DMCompiler/DMCompiler.exe" %*
pause
"""

START_BAT = """@echo off
rem start-server.bat game.json [port] : the game port is UDP (default 26400). world.Topic() listens on port+1 (TCP).
setlocal
if "%~1"=="" (
  echo Usage: start-server.bat path/to/game.json [port]
  pause
  exit /b 1
)
set PORT=%~2
if "%PORT%"=="" set PORT=26400
set /a TOPIC=%PORT%+1
cd /d "%~dp1"
"%~dp0bin/Content.Server/OpenDreamServer.exe" --cvar net.port=%PORT% --cvar opendream.topic_port=%TOPIC% --cvar "opendream.json_path=%~f1" --cvar auth.mode=0 --cvar status.enabled=false
pause
"""

README_WIN = """OpenDream {label}, build {sha} ({date}), Windows x64.
All computers need the .NET 10 runtime, x64: https://dotnet.microsoft.com/download/dotnet/10.0 (".NET Runtime").

PLAYERS (folder client)
  Run play.bat, type the server address and a name. Or: play.bat 203.0.113.5:26400 Name

SERVER (folder server)
  1. Compile the game one time (and after each change of its code, and after each new OpenDream build):
       compile.bat --suppress-unimplemented --define CBT C:/games/TerraGov-Marine-Corps/tgmc.dme
     (--define CBT is for tg-family code. Other games: compile.bat game.dme)
  2. Start: start-server.bat C:/games/TerraGov-Marine-Corps/tgmc.json
     A different port: start-server.bat C:/.../tgmc.json 27000
  3. Open the game port in the firewall and forward it on the router: UDP 26400.
  Logs: bin/Content.Server/logs. Stop: Ctrl+C in the server window.
  Client and server must be from the same build.
"""

PLAY_SH = """#!/bin/sh
# play.sh [address[:port]] [name]. Needs the .NET 10 runtime (x64): package dotnet-runtime-10.0, or
# https://dotnet.microsoft.com/download/dotnet/10.0
SERVER="$1"
NAME="$2"
if [ -z "$SERVER" ]; then printf "Server address (IP or IP:port): "; read SERVER; fi
if [ -z "$NAME" ]; then printf "Player name: "; read NAME; fi
case "$SERVER" in *:*) ;; *) SERVER="$SERVER:26400" ;; esac
cd "$(dirname "$0")/bin/Content.Client" || exit 1
exec ./OpenDreamClient --connect --connect-address "udp://$SERVER" --username "$NAME"
"""

README_LINUX = """OpenDream client {label}, build {sha} ({date}), Linux x64.
Needs the .NET 10 runtime, x64 (package dotnet-runtime-10.0, or https://dotnet.microsoft.com/download/dotnet/10.0)
and a desktop with OpenGL 3.3.

  tar xzf OpenDream-client-linux-{label}.tar.gz
  cd client-linux
  ./play.sh 203.0.113.5:26400 Name        (no arguments: it asks)

Client and server must be from the same build.
"""


def copy_bin(name, dest):
    src = SRC / "bin" / name
    if not src.exists():
        raise SystemExit(f"no build in {src}")

    def ignore(d, names):
        out = {n for n in names if n.endswith(".pdb") or n.endswith(".xml")}
        if Path(d) == src:
            out |= {n for n in names if n in SKIP_DIRS}
        if Path(d).name == "runtimes":
            out |= {n for n in names if n not in KEEP_RUNTIMES}
        return out
    shutil.copytree(src, dest / "bin" / name, ignore=ignore)


def resources(dest):
    shutil.copytree(SRC / "Resources", dest / "Resources", ignore=shutil.ignore_patterns(".gitignore"))
    shutil.copytree(SRC / "RobustToolbox" / "Resources", dest / "RobustToolbox" / "Resources")


def text(path, body, newline):
    with open(path, "w", encoding="utf-8", newline=newline) as f:
        f.write(body)


def report(path):
    print(path.name, round(path.stat().st_size / 1e6), "MB")


def windows():
    readme = README_WIN.format(label=label, sha=sha, date=date)
    client, server = OUT / "client", OUT / "server"
    copy_bin("Content.Client", client)
    resources(client)
    text(client / "play.bat", PLAY_BAT, CRLF)
    text(client / "README.txt", readme, CRLF)
    copy_bin("Content.Server", server)
    copy_bin("DMCompiler", server)
    resources(server)
    text(server / "compile.bat", COMPILE_BAT, CRLF)
    text(server / "start-server.bat", START_BAT, CRLF)
    text(server / "README.txt", readme, CRLF)
    for d in (client, server):
        report(Path(shutil.make_archive(str(OUT / f"OpenDream-{d.name}-windows-{label}"), "zip", d)))


def linux():
    build = SRC / "bin" / "Content.Client" / "linux-x64"
    if not (build / "OpenDreamClient").exists():
        print("no Linux client build in", build, ": Linux archive left out")
        return
    dest = OUT / "client-linux"

    def ignore(d, names):
        out = {n for n in names if n.endswith(".pdb") or n.endswith(".xml")}
        if Path(d) == build:
            out |= {n for n in names if n in SKIP_DIRS}
        return out
    shutil.copytree(build, dest / "bin" / "Content.Client", ignore=ignore)
    # The build for one runtime leaves out the cef_resources folder; the client does not start without it
    cef = SRC / "bin" / "Content.Client" / "runtimes" / "linux-x64" / "native" / "cef_resources"
    if not cef.exists():
        raise SystemExit(f"no {cef}: build the client without -r first")
    shutil.copytree(cef, dest / "bin" / "Content.Client" / "cef_resources")
    resources(dest)
    text(dest / "play.sh", PLAY_SH, LF)
    text(dest / "README.txt", README_LINUX.format(label=label, sha=sha, date=date), LF)

    def modes(info):
        base = info.name.rsplit("/", 1)[-1]
        info.mode = 0o755 if info.isdir() or base in LINUX_EXEC or ".so" in base else 0o644
        info.uid = info.gid = 0
        info.uname = info.gname = ""
        return info
    tar = OUT / f"OpenDream-client-linux-{label}.tar.gz"
    with tarfile.open(tar, "w:gz", compresslevel=6) as t:
        t.add(dest, arcname="client-linux", filter=modes)
    report(tar)


if OUT.exists():
    shutil.rmtree(OUT)
OUT.mkdir(parents=True)
windows()
linux()
