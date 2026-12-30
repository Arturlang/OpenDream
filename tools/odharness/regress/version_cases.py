"""Tests where the OpenDream version is shown, and the message for a client with a different build"""
import os
import re
import subprocess
from pathlib import Path

import odh as odh_module
from login_cases import Client, start_scene

BIN = odh_module.OD / "bin"
SCENE = Path(__file__).resolve().parent.parent / "scenes" / "buildversion"


def own_server(port, build, log):
    """A server on the scene's port without a host, so a reboot ends it. build is the version it claims (Tools builds only)"""
    env = {**os.environ, "OPENDREAM_SERVER_CHILD": "1", "OPENDREAM_TEST_BUILD": build}
    return subprocess.Popen([str(BIN / "Content.Server/OpenDreamServer.exe"), *odh_module.LOCAL_ONLY,
                             "--cvar", f"net.port={port}", "--cvar", "opendream.topic_port=0", "--cvar", "log.enabled=false",
                             "--cvar", f"opendream.json_path={SCENE / 'scene.json'}"],
                            env=env, stdin=subprocess.DEVNULL, stdout=open(log, "wb"), stderr=subprocess.STDOUT,
                            creationflags=subprocess.CREATE_NO_WINDOW)


def run_buildversion(case, golden, Probe, ProbeError, server_log, scene_state):
    """The programs, logs, title and DM must all show the build's version. A server with another version accepts the client
    if they're compatible. If not, the menu shows both versions, even while waiting for a reboot."""
    p = Probe("odprobe", timeout=15)
    fails, servers = [], []

    def check(ok, what):
        print(f"  {case}: {'ok  ' if ok else 'FAIL'} {what}")
        if not ok:
            fails.append(f"{case}: {what}")

    def version_of(program):
        r = subprocess.run([str(BIN / program), "--version"], capture_output=True, text=True, timeout=20)
        return r.returncode, r.stdout.strip()

    def serve(build):
        log = odh_module.OUT / f"{case}_server{len(servers)}.log"
        servers.append(own_server(port, build, log))
        if not c.wait(lambda: b"-> Ready" in log.read_bytes(), 30):
            raise ProbeError(f"server {len(servers)} did not start, see {log}")
        return log

    def message():
        return c.send("status").get("menu_message") or ""

    # The client won't join a server without logins if a login case saved one for the same port
    for f in p.dir.glob("logins*.txt"):
        f.unlink()
    try:
        start_scene(p, server=(), scene=case)
        log = server_log()
        c = Client(p, ProbeError, log)
        p.wait_ready()
        port = scene_state().get("scene_od_port")

        code, line = version_of("Content.Server/OpenDreamServer.exe")
        said = re.fullmatch(r"OpenDreamServer (\S+) \(commit (\S+)\)", line)
        check(code == 0 and said, f"OpenDreamServer --version: exit {code}, {line!r}")
        version, commit = said.groups() if said else ("?", "?")
        got = version_of("DMCompiler/DMCompiler.exe")
        check(got == (0, f"DMCompiler {version} (commit {commit})"), f"DMCompiler --version: {got}")
        check(f"OpenDream server {version}, commit {commit}" in c.text(), "the server's log names it")
        client_log = (odh_module.OUT / "scene_od_client.log").read_text("utf-8", "replace")
        check(f"OpenDream client {version}, commit {commit}" in client_log, "so does the client's")
        check(f"VERSION world={version} compiler={version} byond=516" in c.text(), "DM reads it, and still sees BYOND 516")
        check("joins with OpenDream" not in c.text(), "the same build: nothing about versions in the server's log")

        c.leave()
        odh_module.cmd_stop(["scene-servers"])
        log = serve("9.8.7|")
        c.connect(port)
        check(c.wait(lambda: c.level() == "InGame"), "a server of another version that it can read lets it in")
        check(f"joins with OpenDream {version}, this server is 9.8.7" in log.read_text("utf-8", "replace"), "and logs both versions")

        # Restart the server as another build, like after an update
        p.command("reboot-world")
        servers[-1].wait(20)
        log = serve("9.8.7|other")
        want = (f"This server runs OpenDream 9.8.7, your client is {version}. "
                "You need the same version as the server to join.")
        check(c.wait(lambda: message() == want), f"a server it can't read, after a reboot: {message()!r}")
        check(c.level() == "Initialize" and p.send("mainmenu").get("state") == "MainMenuState", "back in the menu, no more tries")
        check(c.fits(), "the message fits in the menu")
        refused = f"refused: its client is OpenDream {version}, this server is 9.8.7"
        text = log.read_text("utf-8", "replace")
        check(text.count(refused) == 1 and "VERSION in" not in text, "refused once, no login")
        client_log = (odh_module.OUT / "scene_od_client.log").read_text("utf-8", "replace")
        check("Caught exception" not in client_log, "no exception in the client")
    except (ProbeError, RuntimeError, subprocess.TimeoutExpired) as e:
        fails.append(f"{case}: {type(e).__name__}: {e}")
    finally:
        for server in servers:
            if server.poll() is None:
                server.kill()
                server.wait()
        odh_module.cmd_stop(["scene"])
    return fails
