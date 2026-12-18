"""world.IsBanned() on connect (scenes/isbanned). OD never called it: bans and whitelists of /tg/ and TGMC did
nothing. BYOND calls it before the client is made and before client/New; a true result denies the login."""
import re
import time


def run_isbanned(case, golden, odh, Probe, ProbeError, server_log, scene_state):
    """The harness client joins (default IsBanned: null, it gets in; IsBanned gets key, address, computer_id
    and "seeker", the same computer_id as client.computer_id). Then it joins again under other names:
    Denied (a list with desc): refused, the menu shows the desc, no client/New, no second try;
    Plain (1): refused with the default text; LoginBanned (Login=1): gets in; Sleeper (IsBanned sleeps 3 s): the
    world ticks on meanwhile, then it gets in; Sleeper2 leaves while IsBanned sleeps: no client is made."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "isbanned", 320, 320, "--od-only", "--wait", 0, "--cvar", p.cvar)
    log = server_log()
    fails = []

    def text(since):
        return log.read_bytes()[since:].decode("utf-8", "replace")

    def wait(test, secs):
        end = time.time() + secs
        while time.time() < end:
            if test():
                return True
            time.sleep(0.1)
        return test()

    def runlevel():
        try:
            return p.send("status")
        except ProbeError:
            return {}

    def join_as(name):
        p.send("disconnect")
        wait(lambda: runlevel().get("runlevel") == "Initialize", 10)
        p.set_cvar("player.name", name)
        since = log.stat().st_size
        p.send("connect", scene_state().get("scene_od_port"))
        return since

    def windows():
        # Windows on the UI root (a popup is one): their lines in the probe's UI tree
        return [l.split(" vis=")[0].strip() for l in p.send("ui")["tree"]
                if "Window" in l.split(" vis=")[0] and "vis=True" in l]

    name0 = None
    try:
        p.wait_ready()
        name0 = p.get_cvar("player.name")
        fresh_windows = windows()
        first = text(0)
        ask = re.search(r"BAN ask key=(\S+) address=(\S*) cid=(\S*) type=(\S*)", first)
        new = re.search(r"BAN client new key=(\S+) address=(\S*) cid=(\S*) connection=(\S*)", first)
        default = re.search(r"BAN default key=\S+ result=(\S+)", first)
        print(f"  {case}: first join: ask {ask and ask.groups()}, client/New {new and new.groups()}, "
              f"default result {default and default[1]}")
        if not ask:
            fails.append(f"{case}: world.IsBanned() was not called for the first join")
        else:
            if not new or ask[3] != new[3] or ask[2] != new[2]:
                fails.append(f"{case}: IsBanned() got address/computer_id {ask[2]}/{ask[3]}, the client has "
                             f"{new and new[2]}/{new and new[3]}")
            if ask[4] != "seeker":
                fails.append(f"{case}: IsBanned() type {ask[4]!r}, want 'seeker'")
            if first.find("BAN ask") > first.find("BAN client new"):
                fails.append(f"{case}: client/New came before world.IsBanned()")
        if not default or default[1] != "null":
            fails.append(f"{case}: the default IsBanned() gave {default and default[1]}, want null")

        for name, want in (("Denied1", "Denied by the scene: go away"), ("Plain1", "You are banned from this world.")):
            since = join_as(name)
            got = wait(lambda: want in (runlevel().get("menu_message") or ""), 15)
            time.sleep(3)  # a client that tries again would ask again
            st = runlevel()
            log_now = text(since)
            made = re.search(rf"BAN client new key=\S*{name}", log_now)
            msg = st.get("menu_message") or ""
            print(f"  {case} {name}: runlevel {st.get('runlevel')}, menu {msg!r}, "
                  f"asks {log_now.count('BAN ask key=')}, client made {bool(made)}")
            if want not in msg:
                fails.append(f"{case} {name}: the menu shows {msg!r}, want {want!r}")
            if made:
                fails.append(f"{case} {name}: a client was made (client/New ran) for a denied player")
            if log_now.count(f"BAN ask key=") > 1:
                fails.append(f"{case} {name}: IsBanned() asked {log_now.count('BAN ask key=')} times: the client tried again")
            if not got:
                fails.append(f"{case} {name}: no refusal within 15 s")

        since = join_as("LoginBanned1")
        ok = wait(lambda: re.search(r"BAN login key=\S*LoginBanned1", text(since)) is not None, 15)
        print(f"  {case} LoginBanned1: in {ok}")
        if not ok:
            fails.append(f"{case} LoginBanned1: Login=1 did not let the player in")

        since = join_as("Sleeper1")
        ok = wait(lambda: re.search(r"BAN login key=\S*Sleeper1", text(since)) is not None, 20)
        log_now = text(since)
        ask_at = log_now.find("BAN ask key=")
        slept_at = log_now.find("BAN slept")
        ticks = log_now[ask_at:slept_at].count("BAN tick") if ask_at >= 0 and slept_at > ask_at else 0
        print(f"  {case} Sleeper1: in {ok}, world ticks while IsBanned() slept {ticks}")
        if not ok:
            fails.append(f"{case} Sleeper1: not in after IsBanned() slept")
        if ticks < 4:
            fails.append(f"{case} Sleeper1: {ticks} tick lines while IsBanned() slept 3 s (the world waited)")

        since = join_as("Sleeper2")
        wait(lambda: "BAN ask key=" in text(since), 10)
        time.sleep(0.5)
        p.send("disconnect")
        wait(lambda: "BAN slept key=" in text(since), 10)
        time.sleep(1.5)
        log_now = text(since)
        made = re.search(r"BAN client new key=\S*Sleeper2", log_now)
        print(f"  {case} Sleeper2 (left while IsBanned() slept): client made {bool(made)}")
        if made:
            fails.append(f"{case} Sleeper2: a client was made for a player who left while IsBanned() slept")

        # The server still takes players
        since = join_as("After1")
        ok = wait(lambda: re.search(r"BAN login key=\S*After1", text(since)) is not None, 15)
        if not ok:
            fails.append(f"{case} After1: a player could not join after the others")
        # Back in a game after refusals and a disconnect with a reason: no window or text of them is left over the
        # game (a popup stayed drawn over the next scene's map)
        time.sleep(1)
        now_windows = windows()
        msg = runlevel().get("menu_message")
        print(f"  {case} After1: windows {now_windows} (fresh join {fresh_windows}), menu text {msg!r}")
        if sorted(now_windows) != sorted(fresh_windows):
            fails.append(f"{case} After1: windows over the game {now_windows}, a fresh join had {fresh_windows}")
        if msg:
            fails.append(f"{case} After1: the menu's text {msg!r} is still kept in game")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        if name0:
            try:
                p.set_cvar("player.name", name0)
            except ProbeError:
                pass
    return fails
