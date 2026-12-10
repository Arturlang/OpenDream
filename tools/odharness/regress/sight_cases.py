"""Client case shuttlesight (scenes/shuttlesight, SHUTTLE-7): sight across a flying ship's hull in world space.

The client's drawn targets (probe screen sprites by name) and the server's view() of the player (world.log "seen")
must be the same set, and match the expected set where the scene's walls decide it. No real input.
"""
import time

from shuttle_cases import fly_log, wait_log

TARGETS = ("aboard", "behind", "front", "gap")


def server_seen(p):
    mark = len(fly_log(0))
    p.command("seen")
    got = wait_log("seen", mark, 5)
    if not got:
        return None
    out = {}
    for part in got:
        k, _, v = part.partition("=")
        out[k] = set() if v == "-" else set(v.split(","))
    return out


def client_seen(p):
    names = {s.get("name") for s in p.screen()["sprites"]}
    return {t for t in TARGETS if t in names}


def check(p, case, label, want_seen=(), want_hidden=(), timeout=3.0):
    """Waits until the client and server agree and match; gives the fails of the last look"""
    end = time.time() + timeout
    while True:
        fails = []
        srv = server_seen(p)
        cli = client_seen(p)
        if srv is None:
            fails.append(f"{case}: {label}: no answer from the server")
        else:
            for k in ("view", "hearers", "in"):
                if srv[k] != cli:
                    fails.append(f"{case}: {label}: server {k}() {sorted(srv[k])}, client draws {sorted(cli)}")
            if srv["oview"] != srv["view"]:
                fails.append(f"{case}: {label}: oview() {sorted(srv['oview'])} is not view() {sorted(srv['view'])}")
        for t in want_seen:
            if t not in cli:
                fails.append(f"{case}: {label}: client does not draw {t}")
            if srv and t not in srv["view"]:
                fails.append(f"{case}: {label}: {t} not in view() on the server")
        for t in want_hidden:
            if t in cli:
                fails.append(f"{case}: {label}: client draws {t} (behind a wall)")
            if srv and t in srv["view"]:
                fails.append(f"{case}: {label}: {t} in view() on the server (behind a wall)")
        if not fails or time.time() > end:
            print(f"  {case}: {label}: client {sorted(cli)}, server {srv}")
            return fails
        time.sleep(0.2)


def run_shuttlesight(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlesight", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        # On board at host 17,20, looking out of the hole: the station wall at x 13 hides "behind"
        p.command("pose 19 20 0")
        p.command("put 21 20 2")
        fails += check(p, case, "on board, 0 degrees", ("front", "aboard"), ("behind", "gap"))
        srv = server_seen(p)
        if srv and srv["range"] != set(TARGETS):
            fails.append(f"{case}: on board: range() {sorted(srv['range'])}, want all {sorted(TARGETS)}")
        # Turned: the station wall still hides "behind"
        p.command("pose 19 20 10")
        fails += check(p, case, "on board, 10 degrees", (), ("behind",))
        # From the station: the hull hides the inside; the hole shows it
        p.command("pose 19 20 0")
        p.command("put 15 24 1")
        fails += check(p, case, "station 15,24, 0 degrees", ("front",), ("aboard",))
        p.command("put 14 20 1")
        fails += check(p, case, "station 14,20 at the hole, 0 degrees", ("front", "aboard"), ("behind",))
        p.command("pose 21 20 30")
        p.command("put 15 24 1")
        fails += check(p, case, "station 15,24, 30 degrees", ("front",), ())
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
