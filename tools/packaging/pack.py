"""pack.py --out DIR [--build] [--src DIR] [--only NAME ...]: makes the release archives from a Release build.

Writes these to --out, each with its unpacked folder next to it:
  client        OpenDream-client-<commit>.zip            Windows client
  server        OpenDream-server-<commit>.zip            Windows server and DM compiler
  client-linux  OpenDream-client-linux-<commit>.tar.gz
  server-linux  OpenDream-server-linux-<commit>.tar.gz

--build builds everything first and removes the Linux builds afterwards. Run it on Windows. Tag the commit before
building, because the programs get their version from the tag. --src is the checkout, this one by default.

Without --build, build the checkout yourself like build_windows() and build_linux() do. Delete bin/*/linux-x64 afterwards,
the Windows server and client don't start with it there.

The folders keep the layout of a checkout (bin/..., Resources, RobustToolbox/Resources) because the engine finds its
resources from there. The programs in their roots are copies of the .NET launchers in bin, pointed at the dlls in bin.
"""
import argparse
import os
import shutil
import struct
import subprocess
import tarfile
import time
from pathlib import Path

NAMES = ("client", "server", "client-linux", "server-linux")
PROJECTS = {"DMCompiler": "DMCompiler", "OpenDreamServer": "Content.Server", "OpenDreamClient": "Content.Client"}
LANG_DIRS = {"cs", "de", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "tr", "zh-Hans", "zh-Hant"}
SKIP_DIRS = {"linux-x64", "data", "logs"} | LANG_DIRS
# Launchers of other projects that end up next to the Linux server
SKIP_HOSTS = {"OpenDreamPackaging", "Robust.Packaging", "Robust.Server"}
LINUX_EXEC = {"OpenDreamClient", "OpenDreamServer", "DMCompiler", "Robust.Client.WebView", "play.sh", "chrome-sandbox"}
CRLF = chr(13) + chr(10)
LF = chr(10)
BS = chr(92)

SERVER_CONFIG = """# Release defaults. A cvar on the command line wins: --cvar net.port=27000 --cvar opendream.topic_port=27001
[net]
# Game port, UDP (also TCP for the status page, which is off below)
port = 26400

[opendream]
# world.Topic() port, TCP
topic_port = 26401

[auth]
mode = 2

[status]
enabled = false
"""

README_WINDOWS = """OpenDream build {sha} ({date}), Windows x64.
All computers need the .NET 10 runtime, x64: https://dotnet.microsoft.com/download/dotnet/10.0 (".NET Runtime").
Client and server must be from the same build.

PLAYERS (folder client)
  Double-click OpenDreamClient.exe. Type a name and the server's address with its port
  (address:port, the host tells you both), then Connect.

HOST (folder server, in a terminal: cmd or PowerShell, in this folder)
  1. Compile the game, one time and after each change of its code. It writes the .json beside the .dme:
       DMCompiler.exe --suppress-unimplemented --define CBT C:/games/TerraGov-Marine-Corps/tgmc.dme
     --define CBT is for TGMC, /tg/station and other tg-family code. Other games: DMCompiler.exe game.dme
  2. Start the server:
       OpenDreamServer.exe --cvar opendream.json_path=C:/games/TerraGov-Marine-Corps/tgmc.json
     It uses UDP port 26400 for the game. Another port:
       OpenDreamServer.exe --cvar opendream.json_path=C:/.../tgmc.json --cvar net.port=27000 --cvar opendream.topic_port=27001
     The defaults are in bin/Content.Server/server_config.toml.
  3. Open the game port in the firewall and forward it on the router: UDP 26400.
  Logs: bin/Content.Server/logs. Stop: Ctrl+C in the server window.
"""

PLAY_SH = """#!/bin/sh
# play.sh [address[:port]] [name]. Needs the .NET 10 runtime (x64): package dotnet-runtime-10.0, or
# https://dotnet.microsoft.com/download/dotnet/10.0
# With no address it opens the menu, which remembers the last server and name.
SERVER="$1"
NAME="$2"
cd "$(dirname "$0")/bin/Content.Client" || exit 1
if [ -z "$SERVER" ]; then exec ./OpenDreamClient; fi
case "$SERVER" in *:*) ;; *) SERVER="$SERVER:26400" ;; esac
if [ -z "$NAME" ]; then exec ./OpenDreamClient --connect --connect-address "udp://$SERVER"; fi
exec ./OpenDreamClient --connect --connect-address "udp://$SERVER" --username "$NAME"
"""

README_CLIENT_LINUX = """OpenDream client, build {sha} ({date}), Linux x64.
Needs the .NET 10 runtime, x64 (package dotnet-runtime-10.0, or https://dotnet.microsoft.com/download/dotnet/10.0)
and a desktop with OpenGL 3.3.

  tar xzf OpenDream-client-linux-{sha}.tar.gz
  cd client-linux
  ./play.sh       (opens the menu; "./play.sh address:port name" joins a server directly)

Client and server must be from the same build.
"""

README_SERVER_LINUX = """OpenDream server, build {sha} ({date}), Linux x64.
Needs the .NET 10 runtime, x64 (package dotnet-runtime-10.0, or https://dotnet.microsoft.com/download/dotnet/10.0)
and glibc 2.34 or newer (Ubuntu 22.04, Debian 12).
Client and server must be from the same build.

  tar xzf OpenDream-server-linux-{sha}.tar.gz
  cd server-linux

1. Compile the game, and again after each change to its code. This writes the .json next to the .dme:
     ./DMCompiler --suppress-unimplemented --define CBT /srv/games/tgstation/tgstation.dme
   --define CBT is for TGMC, /tg/station and other tg-family code. Other games: ./DMCompiler game.dme
2. Start the server:
     ./OpenDreamServer --cvar opendream.json_path=/srv/games/tgstation/tgstation.json
   It uses UDP port 26400 for the game and TCP port 26401 for world.Topic(). To use other ports:
     ./OpenDreamServer --cvar opendream.json_path=/srv/.../tgstation.json --cvar net.port=27000 --cvar opendream.topic_port=27001
   The defaults are in bin/Content.Server/server_config.toml.
3. Open UDP port 26400 in the firewall.

Libraries the game loads, like rust_g, have to be 64-bit Linux builds (.so).
Logs are in bin/Content.Server/logs. Ctrl+C stops the server.
"""

ap = argparse.ArgumentParser()
ap.add_argument("--src", type=Path, default=Path(__file__).resolve().parents[2])
ap.add_argument("--out", type=Path, required=True)
ap.add_argument("--build", action="store_true")
ap.add_argument("--only", nargs="+", choices=NAMES, default=NAMES)
args = ap.parse_args()

SRC = args.src.resolve()
OUT = args.out.resolve()
BIN = SRC / "bin"
sha = subprocess.run(["git", "-C", str(SRC), "rev-parse", "--short=10", "HEAD"], capture_output=True, text=True,
                     check=True).stdout.strip()
date = time.strftime("%Y-%m-%d")


def dotnet_build(project, *options):
    print(f"Building {project} {' '.join(options)}", flush=True)
    # Keep local paths out of the dlls
    path_map = f"{SRC}=od%2C{Path.home()}=home"
    done = subprocess.run(["dotnet", "build", f"{project}/{project}.csproj", "-c", "Release", "--nologo", "-v", "q", *options,
                           "-p:NuGetAudit=false", "-p:UseSharedCompilation=false", f"-p:PathMap={path_map}"],
                          cwd=SRC, env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"}, capture_output=True, text=True,
                          errors="replace")
    if done.returncode:
        raise SystemExit(LF.join(l for l in (done.stdout + done.stderr).splitlines() if ": warning " not in l))


def build_windows(projects):
    for project in projects:
        # Remove leftovers of other build configurations so they aren't packed. data and logs may belong to a real server.
        folder = BIN / PROJECTS[project]
        for p in folder.iterdir() if folder.exists() else ():
            if p.name in ("data", "logs"):
                continue
            shutil.rmtree(p) if p.is_dir() else p.unlink()
        dotnet_build(project)


def build_linux(projects):
    # Set TargetOS, an engine built for Windows can't find its resources on Linux
    for project in projects:
        dotnet_build(project, "-r", "linux-x64", "--self-contained", "false", "-p:TargetOS=Linux")


def text(path, body, newline):
    with open(path, "w", encoding="utf-8", newline=newline) as f:
        f.write(body.replace("{sha}", sha).replace("{date}", date))


def resources(dest):
    shutil.copytree(SRC / "Resources", dest / "Resources", ignore=shutil.ignore_patterns(".gitignore"))
    shutil.copytree(SRC / "RobustToolbox" / "Resources", dest / "RobustToolbox" / "Resources")


def copy_bin(project, dest, linux=False):
    build = BIN / project / "linux-x64" if linux else BIN / project
    if not build.exists():
        raise SystemExit(f"No build in {build}. Build it first, or use --build.")

    def ignore(folder, names):
        folder = Path(folder)
        out = {n for n in names if n.endswith((".pdb", ".xml", ".bat"))}
        if folder == build:
            out |= {n for n in names if n in SKIP_DIRS}
            if linux and project == "Content.Server":
                out |= {n for n in names if n in SKIP_HOSTS or n == "DMCompiler"}
            if linux:
                out |= {n for n in names if n.endswith(".exe")}
        if folder.name == "runtimes" and not linux:
            out |= {n for n in names if n not in ("win-x64", "win")}
        return out
    shutil.copytree(build, dest / "bin" / project, ignore=ignore)


def root_program(dest, name, exe="", gui=False):
    """A copy of bin/<project>/<name> in the folder root that runs the dll in bin/<project>"""
    project = PROJECTS[name]
    b = bytearray((dest / "bin" / project / (name + exe)).read_bytes())
    # The launcher stores the dll's path in a 1025 byte field padded with zeros
    key = f"{name}.dll".encode() + bytes(64)
    at = b.find(key)
    if at < 0 or b.find(key, at + 1) >= 0 or b[at - 1] != 0:
        raise SystemExit(f"{name}{exe}: can't find the dll path in the launcher")
    new = (BS if exe else "/").join(("bin", project, f"{name}.dll")).encode() + b"\0"
    b[at:at + len(new)] = new
    if gui:  # no console window
        pe = struct.unpack_from("<I", b, 0x3C)[0]
        assert b[pe:pe + 4] == b"PE\0\0"
        struct.pack_into("<H", b, pe + 24 + 68, 2)
    (dest / (name + exe)).write_bytes(bytes(b))


def scrub(dest):
    """Blanks out the local .pdb path that the XAML step puts in two client dlls. The .pdb files aren't shipped."""
    old = str(SRC).replace("/", BS)
    new = ("od" + "_" * len(old))[:len(old)]
    for p in dest.rglob("*"):
        if p.suffix.lower() not in (".dll", ".exe") or not p.is_file():
            continue
        data = was = p.read_bytes()
        for form in ("utf-8", "utf-16-le"):
            data = data.replace(old.encode(form), new.encode(form))
        if data != was:
            p.write_bytes(data)


def start(name):
    dest = OUT / name
    if dest.exists():
        shutil.rmtree(dest)
    dest.mkdir(parents=True)
    return dest


def finish(dest):
    scrub(dest)
    base = OUT / f"OpenDream-{dest.name}-{sha}"
    if not dest.name.endswith("-linux"):
        archive = Path(shutil.make_archive(str(base), "zip", dest))
    else:
        def modes(info):
            name = info.name.rsplit("/", 1)[-1]
            info.mode = 0o755 if info.isdir() or name in LINUX_EXEC or ".so" in name else 0o644
            info.uid = info.gid = 0
            info.uname = info.gname = ""
            return info
        archive = Path(f"{base}.tar.gz")
        with tarfile.open(archive, "w:gz", compresslevel=6) as t:
            t.add(dest, arcname=dest.name, filter=modes)
    print(archive, round(archive.stat().st_size / 1e6), "MB", flush=True)


def client():
    dest = start("client")
    copy_bin("Content.Client", dest)
    resources(dest)
    root_program(dest, "OpenDreamClient", ".exe", gui=True)
    text(dest / "README.txt", README_WINDOWS, CRLF)
    finish(dest)


def client_linux():
    dest = start("client-linux")
    copy_bin("Content.Client", dest, linux=True)
    # The Linux build doesn't include this folder, and the client needs it to start
    cef = BIN / "Content.Client" / "runtimes" / "linux-x64" / "native" / "cef_resources"
    if not cef.exists():
        raise SystemExit(f"No {cef}. Build the Windows client first.")
    shutil.copytree(cef, dest / "bin" / "Content.Client" / "cef_resources")
    resources(dest)
    text(dest / "play.sh", PLAY_SH, LF)
    text(dest / "README.txt", README_CLIENT_LINUX, LF)
    finish(dest)


def server(linux=False):
    dest = start("server-linux" if linux else "server")
    for name in ("OpenDreamServer", "DMCompiler"):
        copy_bin(PROJECTS[name], dest, linux)
        root_program(dest, name, "" if linux else ".exe")
    resources(dest)
    newline = LF if linux else CRLF
    text(dest / "bin" / "Content.Server" / "server_config.toml", SERVER_CONFIG, newline)
    text(dest / "README.txt", README_SERVER_LINUX if linux else README_WINDOWS, newline)
    finish(dest)


def projects_of(names):
    found = []
    if any(n.startswith("server") for n in names):
        found += ["DMCompiler", "OpenDreamServer"]
    if any(n.startswith("client") for n in names):
        found.append("OpenDreamClient")
    return found


linux_names = [n for n in args.only if n.endswith("-linux")]
if args.build:
    # The Linux client needs a folder from the Windows build
    build_windows(projects_of([n for n in args.only if n != "server-linux"]))
if "client" in args.only:
    client()
if "server" in args.only:
    server()
try:
    if args.build:
        build_linux(projects_of(linux_names))
    if "client-linux" in args.only:
        client_linux()
    if "server-linux" in args.only:
        server(linux=True)
finally:
    if args.build and linux_names:
        for project in PROJECTS.values():
            shutil.rmtree(BIN / project / "linux-x64", ignore_errors=True)
