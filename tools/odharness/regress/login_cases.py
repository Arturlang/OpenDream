"""Login with a user name and a password that DM code decides (auth.mode 3, scenes/login, docs/password-login.md)."""
import re
import select
import shutil
import socket
import subprocess
import sys
import threading
import time
from pathlib import Path

import odh as odh_module
from probe import slot_name

HERE = Path(__file__).resolve().parent
SCENE = HERE.parent / "scenes" / "login"
PASSWORD = "Correct-Horse_42 battery"
WRONG_TEXT = "Wrong user name or password."


class Capture:
    """A UDP relay to the server's port that keeps the bytes of each datagram"""

    def __init__(self, server_port):
        self.server = ("127.0.0.1", server_port)
        self.front = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.front.bind(("127.0.0.1", 0))
        self.port = self.front.getsockname()[1]
        self.back = {}
        self.bytes = []
        self.stopped = False
        self.thread = threading.Thread(target=self._run, daemon=True)
        self.thread.start()

    def _run(self):
        while not self.stopped:
            for s in select.select([self.front, *self.back.values()], [], [], 0.1)[0]:
                try:
                    data, sender = s.recvfrom(65535)
                    self.bytes.append(data)
                    if s is self.front:
                        if sender not in self.back:
                            self.back[sender] = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
                            self.back[sender].bind(("127.0.0.1", 0))
                        self.back[sender].sendto(data, self.server)
                    else:
                        self.front.sendto(data, next(k for k, v in self.back.items() if v is s))
                except OSError:
                    pass  # A port that is closed now

    def has(self, text):
        whole = b"\n".join(self.bytes)
        return any(text.encode(e) in whole for e in ("utf-8", "utf-16-le"))

    def close(self):
        self.stopped = True
        self.thread.join(2)


class Client:
    """The scene's client and its server's log"""

    def __init__(self, probe, error, log):
        self.p, self.error, self.log = probe, error, log
        self.mark = 0

    def send(self, *a):
        try:
            return self.p.send(*a)
        except self.error:
            return {}

    def wait(self, pred, secs=20):
        end = time.time() + secs
        while time.time() < end:
            if pred():
                return True
            time.sleep(0.05)
        return pred()

    def start(self):
        """The log text from here on is text()"""
        self.mark = self.log.stat().st_size

    def text(self):
        return self.log.read_bytes()[self.mark:].decode("utf-8", "replace")

    def level(self):
        return self.send("status").get("runlevel")

    def login(self):
        return self.send("login")

    def leave(self):
        self.send("disconnect")
        self.wait(lambda: self.level() == "Initialize" and self.login().get("menu"), 10)

    def connect(self, port):
        self.start()
        self.p.send("connect", port)

    def join(self, port, user, password):
        """Connects, types the login when the menu asks, and waits for the end of it"""
        self.leave()
        self.p.send("login", "logout", f"127.0.0.1:{port}")
        self.connect(port)
        if not self.wait(lambda: self.login().get("asking")):
            return "no password box"
        return self.type(user, password)

    def type(self, user, password):
        self.start()
        retries = self.login().get("retries", 0)
        self.p.send("login", "send", user, password)
        self.wait(lambda: self.login().get("retries", 0) > retries, 5)
        self.wait(lambda: self.level() == "InGame" or (self.level() == "Initialize" and self.login().get("message")), 25)
        return "in" if self.level() == "InGame" else self.login().get("message")

    def is_in(self, key):
        return self.wait(lambda: re.search(rf"LOGIN in mob={re.escape(key)} ", self.text()), 15)


def start_scene(p, *client, server, defines=(), scene="login"):
    """The scene with a client of its own (the suite's reused one takes no cvars of a case)"""
    args = [scene, "320", "320", "--od-only", "--wait", "0", "--no-shot", "--cvar", p.cvar,
            "--cvar", f"opendream.login_store={p.dir.name}/logins.txt"]
    for cvar in client:
        args += ["--cvar", cvar]
    for cvar in server:
        args += ["--server-cvar", cvar]
    for define in defines:
        args += ["-D", define]
    odh_module.cmd_scene(args)


def server_exe():
    return str(odh_module.OD / "bin" / "Content.Server" / "OpenDreamServer.exe")


def make_hash(key_file, user, password):
    r = subprocess.run([server_exe(), "--login-hash", user, "--login-key", str(key_file)],
                       input=password + "\n", capture_output=True, text=True, timeout=60)
    if r.returncode or not r.stdout.strip().startswith("$argon2id$") or password in r.stdout + r.stderr:
        raise RuntimeError(f"--login-hash: exit {r.returncode}, {r.stdout!r} {r.stderr!r}")
    return r.stdout.strip()


def run_login(case, golden, Probe, ProbeError, server_log, scene_state):
    """One server with auth.mode 3 and one client. Joins with: a login file (the start of the client), the saved token
    (reconnect), a cancelled token, a wrong password, an unknown user, a sleeping hook, a hook that errors, one that
    never answers, a DM text, a game that accepts everyone, a first password, a world reboot, through a relay that
    keeps the bytes, with another server key, and at last too many attempts."""
    p = Probe("odprobe", timeout=15)
    work = odh_module.OUT / f"login_{slot_name('s')}"
    for folder in (work, SCENE / "data"):
        shutil.rmtree(folder, ignore_errors=True)
        folder.mkdir(parents=True)
    key_file = work / "key.txt"
    stored = make_hash(key_file, "Alice", PASSWORD)
    (SCENE / "data" / "od_first_logins.txt").write_text(
        "".join(f"{n} {make_hash(key_file, n, PASSWORD)}\n" for n in ("Sleeper", "Careless")) +
        f"Alice {stored}\n", "utf-8")
    for f in p.dir.glob("logins*.txt"):
        f.unlink()
    (p.dir / "login.txt").write_text(f"alice\n{PASSWORD}\n", "utf-8")
    fails = []

    def check(ok, what):
        print(f"  {case}: {'ok  ' if ok else 'FAIL'} {what}")
        if not ok:
            fails.append(f"{case}: {what}")

    relay = None
    try:
        start_scene(p, f"opendream.login_file={p.dir.name}/login.txt", server=(
            "auth.mode=3", f"opendream.login_key_file={key_file}", "opendream.login_timeout=6", "opendream.login_attempts=20",
            "net.max_rapid_connections=200"))
        log = server_log()
        c = Client(p, ProbeError, log)
        p.wait_ready()
        port = scene_state().get("scene_od_port")

        first = c.text()
        check(re.search(r"LOGIN in mob=Alice client=Alice ckey=alice names=Alice\s", first),
              "a login from this machine has the key that DM gave (no localhost@) as mob.key, client.key and ckey")
        check("LOGIN client new key=Alice ckey=alice" in first and first.find("LOGIN banned? key=Alice") < first.find("LOGIN client new"),
              "IsBanned() runs with that key, before client/New()")
        store = (p.dir / "logins.txt").read_text("utf-8")
        token = store.strip().split("\t")[3]
        check(len(token) == 64 and PASSWORD not in store, "the client's file has the token and not the password")

        # The saved token
        retries = c.login().get("retries")
        c.leave()
        c.connect(port)
        check(c.is_in("Alice") and c.login().get("retries") == retries + 1 and '"token":"' + token in c.text().replace(" ", ""),
              "joins again with the saved token, no question")
        c.start()
        connects = c.send("status").get("connects", 0)
        p.command("reboot-world")
        back = c.wait(lambda: c.send("status").get("connects", 0) > connects and c.level() == "InGame", 40)
        check(back and c.is_in("Alice"), "back after world.Reboot() with the saved token")

        # The same account from a second client: the first one leaves, as in BYOND
        p2 = Probe("odprobeB", timeout=15)
        (p2.dir / "login.txt").write_text(f"Alice\n{PASSWORD}\n", "utf-8")
        (p2.dir / "logins.txt").unlink(missing_ok=True)
        c.start()
        second_client(p2, f"opendream.login_store={p2.dir.name}/logins.txt", f"opendream.login_file={p2.dir.name}/login.txt")
        left = c.wait(lambda: "Another connection" in (c.send("status").get("menu_message") or ""), 40)
        check(left and c.is_in("Alice") and c.text().count("LOGIN client new key=Alice ") == 1 and "names=Alice\n" in c.text().replace("\r", ""),
              "a second client with the same account takes its place: one client, key Alice")
        odh_module.kill(scene_state().get("od_client2"))
        (p2.dir / "login.txt").unlink()
        c.wait(lambda: "LOGIN client del" in c.text().rsplit("LOGIN in", 1)[-1], 40)
        c.connect(port)
        check(c.is_in("Alice"), "the first client joins again with its own token")

        # A database outage must not cost anyone their saved login
        p.command("outage")
        c.wait(lambda: "LOGIN outage" in c.text(), 5)
        kept = next(l for l in (p.dir / "logins.txt").read_text("utf-8").splitlines() if l.startswith(f"127.0.0.1:{port}\t"))
        c.leave()
        c.connect(port)
        told = c.wait(lambda: "unavailable" in (c.login().get("message") or ""))
        check(told and not c.login().get("asking") and "LOGIN client new" not in c.text() and
              kept in (p.dir / "logins.txt").read_text("utf-8"), "a retry refusal shows its text, keeps the token and doesn't ask for the password")
        c.wait(lambda: "LOGIN outage over" in c.text(), 10)
        c.connect(port)
        check(c.is_in("Alice"), "and the same token works afterwards")

        # A cancelled token: one question, no loop, nothing of the world
        p.command("cancel-tokens")
        c.wait(lambda: "LOGIN tokens cancelled" in c.text(), 5)
        c.leave()
        retries = c.login().get("retries")
        c.connect(port)
        asked = c.wait(lambda: "no longer valid" in (c.login().get("message") or ""))
        time.sleep(1.5)  # A loop would try again now
        check(asked and c.login().get("asking") and c.login().get("retries") == retries + 1 and "LOGIN client new" not in c.text(),
              f"a cancelled token asks for the password once ({c.login().get('message')!r})")
        check("\t" + token not in (p.dir / "logins.txt").read_text("utf-8"), "the refused token is gone from the file")

        # Wrong password and unknown user look the same
        times = {}
        for user in ("Alice", "Nobody"):
            t0 = time.time()
            got = c.type(user, "not the password")
            times[user] = time.time() - t0
            check(got == WRONG_TEXT and "LOGIN client new" not in c.text() and "LOGIN banned?" not in c.text(),
                  f"{user} with a wrong password: {got!r}, no client made")
        print(f"  {case}: seconds to the refusal: " + ", ".join(f"{k} {v:.2f}" for k, v in times.items()))
        check(c.type("ALICE", PASSWORD) == "in" and c.is_in("Alice"), "the right password after that, typed as ALICE: in as Alice")

        got = c.join(port, "Blocked", "x")
        check(got == "Blocked by the scene", f"the game's own text: {got!r}")
        got = c.join(port, "Careless", "wrong")
        check(got == WRONG_TEXT and "LOGIN client new" not in c.text(), f"od_login() that returns 1 lets no wrong password in: {got!r}")
        got = c.join(port, "Broken", "x")
        check("could not check" in (got or "") and "LOGIN client new" not in c.text(), f"a runtime error in the hook: {got!r}")
        got = c.join(port, "Stuck", "x")
        check("took too long" in (got or ""), f"a hook that never returns: {got!r}")
        got = c.join(port, "Sleeper", PASSWORD)
        text = c.text()
        ticks = text[text.find("LOGIN dump hash"):text.find("LOGIN slept")].count("LOGIN tick")
        check(got == "in" and ticks >= 4, f"a hook that sleeps 3 s: {got!r}, {ticks} world ticks meanwhile")

        # The first password of a new account
        c.leave()
        check(c.join(port, "Carol", "first one") == WRONG_TEXT, "a new name gets in only when the game allows it")
        c.type("Alice", PASSWORD)
        p.command('allow-first "Carol D"')
        c.wait(lambda: "LOGIN first allowed" in c.text(), 5)
        check(c.join(port, "Carol D", "first one") == "in" and c.is_in("Carol D"), "the first password sets the account")
        check(c.join(port, "Carol D", "second") == WRONG_TEXT, "and then only that password fits")

        # Through the relay: another address, so the client does not know it yet
        relay = Capture(port)
        c.leave()
        c.connect(relay.port)
        asked = c.wait(lambda: c.login().get("asking"))
        check(asked and "first time" in (c.login().get("message") or "") and "LOGIN dump" not in c.text(), "a new server: the menu asks and shows its key")
        check(c.type("Alice", PASSWORD) == "in" and c.is_in("Alice"), "logs in through the relay")
        time.sleep(1)
        new_token = next(l.split("\t")[3] for l in (p.dir / "logins.txt").read_text("utf-8").splitlines()
                         if l.startswith(f"127.0.0.1:{relay.port}\t"))
        found = [n for n, s in (("password", PASSWORD), ("token", new_token), ("key", "Alice"), ("world text", "LOGINMARKER"),
                                ("name of a file", "tiles.dmi")) if relay.has(s)]
        check(len(relay.bytes) > 20 and not found, f"{len(relay.bytes)} datagrams have none of the texts (found: {found})")

        # Another key for a known address
        line = (p.dir / "logins.txt").read_text("utf-8").splitlines()[0].split("\t")
        c.leave()
        (p.dir / "logins_fake.txt").write_text("\t".join([f"127.0.0.1:{port}", "A" * 43 + "=", "Alice", "a-token"]) + "\n", "utf-8")
        p.set_cvar("opendream.login_store", f"{p.dir.name}/logins_fake.txt")
        c.connect(port)
        changed = c.wait(lambda: c.login().get("key_changed"))
        c.p.send("login", "send", "Alice", PASSWORD)
        time.sleep(1)
        check(changed and "WARNING" in (c.login().get("message") or "") and "LOGIN dump" not in c.text() and c.level() == "Initialize",
              "a changed server key: a warning, and nothing is sent")
        c.p.send("login", "trust")
        check(c.type("Alice", PASSWORD) == "in", "in after the player trusts the new key")

        # Nothing secret in the logs, the DM's view has no password
        logs = log.read_text("utf-8", "replace")
        client_log = (odh_module.OUT / "scene_od_client.log").read_text("utf-8", "replace")
        engine_lines = "\n".join(l for l in logs.splitlines() if "LOGIN dump" not in l)
        tokens = set(re.findall(r'"token":\s*"([0-9a-f]{64})"', logs)) | {token, new_token}
        check(PASSWORD not in logs and "not the password" not in logs and "first one" not in logs, "no password in the server log or in what DM gets")
        check("$argon2id$" not in logs and not any(t in engine_lines for t in tokens), "no hash or token in the server log")
        check(PASSWORD not in client_log and "not the password" not in client_log and not any(t in client_log for t in tokens),
              "no password or token in the client log")
        check("[ERRO]" not in "\n".join(l for l in client_log.splitlines() if "login" in l.lower()), "no error lines about logins in the client log")

        # Too many attempts, last: the address is locked after it
        c.leave()
        c.connect(port)
        c.wait(lambda: c.level() == "InGame", 15)
        got = None
        for _ in range(22):
            got = c.join(port, "Alice", "bad") if c.level() == "InGame" else c.type("Alice", "bad")
            if got != WRONG_TEXT:
                break
        check("Too many" in (got or ""), f"many wrong passwords: {got!r}")
        got = c.type("Alice", PASSWORD)
        check("Too many" in (got or "") and "LOGIN dump" not in c.text(), "then the right one is refused too, and DM is not asked")
    except (ProbeError, RuntimeError) as e:
        fails.append(f"{case}: {type(e).__name__}: {e}")
    finally:
        if relay:
            relay.close()
        (p.dir / "login.txt").unlink(missing_ok=True)
        odh_module.cmd_stop(["scene"])  # Its cvars are for no other case
        shutil.rmtree(SCENE / "data", ignore_errors=True)
    return fails


def second_client(probe, *cvars):
    subprocess.run([sys.executable, "-I", str(HERE.parent / "odh.py"), "od-client", ".", "--scene", "--second", "--no-wait",
                    "--cvar", probe.cvar, *sum((["--cvar", c] for c in cvars), [])], capture_output=True, timeout=60)


def paused(log, tick):
    """The scene logs a tick every 0.5 s unless the server is paused"""
    before = log.read_text("utf-8", "replace").count(tick)
    time.sleep(1.5)
    return log.read_text("utf-8", "replace").count(tick) == before


def run_loginpaused(case, golden, Probe, ProbeError, server_log, scene_state):
    """Logging in to an empty server that is paused by world.sleep_offline. A hook that sleeps (e.g. on a database query)
    used to hang there until the login timed out."""
    p, p2 = Probe("odprobe", timeout=15), Probe("odprobeB", timeout=15)
    work = odh_module.OUT / f"login_{slot_name('s')}"
    for folder in (work, SCENE / "data"):
        shutil.rmtree(folder, ignore_errors=True)
        folder.mkdir(parents=True)
    key_file = work / "key.txt"
    (SCENE / "data" / "od_first_logins.txt").write_text(
        "".join(f"{n} {make_hash(key_file, n, PASSWORD)}\n" for n in ("Alice", "Sleeper")), "utf-8")
    for probe, user in ((p, "Alice"), (p2, "Sleeper")):
        for f in probe.dir.glob("logins*.txt"):
            f.unlink()
        (probe.dir / "login.txt").write_text(f"{user}\n{PASSWORD}\n", "utf-8")
    fails = []
    started = False

    def check(ok, what):
        print(f"  {case}: {'ok  ' if ok else 'FAIL'} {what}")
        if not ok:
            fails.append(f"{case}: {what}")

    try:
        start_scene(p, f"opendream.login_file={p.dir.name}/login.txt", defines=["OFFLINE"], server=(
            "auth.mode=3", f"opendream.login_key_file={key_file}", "opendream.login_timeout=8"))
        log = server_log()
        c = Client(p, ProbeError, log)
        p.wait_ready()
        port = scene_state().get("scene_od_port")
        c.leave()
        check(paused(log, "LOGIN tick"), "the empty server runs no ticks")
        c.connect(port)
        check(c.is_in("Alice"), "a login whose hook does not sleep gets in")
        got = c.join(port, "Sleeper", PASSWORD)
        check(got == "in" and "LOGIN slept" in c.text(), f"a login whose hook sleeps gets in: {got!r}")
        got = c.join(port, "Sleeper", "wrong")
        check(got == WRONG_TEXT, f"and is refused with a wrong password: {got!r}")
        check(paused(log, "LOGIN tick"), "the server pauses again after the refusal")

        c.type("Alice", PASSWORD)
        c.start()
        started = True
        second_client(p2, f"opendream.login_store={p2.dir.name}/logins.txt", f"opendream.login_file={p2.dir.name}/login.txt")
        asked = c.wait(lambda: 'LOGIN dump hash args ["Sleeper"' in c.text(), 40)
        p.send("disconnect")
        gone = c.wait(lambda: "LOGIN client del key=Alice" in c.text(), 2)
        check(asked and gone and "LOGIN slept" not in c.text() and c.is_in("Sleeper"), "gets in when the last player leaves while its hook sleeps")
    except (ProbeError, RuntimeError) as e:
        fails.append(f"{case}: {type(e).__name__}: {e}")
    finally:
        for probe in (p, p2):
            (probe.dir / "login.txt").unlink(missing_ok=True)
        if started:
            odh_module.kill(scene_state().get("od_client2"))
        odh_module.cmd_stop(["scene"])
        shutil.rmtree(SCENE / "data", ignore_errors=True)
    return fails


def run_bannedpaused(case, golden, Probe, ProbeError, server_log, scene_state):
    """Same as loginpaused, but for a world.IsBanned() that sleeps, with auth.mode 2"""
    p = Probe("odprobe", timeout=15)
    for f in p.dir.glob("logins*.txt"):
        f.unlink()
    fails = []

    def check(ok, what):
        print(f"  {case}: {'ok  ' if ok else 'FAIL'} {what}")
        if not ok:
            fails.append(f"{case}: {what}")

    try:
        start_scene(p, defines=["OFFLINE"], server=("auth.mode=2",), scene="isbanned")
        log = server_log()
        c = Client(p, ProbeError, log)
        p.wait_ready()
        port = scene_state().get("scene_od_port")
        for name, secs in (("After1", 10), ("Sleeper1", 15)):
            c.leave()
            check(paused(log, "BAN tick"), "the empty server runs no ticks")
            p.set_cvar("player.name", name)
            c.connect(port)
            check(c.wait(lambda: f"BAN login key={name}" in c.text(), secs), f"{name} gets in")
        c.leave()
        check(paused(log, "BAN tick"), "the server pauses again")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        odh_module.cmd_stop(["scene"])
    return fails


def run_loginoff(case, golden, Probe, ProbeError, server_log, scene_state):
    """The same game with auth.mode 2: no question, and the hooks are not called. A client that logged in to this server
    before leaves with a warning. The relay finds the world's text (so the check of case login can fail). A game
    without the hooks does not start with auth.mode 3."""
    p = Probe("odprobe", timeout=15)
    for f in p.dir.glob("logins*.txt"):
        f.unlink()
    fails = []

    def check(ok, what):
        print(f"  {case}: {'ok  ' if ok else 'FAIL'} {what}")
        if not ok:
            fails.append(f"{case}: {what}")

    relay = None
    try:
        start_scene(p, server=("auth.mode=2",))
        log = server_log()
        c = Client(p, ProbeError, log)
        p.wait_ready()
        port = scene_state().get("scene_od_port")
        first = c.text()
        check(re.search(r"LOGIN in mob=[^@ ]+ client=[^@ ]+ ckey=[^@ ]+ ", first) and "LOGIN dump" not in first and "no one has to log in" in first,
              "mode 2: in at once, no hook called, the log says that logins are off")
        check(not (p.dir / "logins.txt").exists(), "the client keeps nothing about a server with no login")

        relay = Capture(port)
        c.leave()
        c.connect(relay.port)
        check(c.wait(lambda: "LOGIN in mob=" in c.text()) and c.wait(lambda: relay.has("LOGINMARKER"), 5),
              "the relay sees the world's text in mode 2")

        c.leave()
        (p.dir / "logins_known.txt").write_text(f"127.0.0.1:{port}\t{'A' * 43}=\tAlice\ta-token\n", "utf-8")
        p.set_cvar("opendream.login_store", f"{p.dir.name}/logins_known.txt")
        c.connect(port)
        warned = c.wait(lambda: "does not now" in (c.login().get("message") or ""))
        check(warned and c.level() == "Initialize", "a server that asked before and does not now: left with a warning")
        c.connect(port)
        check(c.wait(lambda: c.level() == "InGame"), "a second connect joins it")
        odh_module.cmd_stop(["scene"])

        other = HERE.parent / "scenes" / "isbanned"
        subprocess.run([str(odh_module.OD / "bin/DMCompiler/DMCompiler.exe"), "--suppress-unimplemented", "scene.dme"],
                       cwd=other, capture_output=True, timeout=60)
        r = subprocess.run([server_exe(), *odh_module.LOCAL_ONLY, "--cvar", f"net.port={port}", "--cvar", "opendream.topic_port=0",
                            "--cvar", f"opendream.json_path={other / 'scene.json'}", "--cvar", "auth.mode=3"],
                           capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=60)
        said = [l for l in r.stdout.splitlines() if "auth.mode is 3" in l]
        check(r.returncode == 1 and said, f"mode 3 without the hooks: exit {r.returncode}, {said[:1]}")
    except (ProbeError, subprocess.TimeoutExpired) as e:
        fails.append(f"{case}: {type(e).__name__}: {e}")
    finally:
        if relay:
            relay.close()
        odh_module.cmd_stop(["scene"])
    return fails
