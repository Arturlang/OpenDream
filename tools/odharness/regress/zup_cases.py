"""Client case zup (scenes/zup): a level change up and down keeps the client's entities.
Two linked levels (the upper shows the lower through a hole, the light reaches across), so the server sends both
all the time and a level change brings nothing new. /tg/ animates its plane masters at each z change and then
sends them a sprite state with the same look id: the client threw on the animated look (it has no id), asked the
server for a full state and made every entity again, under the enter budget: the level was seen to fill in.
The case goes up and down twice and wants at each change, by counters: no full state asked, no
entity made or deleted but the server's view point, no level grid sent again, and few light scans and builds."""
import time
from pathlib import Path

OUT = Path(__file__).resolve().parent.parent / "out"
MAX_NEW = 4           # the server makes a new view point on the level left
MAX_LIGHT_SCANS = 4   # 0 or 1 here; a full state made 9 builds
MAX_LIGHT_BUILDS = 4
ASKED = "Requesting full server state"


def _settle(p, quiet=0.6, limit=8.0):
    """Waits until no state brought an entity in or out for `quiet` s"""
    end = time.time() + limit
    last, since = None, time.time()
    while time.time() < end:
        t = p.send("states")["totals"]
        key = (t["created"], t["entered"], t["deleted"], t["detached"])
        if key != last:
            last, since = key, time.time()
        elif time.time() - since >= quiet:
            return True
        time.sleep(0.1)
    return False


def _go(p, server_log, z):
    def text():
        return server_log().read_text("utf-8", "replace")

    mark = len(text())
    p.command(f"zgo {z}")
    end = time.time() + 5
    while time.time() < end and f"ZUP at {z}" not in text()[mark:]:
        time.sleep(0.05)
    time.sleep(1.2)  # the animation (1 s) ends; a full state would be asked and applied by now
    _settle(p)


def _log(log, log_from):
    if not log.exists():
        return ""
    with open(log, "rb") as f:
        f.seek(log_from if log.stat().st_size >= log_from else 0)  # a new client: a new log
        return f.read().decode("utf-8", "replace")


def run_zup(case, golden, odh, Probe, ProbeError, server_log):
    p = Probe("odprobe", timeout=15)
    log = OUT / "scene_od_client.log"
    log_from = log.stat().st_size if log.exists() else 0  # a reused client's log holds the scenes before
    odh("scene", case, 640, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_look", "1")
        p.send("states", "on")
        _settle(p)
        asked0 = _log(log, log_from).count(ASKED)
        for z, name in ((2, "up"), (1, "down"), (2, "up again"), (1, "down again")):
            a, s0 = p.send("states")["totals"], p.send("status")
            _go(p, server_log, z)
            b, s1 = p.send("states")["totals"], p.send("status")
            d = {k: b[k] - a[k] for k in ("created", "entered", "deleted", "detached", "tile_chunks")}
            scans = s1.get("light_scans", 0) - s0.get("light_scans", 0)
            builds = s1.get("light_builds", 0) - s0.get("light_builds", 0)
            asked = _log(log, log_from).count(ASKED)
            print(f"  {case}: {name}: {d}, light scans {scans}, builds {builds}, full states asked {asked - asked0}")
            asked0 = asked
            if d["created"] > MAX_NEW or d["deleted"] > MAX_NEW:
                fails.append(f"{case}: {name}: {d['created']} entities made and {d['deleted']} deleted at the level "
                             f"change (want at most {MAX_NEW}: both levels are held)")
            if d["tile_chunks"]:
                fails.append(f"{case}: {name}: {d['tile_chunks']} grid chunks sent again (want 0)")
            if scans > MAX_LIGHT_SCANS or builds > MAX_LIGHT_BUILDS:
                fails.append(f"{case}: {name}: {scans} light scans and {builds} builds (want at most "
                             f"{MAX_LIGHT_SCANS} / {MAX_LIGHT_BUILDS})")
        text = _log(log, log_from)
        asked = text.count(ASKED)
        errors = text.count("Caught exception while applying entity state")
        print(f"  {case}: full states asked {asked}, entity state errors {errors}")
        if asked or errors:
            fails.append(f"{case}: the client asked for {asked} full states after {errors} entity state errors "
                         f"(want 0)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails
