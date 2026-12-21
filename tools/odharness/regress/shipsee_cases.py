"""Client case shuttlesee (scenes/shuttlefar: the shuttledock scene with the ship built far from the map's origin, as
/tg/ shuttles are): the client draws the ship's objs that the server's view() has, for a viewer near the ship who is
not on board, and for one who comes on board by a jump (loc set, as a teleport does) instead of a walk. The ship's
crate, seat and arrow are objs on its turfs; the probe's screen() lists what the client draws."""
import time

from shuttle_cases import fly_log, wait_log

SHIP_THINGS = ("crate", "seat", "arrow")


def drawn(p):
    """The ship objs and the player ("mob") the client draws"""
    return {s.get("icon_state") for s in p.screen().get("sprites", []) if not s.get("screen")} & set(SHIP_THINGS + ("mob",))


def log_line(p, verb, prefix, timeout=5):
    mark = len(fly_log(0))
    p.command(verb)
    return wait_log(prefix, mark, timeout)


def check(case, p, label, put, fails):
    """Put the player there; the client must come to draw exactly the ship objs the server's view() has"""
    p.command(f"put {put}")
    w = log_line(p, "where", "where")
    seen = (set(log_line(p, "seen", "seen") or []) - {"."}) | {"mob"}
    end = time.time() + 3
    got = set()
    while time.time() < end:
        got = drawn(p)
        if got >= seen:
            break
        time.sleep(0.1)
    print(f"  {case}: {label}: player at {w[:3] if w else None}, server view {sorted(seen)}, drawn {sorted(got)}")
    if not got >= seen:
        every = sorted({s.get("icon_state") for s in p.screen().get("sprites", []) if not s.get("screen")})
        print(f"  {case}: {label}: all drawn icon states {every}")
        fails.append(f"{case}: {label}: drawn {sorted(got)}, the server's view() has {sorted(seen)}")
    return seen - {"mob"}


def ship_turf(p, x, y):
    got = log_line(p, f"shipat {x} {y}", "shipat")
    return got[0].replace(",", " ") if got else None


def run_shuttlesee(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlefar", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    seen_any = 0
    try:
        p.wait_ready()
        p.command("held 1")
        # Flying at rest where it was built (x 150-156, y 150-154): viewers on the host by its west door
        for x in (147, 145):
            seen_any += len(check(case, p, f"flying where built, viewer at {x},152", f"{x} 152 1", fails))
        # Flying near the station (x 30-36): viewers on the host by its west door, then a jump on board
        p.command("pose 33 22 0")
        for x in (27, 24):
            seen_any += len(check(case, p, f"flying near the station, viewer at {x},22", f"{x} 22 1", fails))
        p.command("put 12 22 1")
        seen_any += len(check(case, p, "flying, jump on board", ship_turf(p, 32, 22), fails))
        # Held at the dock at 0 degrees (x 16-22): viewers in the station, then a jump on board
        p.command("put 12 22 1")
        p.command("dockpose 0")
        p.command("forcedock 0")
        for x in (14, 12):
            seen_any += len(check(case, p, f"held, viewer at {x},22", f"{x} 22 1", fails))
        p.command("put 4 17 1")
        seen_any += len(check(case, p, "held, jump on board", ship_turf(p, 18, 22), fails))
        p.command("put 12 22 1")
        p.command("undock")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    if seen_any < 6:
        fails.append(f"{case}: the server's view() had only {seen_any} ship objs in all: too few to check")
    return fails
