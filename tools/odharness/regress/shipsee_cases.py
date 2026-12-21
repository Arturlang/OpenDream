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


CRATE = (0xFF, 0x80, 0x00)
SEAT = (0xA0, 0x60, 0x20)


def film(p, frames=60):
    """Per kept frame of a dump: centres of the crate, its green maptext, the seat and the magenta image text over it
    (None when not drawn)"""
    from PIL import Image
    p.framedump(frames, frames)
    out = []
    for f in sorted((p.dir / "framedump").glob("*.png"), key=lambda f: int(f.stem.split("_")[0])):
        im = Image.open(f).convert("RGB")
        px = im.load()
        w, h = im.size
        acc = {"crate": [0, 0, 0], "green": [0, 0, 0], "seat": [0, 0, 0], "magenta": [0, 0, 0]}
        for y in range(0, h):
            for x in range(0, w):
                c = px[x, y]
                # Glyphs are smoothed: bright green (not the beacons' darker green), bright magenta
                if c == CRATE:
                    a = acc["crate"]
                elif c == SEAT:
                    a = acc["seat"]
                elif c[1] >= 0xE0 and c[0] <= 0x50 and c[2] <= 0x50:
                    a = acc["green"]
                elif c[0] >= 0xE0 and c[2] >= 0xE0 and c[1] <= 0x50:
                    a = acc["magenta"]
                else:
                    continue
                a[0] += 1
                a[1] += x
                a[2] += y
        out.append({n: (a[1] / a[0], a[2] / a[0]) if a[0] >= 8 else None for n, a in acc.items()})
    return out


def label_film(case, label, p, fails):
    rows = film(p)
    for owner, text in (("crate", "green"), ("seat", "magenta")):
        both = [r for r in rows if r[owner] is not None]
        missing = sum(1 for r in both if r[text] is None)
        offs = [(r[text][0] - r[owner][0], r[text][1] - r[owner][1]) for r in both if r[text] is not None]
        spread = 0.0
        if offs:
            spread = max(max(o[0] for o in offs) - min(o[0] for o in offs),
                         max(o[1] for o in offs) - min(o[1] for o in offs))
        print(f"  {case}: {label}: {len(rows)} frames, {owner} in {len(both)}, its {text} text missing in {missing}, "
              f"offset spread {spread:.1f} px")
        # A dump keeps only frames that changed: on board a straight move can leave one frame
        if len(both) < len(rows) or not rows:
            fails.append(f"{case}: {label}: the {owner} is drawn in only {len(both)} of {len(rows)} frames")
        elif missing or spread > 2:
            fails.append(f"{case}: {label}: the {owner}'s {text} text is missing in {missing} of {len(both)} frames and "
                         f"moves {spread:.1f} px against it")


def run_shuttlelabel(case, golden, odh, Probe, ProbeError):
    """scenes/shuttlefar: green maptext on the ship's crate stays drawn and on its crate in every frame while the ship
    moves and turns, seen from the station and from on board"""
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlefar", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.command("label 1")
        # Seen first where it was built (the client has its objs then), as /tg/'s shuttles docked at round start
        check(case, p, "flying where built", "147 152 1", fails)
        for where, put in (("from the station", "27 22 1"), ("on board", None)):
            for motion in ("0.6 0 0", "0 0 8"):
                p.command("pose 33 22 0")
                p.command(f"put {put or ship_turf(p, 32, 22)}")
                log_line(p, "where", "where")
                p.command(f"vel {motion}")
                time.sleep(0.3)  # The velocity reaches the client (a tick)
                label_film(case, f"{where}, ship moving {motion}", p, fails)
                p.command("vel 0 0 0")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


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
