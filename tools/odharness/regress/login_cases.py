"""Cases for the main menu and for password logins (auth.mode 3), using scenes/login. See docs/password-login.md."""
import os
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
from probe import USER_DATA, slot_name

HERE = Path(__file__).resolve().parent
SCENE = HERE.parent / "scenes" / "login"
PASSWORD = "Correct-Horse_42 battery"
WRONG_TEXT = "Incorrect username or password."


class Capture:
    """A UDP relay to the server that records every datagram"""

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
                    pass  # the port was closed

    def has(self, text):
        whole = b"\n".join(self.bytes)
        return any(text.encode(e) in whole for e in ("utf-8", "utf-16-le"))

    def close(self):
        self.stopped = True
        self.thread.join(2)


class Client:
    """The scene's client along with the server log"""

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
        """Makes text() only return the log from this point on"""
        self.mark = self.log.stat().st_size

    def text(self):
        return self.log.read_bytes()[self.mark:].decode("utf-8", "replace")

    def level(self):
        return self.send("status").get("runlevel")

    def login(self):
        return self.send("login")

    def verb(self, command, line):
        """Runs a scene verb. Right after a join the client may not know its verbs yet, so it tries again"""
        def done():
            self.p.command(command)
            return self.wait(lambda: line in self.text(), 1)
        if not self.wait(done, 10):
            raise self.error(f"{command} did not run")

    def fits(self):
        """The menu's texts are all inside its box"""
        time.sleep(0.2)  # let the layout settle
        over = self.login().get("overflow")
        if over != []:
            print(f"    overflow: {over}")
        return over == []

    def leave(self):
        self.send("disconnect")
        self.wait(lambda: self.level() == "Initialize" and self.login().get("menu"), 10)

    def connect(self, port):
        self.start()
        self.p.send("connect", port)

    def join(self, port, user, password):
        """Connects, fills in the login when asked, and waits for the result"""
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
    """Starts the scene with its own client, since the shared one can't take a case's cvars"""
    # Small, but big enough for the main menu with a long message
    args = [scene, "816", "439", "--od-only", "--wait", "0", "--no-shot", "--cvar", p.cvar,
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


class LoginScene:
    """The login scene with auth.mode 3 and a client that has just logged in as Alice. Used as a context manager, it also
    checks that no secrets ended up in the logs"""

    def __init__(self, case, Probe, ProbeError, server_log, scene_state, attempts=20):
        self.case, self.error, self.server_log, self.scene_state, self.attempts = case, ProbeError, server_log, scene_state, attempts
        self.p = Probe("odprobe", timeout=15)
        self.fails = []
        self.relay = None

    def check(self, ok, what):
        print(f"  {self.case}: {'ok  ' if ok else 'FAIL'} {what}")
        if not ok:
            self.fails.append(f"{self.case}: {what}")

    def __enter__(self):
        p = self.p
        work = odh_module.OUT / f"login_{slot_name('s')}"
        for folder in (work, SCENE / "data"):
            shutil.rmtree(folder, ignore_errors=True)
            folder.mkdir(parents=True)
        key_file = work / "key.txt"
        (SCENE / "data" / "od_first_logins.txt").write_text(
            "".join(f"{n} {make_hash(key_file, n, PASSWORD)}\n" for n in ("Sleeper", "Careless", "Alice")), "utf-8")
        for f in p.dir.glob("logins*.txt"):
            f.unlink()
        (p.dir / "login.txt").write_text(f"alice\n{PASSWORD}\n", "utf-8")
        start_scene(p, f"opendream.login_file={p.dir.name}/login.txt", server=(
            "auth.mode=3", f"opendream.login_key_file={key_file}", "opendream.login_timeout=4",
            f"opendream.login_attempts={self.attempts}", "net.max_rapid_connections=200"))
        self.log = self.server_log()
        self.c = Client(p, self.error, self.log)
        p.wait_ready()
        self.port = self.scene_state().get("scene_od_port")
        return self

    def check_logs(self):
        logs = self.log.read_text("utf-8", "replace")
        client_log = (odh_module.OUT / "scene_od_client.log").read_text("utf-8", "replace")
        engine_lines = "\n".join(l for l in logs.splitlines() if "LOGIN dump" not in l)
        tokens = set(re.findall(r'"token":\s*"([0-9a-f]{64})"', logs))
        for f in self.p.dir.glob("logins*.txt"):
            tokens |= set(re.findall(r"\t([0-9a-f]{64})$", f.read_text("utf-8"), re.M))
        passwords = (PASSWORD, "not the password", "first one")
        self.check(not any(s in logs for s in passwords), "no password in the server log or in what DM gets")
        self.check("$argon2id$" not in logs and not any(t in engine_lines for t in tokens), "no hash or token in the server log")
        self.check(not any(s in client_log for s in (*passwords, *tokens)), "no password or token in the client log")
        self.check("[ERRO]" not in "\n".join(l for l in client_log.splitlines() if "login" in l.lower()), "no error lines about logins in the client log")

    def __exit__(self, kind, error, trace):
        try:
            if error is None:
                self.check_logs()
            elif isinstance(error, (self.error, RuntimeError)):
                self.fails.append(f"{self.case}: {type(error).__name__}: {error}")
                return True
        finally:
            if self.relay:
                self.relay.close()
            (self.p.dir / "login.txt").unlink(missing_ok=True)
            odh_module.cmd_stop(["scene"])  # other cases can't use this client's cvars
            shutil.rmtree(SCENE / "data", ignore_errors=True)


def run_login(case, golden, Probe, ProbeError, server_log, scene_state):
    """Logging in with a password, with a saved token, and what happens when the game turns either down"""
    with LoginScene(case, Probe, ProbeError, server_log, scene_state) as login:
        p, c, port, check = login.p, login.c, login.port, login.check
        first = c.text()
        check(re.search(r"LOGIN in mob=Alice client=Alice ckey=alice names=Alice\s", first),
              "a login from this machine has the key that DM gave (no localhost@) as mob.key, client.key and ckey")
        check("LOGIN client new key=Alice ckey=alice" in first and first.find("LOGIN banned? key=Alice") < first.find("LOGIN client new"),
              "IsBanned() runs with that key, before client/New()")
        store = (p.dir / "logins.txt").read_text("utf-8")
        token = store.strip().split("\t")[3]
        check(len(token) == 64 and PASSWORD not in store, "the client's file has the token and not the password")

        # Reconnect with the saved token
        retries = c.login().get("retries")
        c.leave()
        c.connect(port)
        check(c.is_in("Alice") and c.login().get("retries") == retries + 1 and '"token":"' + token in c.text().replace(" ", ""),
              "joins again with the saved token, no question")
        c.start()
        connects = c.send("status").get("connects", 0)
        c.verb("reboot-world", "LOGIN rebooting")
        back = c.wait(lambda: c.send("status").get("connects", 0) > connects and c.level() == "InGame", 40)
        check(back and c.is_in("Alice"), "back after world.Reboot() with the saved token")

        # A database outage must not cost anyone their saved login
        c.verb("outage", "LOGIN outage")
        kept = next(l for l in (p.dir / "logins.txt").read_text("utf-8").splitlines() if l.startswith(f"127.0.0.1:{port}\t"))
        c.leave()
        c.connect(port)
        told = c.wait(lambda: "unavailable" in (c.login().get("message") or ""))
        check(told and not c.login().get("asking") and "LOGIN client new" not in c.text() and
              kept in (p.dir / "logins.txt").read_text("utf-8"), "a retry refusal shows its text, keeps the token and doesn't ask for the password")
        c.wait(lambda: "LOGIN outage over" in c.text(), 10)
        c.connect(port)
        check(c.is_in("Alice"), "and the same token works afterwards")

        # A cancelled token should ask for the password once, and not send anything from the world
        c.verb("cancel-tokens", "LOGIN tokens cancelled")
        c.leave()
        retries = c.login().get("retries")
        c.connect(port)
        asked = c.wait(lambda: "session has expired" in (c.login().get("message") or ""))
        time.sleep(1.5)  # enough time for a retry loop to show up
        check(asked and c.login().get("asking") and c.login().get("retries") == retries + 1 and "LOGIN client new" not in c.text(),
              f"a cancelled token asks for the password once ({c.login().get('message')!r})")
        check("\t" + token not in (p.dir / "logins.txt").read_text("utf-8"), "the refused token is gone from the file")

        # A wrong password and an unknown user should look the same
        times = {}
        for user in ("Alice", "Nobody"):
            t0 = time.time()
            got = c.type(user, "not the password")
            times[user] = time.time() - t0
            check(got == WRONG_TEXT and "LOGIN client new" not in c.text() and "LOGIN banned?" not in c.text(),
                  f"{user} with a wrong password: {got!r}, no client made")
        print(f"  {case}: seconds to the refusal: " + ", ".join(f"{k} {v:.2f}" for k, v in times.items()))
        check(c.type("ALICE", PASSWORD) == "in" and c.is_in("Alice"), "the right password after that, typed as ALICE: in as Alice")
    return login.fails


def run_loginhooks(case, golden, Probe, ProbeError, server_log, scene_state):
    """Everything od_login_hash() and od_login() can do to a login, and the attempt limit"""
    with LoginScene(case, Probe, ProbeError, server_log, scene_state, attempts=10) as login:
        p, c, port, check = login.p, login.c, login.port, login.check
        got = c.join(port, "Blocked", "x")
        check(got == "Blocked by the scene", f"the game's own text: {got!r}")
        check(c.fits(), "a short refusal and the key fit in the menu")
        got = c.join(port, "Wordy", "x")
        check("Appeal at" in (got or "") and c.fits(), "so does a long refusal by the game")
        got = c.join(port, "Careless", "wrong")
        check(got == WRONG_TEXT and "LOGIN client new" not in c.text(), f"od_login() that returns 1 lets no wrong password in: {got!r}")
        got = c.join(port, "Broken", "x")
        check("server error" in (got or "") and "LOGIN client new" not in c.text(), f"a runtime error in the hook: {got!r}")
        got = c.join(port, "Stuck", "x")
        check("timed out" in (got or ""), f"a hook that never returns: {got!r}")
        got = c.join(port, "Sleeper", PASSWORD)
        text = c.text()
        ticks = text[text.find("LOGIN dump hash"):text.find("LOGIN slept")].count("LOGIN tick")
        check(got == "in" and ticks >= 3, f"a hook that sleeps 2 s: {got!r}, {ticks} world ticks meanwhile")

        # Setting the first password of a new account
        c.leave()
        check(c.join(port, "Carol", "first one") == WRONG_TEXT, "a new name gets in only when the game allows it")
        c.type("Alice", PASSWORD)
        c.verb('allow-first "Carol D"', "LOGIN first allowed")
        check(c.join(port, "Carol D", "first one") == "in" and c.is_in("Carol D"), "the first password sets the account")
        check(c.join(port, "Carol D", "second") == WRONG_TEXT, "and then only that password fits")

        # Do this last, since it locks out our address
        for _ in range(12):
            got = c.type("Alice", "bad")
            if got != WRONG_TEXT:
                break
        check("Too many" in (got or ""), f"many wrong passwords: {got!r}")
        got = c.type("Alice", PASSWORD)
        check("Too many" in (got or "") and "LOGIN dump" not in c.text(), "then the right one is refused too, and DM is not asked")
    return login.fails


def run_loginwire(case, golden, Probe, ProbeError, server_log, scene_state):
    """Another client on the same account, what goes over the wire, and servers with a new or different key"""
    with LoginScene(case, Probe, ProbeError, server_log, scene_state) as login:
        p, c, port, check = login.p, login.c, login.port, login.check
        # Log in to the same account from a second client, which should kick the first one like in BYOND
        p2 = Probe("odprobeB", timeout=15)
        (p2.dir / "login.txt").write_text(f"Alice\n{PASSWORD}\n", "utf-8")
        (p2.dir / "logins.txt").unlink(missing_ok=True)
        c.start()
        second_client(p2, f"opendream.login_store={p2.dir.name}/logins.txt", f"opendream.login_file={p2.dir.name}/login.txt")
        left = c.wait(lambda: "Another connection" in (c.send("status").get("menu_message") or ""), 40)
        check(left and c.is_in("Alice") and c.text().count("LOGIN client new key=Alice ") == 1 and "names=Alice\n" in c.text().replace("\r", ""),
              "a second client with the same account takes its place: one client, key Alice")
        p2.send("disconnect")
        odh_module.kill(scene_state().get("od_client2"))
        (p2.dir / "login.txt").unlink()
        c.wait(lambda: "LOGIN client del" in c.text().rsplit("LOGIN in", 1)[-1], 40)
        c.connect(port)
        check(c.is_in("Alice"), "the first client joins again with its own token")

        # The relay has a different address, so the client treats it as a new server
        relay = login.relay = Capture(port)
        c.leave()
        c.connect(relay.port)
        asked = c.wait(lambda: c.login().get("asking"))
        check(asked and "first time" in (c.login().get("message") or "") and "LOGIN dump" not in c.text(), "a new server: the menu asks and shows its key")
        check(c.fits(), "the first login text fits")
        check(c.type("Alice", PASSWORD) == "in" and c.is_in("Alice"), "logs in through the relay")
        c.wait(lambda: "Sent " in c.text(), 5)  # the world's state has gone out
        new_token = next(l.split("\t")[3] for l in (p.dir / "logins.txt").read_text("utf-8").splitlines()
                         if l.startswith(f"127.0.0.1:{relay.port}\t"))
        found = [n for n, s in (("password", PASSWORD), ("token", new_token), ("key", "Alice"), ("world text", "LOGINMARKER"),
                                ("name of a file", "tiles.dmi")) if relay.has(s)]
        check(len(relay.bytes) > 20 and not found, f"{len(relay.bytes)} datagrams have none of the texts (found: {found})")

        # A known address with a different key
        c.leave()
        (p.dir / "logins_fake.txt").write_text("\t".join([f"127.0.0.1:{port}", "A" * 43 + "=", "Alice", "a-token"]) + "\n", "utf-8")
        p.set_cvar("opendream.login_store", f"{p.dir.name}/logins_fake.txt")
        c.connect(port)
        changed = c.wait(lambda: c.login().get("key_changed"))
        c.p.send("login", "send", "Alice", PASSWORD)
        time.sleep(1)
        check(changed and "server's key has changed" in (c.login().get("message") or "") and "LOGIN dump" not in c.text() and c.level() == "Initialize",
              "a changed server key: a warning, and nothing is sent")
        check(c.fits(), "the changed key warning fits")
        c.p.send("login", "trust")
        check(c.type("Alice", PASSWORD) == "in", "in after the player trusts the new key")
    return login.fails


class Menu:
    """Starts clients one after another with the same config file, like a player would. Never uses the real one"""

    def __init__(self, p, error, check):
        self.p, self.error, self.check = p, error, check
        self.config = USER_DATA / f"client_config_{slot_name('connectaddr')}.toml"
        self.old_env = os.environ.get("ROBUST_CONFIG_FILE")

    def __enter__(self):
        self.users = self.user_address()
        self.config.unlink(missing_ok=True)
        os.environ["ROBUST_CONFIG_FILE"] = self.config.name
        return self

    def __exit__(self, *_):
        odh_module.cmd_stop(["scene-client"])
        if self.old_env is None:
            os.environ.pop("ROBUST_CONFIG_FILE", None)
        else:
            os.environ["ROBUST_CONFIG_FILE"] = self.old_env
        self.config.unlink(missing_ok=True)
        self.check(self.user_address() == self.users, "the user's own address is left alone")

    @staticmethod
    def user_address():
        config = USER_DATA / "client_config.toml"
        text = config.read_text("utf-8", "replace") if config.exists() else ""
        return re.findall(r"last_connect_address.*", text)

    def boxes(self):
        """(address, name) from the menu once it's open"""
        end = time.time() + 60
        while time.time() < end:
            try:
                got = self.p.send("mainmenu")
                if got.get("state") == "MainMenuState":
                    return got["address"], got["name"]
            except self.error:
                pass
            time.sleep(0.1)
        raise self.error("no main menu")

    def restart(self, *args):
        """Kills the client like a crash would, then starts a new one"""
        odh_module.cmd_stop(["scene-client"])
        self.p.reset()
        cvars = [self.p.cvar, "opendream.debug_renderperf=true", f"opendream.login_store={self.p.dir.name}/logins.txt"]
        pid = odh_module.spawn([str(odh_module.OD / "bin/Content.Client/OpenDreamClient.exe"), *args, *odh_module.NO_FILE_LOG,
                                *sum((["--cvar", c] for c in cvars), [])], odh_module.OUT / "scene_od_client.log", SCENE)
        s = odh_module.load()
        s.update(scene_od_client=pid, scene_od_client_cvars=cvars)
        odh_module.save(s)

    def connect(self, address, *name):
        self.p.send("mainmenu", address, *name)

    def shows(self, address, name, what):
        got = self.boxes()
        self.check(got == (address, name), f"{what}: {got}")


def run_connectaddr(case, golden, Probe, ProbeError):
    """The main menu must fill in the last address and name on each start. Clients are killed right after connecting, so
    saving can't depend on a clean exit. Doesn't start a server."""
    fails = []

    def check(ok, what):
        print(f"  {case}: {'ok  ' if ok else 'FAIL'} {what}")
        if not ok:
            fails.append(f"{case}: {what}")

    try:
        with Menu(Probe("odprobe", timeout=15), ProbeError, check) as menu:
            menu.restart()
            menu.shows("127.0.0.1:26400", "JoeGenero", "first start")
            menu.connect("127.0.0.1:1", "First")
            menu.restart()
            menu.shows("127.0.0.1:1", "First", "both changed")
            menu.connect("127.0.0.1:1", "Second")
            menu.restart()
            menu.shows("127.0.0.1:1", "Second", "only the name changed")
            menu.connect("127.0.0.1:2")
            menu.restart()
            menu.shows("127.0.0.1:2", "Second", "only the address changed")
            bad = 'no "such" \\ place:x'
            menu.connect(bad, "Third")
            menu.restart()
            menu.shows(bad, "Third", "a bad address")
            menu.connect("127.0.0.1:3", "not a valid name")
            text = menu.config.read_text("utf-8")
            check("127.0.0.1:3" in text and "not a valid name" in text, "a name that's refused")
            menu.restart("--connect", "--connect-address", "udp://127.0.0.1:4", "--username", "Fourth")
            check(menu.p.send("mainmenu").get("state") != "MainMenuState", "joins immediately when started with an address")
            menu.p.send("disconnect")
            menu.shows("127.0.0.1:4", "Fourth", "back in the menu after a start with an address and a name")
            menu.restart("--connect-address", "udp://127.0.0.1:5", "--username", "Fifth")
            menu.shows("127.0.0.1:4", "Fourth", "and at the next start")
            menu.connect("127.0.0.1:4", "Sixth")
            menu.restart()
            menu.shows("127.0.0.1:4", "Sixth", "a name typed after a start with another name")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_loginlast(case, golden, Probe, ProbeError, server_log, scene_state):
    """The main menu also fills in the last login name, but the unencrypted part of a join must use the player name"""
    with LoginScene(case, Probe, ProbeError, server_log, scene_state) as login:
        p, c, check = login.p, login.c, login.check
        with Menu(p, ProbeError, check) as menu:
            relay = login.relay = Capture(login.port)
            here, there = f"127.0.0.1:{login.port}", f"127.0.0.1:{relay.port}"
            menu.restart()
            menu.boxes()
            menu.connect(there, "Player")
            check(c.wait(lambda: c.login().get("asking")), "a new server asks for a login")
            check(c.type("Nobody", "not the password") == WRONG_TEXT, "a wrong password")
            menu.restart()
            menu.shows(there, "Nobody", "the name of a refused login")
            menu.connect(there)
            check(c.wait(lambda: c.login().get("asking")) and c.login().get("user") == "Nobody", "and it's filled in when the server asks")
            c.start()
            check(c.type("Alice", PASSWORD) == "in" and c.is_in("Alice"), "logs in")
            c.leave()
            menu.shows(there, "Alice", "back in the menu after a login")
            menu.restart()
            menu.shows(there, "Alice", "and at the next start")
            relay.bytes.clear()
            c.start()
            menu.connect(there)
            check(c.is_in("Alice"), "joins with the saved login")
            check(relay.has("Player") and not relay.has("Alice"), "the login name is not sent in the open")
            c.leave()
            p.send("login", "logout", there)
            menu.shows(there, "Alice", "after Log out")
            menu.restart()
            menu.shows(there, "Alice", "and at the next start")
            menu.connect(there)
            check(c.wait(lambda: c.login().get("asking")) and c.login().get("user") == "Alice", "asks again, with the name")

            # The other address has its own saved login from the scene's first client
            c.start()
            menu.connect(here, "Player")
            check(c.is_in("Alice"), "joins another server with its saved login")
            menu.restart()
            menu.shows(here, "alice", "the last of two servers")
            text = menu.config.read_text("utf-8", "replace")
            check(PASSWORD not in text and "Player" in text, "no password in the config")

            c.start()
            menu.restart("--connect", "--connect-address", f"udp://{here}", "--username", "Cmdline")
            check(c.is_in("Alice"), "started with an address and a name")
            c.leave()
            relay.bytes.clear()
            menu.connect(there, "Typed")
            check(c.wait(lambda: c.login().get("asking")) and relay.has("Typed") and not relay.has("Cmdline"), "then joins with the name typed in the menu")
            menu.connect(here, "Player")
            c.wait(lambda: c.level() == "InGame")

            store = p.dir / "logins.txt"
            store.write_text(re.sub(r"(?m)^(127[^\t]*\t)[^\t]*", lambda m: m[1] + "A" * 43 + "=", store.read_text("utf-8")), "utf-8")
            menu.restart()
            menu.boxes()
            menu.connect(here)
            check(c.wait(lambda: c.login().get("key_changed")) and c.login().get("user") == "alice", "the server's key changed: warns, with the name")
            menu.restart()
            menu.shows(here, "alice", "and at the next start")
    return login.fails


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
    """Nothing asks for a login with auth.mode 2, and a game without the hooks refuses to start with auth.mode 3"""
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
        warned = c.wait(lambda: "no longer asks" in (c.login().get("message") or ""))
        check(warned and c.level() == "Initialize", "a server that asked before and does not now: left with a warning")
        check(c.fits(), "that warning fits")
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
