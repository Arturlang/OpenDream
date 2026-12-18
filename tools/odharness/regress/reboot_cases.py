"""Round restarts (user 2026-12-18: "restarts in OD completely close the game"): scenes/reboot."""
import re
import time


def _wait(pred, secs):
    end = time.time() + secs
    while time.time() < end:
        if pred():
            return True
        time.sleep(0.2)
    return pred()


def run_reboot(case, golden, odh, Probe, ProbeError, server_log, state):
    """world.Reboot(0), then world.Reboot(1): the server process the harness started stays (its host starts the
    world again on the same port), the same client joins again by itself with the same key, the world is new
    (a var set before is at its initial value), the skin window made by winclone() before is gone, and the reboot
    reason reaches /world/Reboot(). Before: world.Reboot() ended the server process and the client sat in its main
    menu."""
    p = Probe("odprobe", timeout=15)
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    log = server_log()
    fails = []
    try:
        p.wait_ready()
        st = state()
        server_pid, client_pid = st.get("scene_od_server"), st.get("scene_od_client")
        start = log.stat().st_size

        def text():
            return log.read_bytes()[start:].decode("utf-8", "replace")

        p.command("setvar 42")
        p.command("openwin")
        if not _wait(lambda: "REBOOT window opened" in text() and "REBOOT counter set 42" in text(), 5):
            return [f"{case}: setvar/openwin did not run"]
        shown = p.winget("rebootwin", "is-visible")
        _wait(lambda: any(x.get("name") == "rebootpop" for x in p.popups()), 5)
        popups_before = [x.get("name") for x in p.popups()]
        for n, reason in enumerate((0, 1), 1):
            connects = p.send("status").get("connects", 0)
            mark = log.stat().st_size if log.exists() else 0
            p.command(f"reboot {reason}")
            back = _wait(lambda: p.send("status").get("connects", 0) > connects and
                         p.send("status").get("runlevel") == "InGame", 30)
            after = log.read_bytes()[mark:].decode("utf-8", "replace") if log.exists() else ""
            print(f"  {case}: reboot {n} (reason {reason}): back {back}, server {server_pid} alive "
                  f"{odh_alive(odh, server_pid)}, client alive {odh_alive(odh, client_pid)}")
            if not back:
                fails.append(f"{case}: reboot {n}: the client is not back in the world in 30 s")
                break
            if f"REBOOT world reboot reason={reason}" not in after:
                fails.append(f"{case}: reboot {n}: /world/Reboot() did not get reason {reason}")
            if not re.search(r"REBOOT login \S+ counter=7", after):
                fails.append(f"{case}: reboot {n}: no new login with counter 7 (a new world) in the log")
            if not odh_alive(odh, server_pid):
                fails.append(f"{case}: reboot {n}: the server process the harness started ended")
            if not odh_alive(odh, client_pid):
                fails.append(f"{case}: reboot {n}: the client process ended")
        if not fails:
            gone = p.winget("rebootwin", "is-visible")
            popups_after = [x.get("name") for x in p.popups()]
            print(f"  {case}: rebootwin is-visible before {shown!r}, after {gone!r}; browse() popups before "
                  f"{popups_before}, after {popups_after}")
            if "rebootpop" not in popups_before:
                fails.append(f"{case}: the browse() popup was not open before the reboot")
            if "rebootpop" in popups_after:
                fails.append(f"{case}: the old world's browse() popup is still open after the reboot")
            # Nothing of the reconnect screen or of a disconnect text is left over the game
            ui = [l.split(" vis=")[0].strip() for l in p.send("ui")["tree"]
                  if "Window" in l.split(" vis=")[0] and "vis=True" in l]
            extra = [w for w in ui if w not in ("WindowRoot MainWindowRoot", "BoxContainer MainWindow",
                                                "LayoutContainer WindowRoot")]
            msg = p.send("status").get("menu_message")
            if extra or msg:
                fails.append(f"{case}: after the rejoin, windows {extra} and menu text {msg!r} are left over the game")
            if shown != "true":
                fails.append(f"{case}: the cloned window was not shown before the reboot ({shown!r})")
            if gone == "true":
                fails.append(f"{case}: the old world's cloned window is still shown after the reboot")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_rebootstop(case, golden, odh, Probe, ProbeError, server_log, state):
    """shutdown(): a real stop. The server process ends and the client does not try to join again (no reconnect
    loop): it stays in its main menu for 8 s with no new connect."""
    p = Probe("odprobe", timeout=15)
    odh("scene", "reboot", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        st = state()
        server_pid, client_pid = st.get("scene_od_server"), st.get("scene_od_client")
        connects = p.send("status").get("connects", 0)
        p.command("stop")
        ended = _wait(lambda: not odh_alive(odh, server_pid), 15)
        time.sleep(8)
        s = p.send("status")
        print(f"  {case}: server ended {ended}, client alive {odh_alive(odh, client_pid)}, runlevel {s.get('runlevel')}, "
              f"connects {s.get('connects')} (was {connects})")
        if not ended:
            fails.append(f"{case}: the server process did not end after shutdown()")
        if s.get("connects", 0) != connects or s.get("runlevel") not in ("Initialize",):
            fails.append(f"{case}: the client tried to join again after shutdown() (runlevel {s.get('runlevel')})")
        if not odh_alive(odh, client_pid):
            fails.append(f"{case}: the client closed")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def odh_alive(_odh, pid):
    import odh as odh_module  # the harness module (its process checks), not the case's odh() runner
    return bool(pid) and odh_module.alive(pid)
