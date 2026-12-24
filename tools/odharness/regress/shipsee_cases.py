"""Client case shuttlesee (scenes/shuttlefar: the shuttledock scene with the ship built far from the map's origin, as
/tg/ shuttles are): the client draws the ship's objs that the server's view() has, for a viewer near the ship who is
not on board, and for one who comes on board by a jump (loc set, as a teleport does) instead of a walk. The ship's
crate, seat and arrow are objs on its turfs; the probe's screen() lists what the client draws."""
import math
import time
from pathlib import Path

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


def in_ship_frame(row, owner, text):
    """The text's offset from its owner, turned back by the ship's angle in that frame (its crate to seat line)"""
    (cx, cy), (sx, sy) = row["crate"], row["seat"]
    line = math.hypot(sx - cx, sy - cy)
    c, s = (sx - cx) / line, (sy - cy) / line
    x, y = row[text][0] - row[owner][0], row[text][1] - row[owner][1]
    return (x * c + y * s, y * c - x * s)


def label_film(case, label, p, fails):
    """The labels are drawn on their owners in every frame. A label's place turns with the ship, so its offset is
    compared in the ship's own frame: on the screen it moves more the longer the film takes"""
    rows = film(p)
    for owner, text in (("crate", "green"), ("seat", "magenta")):
        both = [r for r in rows if r[owner] is not None]
        missing = sum(1 for r in both if r[text] is None)
        offs = [in_ship_frame(r, owner, text) for r in rows if r["crate"] and r["seat"] and r[text]]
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


def is_cyan(c):
    return c == (0x00, 0xFF, 0xFF)


def is_blue_text(c):
    return c[2] >= 0xE0 and c[0] <= 0x50 and c[1] <= 0x50


def film_marks(p, command=None, frames=60):
    """Per kept frame: centres of the cyan bystander and the blue text over it (None when not drawn)"""
    from PIL import Image
    p.framedump(frames, frames, command)
    out = []
    for f in sorted((p.dir / "framedump").glob("*.png"), key=lambda f: int(f.stem.split("_")[0])):
        im = Image.open(f).convert("RGB")
        px = im.load()
        w, h = im.size
        acc = {"mob": [0, 0, 0], "text": [0, 0, 0]}
        for y in range(h - 32):  # Not the status text at the bottom
            for x in range(w):
                c = px[x, y]
                if is_cyan(c):
                    a = acc["mob"]
                elif is_blue_text(c):
                    a = acc["text"]
                else:
                    continue
                a[0] += 1
                a[1] += x
                a[2] += y
        out.append({n: (a[1] / a[0], a[2] / a[0], a[0]) if a[0] >= 8 else None for n, a in acc.items()})
    return out


def seam_film(case, label, p, fails, ref, command=None):
    """The bystander and its chat text are drawn whole (ref: their pixel counts away from any ship) in every kept
    frame, the text steady over it"""
    rows = film_marks(p, command)
    mob = [r for r in rows if r["mob"] is not None]
    no_text = sum(1 for r in mob if r["text"] is None)
    sizes = [r["mob"][2] for r in mob]
    texts = [r["text"][2] for r in mob if r["text"] is not None]
    offs = [(r["text"][0] - r["mob"][0], r["text"][1] - r["mob"][1]) for r in mob if r["text"] is not None]
    spread = 0.0
    if offs:
        spread = max(max(o[0] for o in offs) - min(o[0] for o in offs), max(o[1] for o in offs) - min(o[1] for o in offs))
    size_txt = f"{min(sizes)}-{max(sizes)}" if sizes else "-"
    text_txt = f"{min(texts)}-{max(texts)}" if texts else "-"
    print(f"  {case}: {label}: {len(rows)} frames, bystander in {len(mob)} (px {size_txt} of {ref[0]}), text missing in "
          f"{no_text} (px {text_txt} of {ref[1]}), text offset spread {spread:.1f} px")
    if spread > 2:
        print(f"  {case}: {label}: text offsets " + " ".join(f"{o[0]:.0f},{o[1]:.0f}" for o in offs))
    if not rows or len(mob) < len(rows):
        fails.append(f"{case}: {label}: the bystander is drawn in {len(mob)} of {len(rows)} frames")
    elif no_text or spread > 2:
        fails.append(f"{case}: {label}: its chat text is missing in {no_text} of {len(mob)} frames, moves {spread:.1f} px")
    elif min(sizes) < 0.9 * ref[0] or min(texts) < 0.9 * ref[1]:
        fails.append(f"{case}: {label}: cut: bystander {size_txt} px of {ref[0]}, text {text_txt} px of {ref[1]}")


def seam_ref(p):
    """Pixel counts of the bystander and its text in the open, away from the ship"""
    rows = film_marks(p, frames=3)
    r = rows[-1] if rows else None
    if not r or not r["mob"] or not r["text"]:
        return None
    return (r["mob"][2], r["text"][2])


def run_shuttleseam(case, golden, odh, Probe, ProbeError):
    """scenes/shuttlefar, the seam of a ship far from where it was built and the host: a cyan bystander with blue chat
    maptext (a client image over it) half over the seam on the ship's door tile, seen from the host; the same on the
    host beside the door, seen from on board; and a player who walks across the seam while the ship drifts. In every
    frame the bystander is drawn whole and its text over it."""
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlefar", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        check(case, p, "flying where built", "147 152 1", fails)
        door = ship_turf(p, 150, 152)  # The ship's west door, while the ship is still where it was built
        # The reference: bystander and text in the open on the host, the player beside
        p.command("pose 33 22 0")
        p.command("put 20 26 1")
        p.command("bystander 22 26 1 0 0")
        log_line(p, "where", "where")
        ref = seam_ref(p)
        print(f"  {case}: in the open: bystander and text px {ref}")
        if not ref:
            return fails + [f"{case}: the bystander or its text is not drawn in the open"]
        for motion in ("0.3 0 0", "0 0 4"):
            p.command("pose 33 22 0")
            p.command("put 26 22 1")
            p.command(f"bystander {door} -16 0")
            log_line(p, "where", "where")
            p.command(f"vel {motion}")
            time.sleep(0.3)  # The velocity reaches the client (a tick)
            seam_film(case, f"bystander half over the seam on the ship's door, viewer on the host, ship {motion}", p,
                      fails, ref)
            p.command("vel 0 0 0")
        for motion in ("0.3 0 0", "0 0 4"):
            p.command("pose 33 22 0")
            p.command(f"put {ship_turf(p, 32, 22)}")
            p.command("bystander 29 22 1 16 0")
            log_line(p, "where", "where")
            p.command(f"vel {motion}")
            time.sleep(0.3)
            seam_film(case, f"bystander half over the seam on the host by the door, viewer on board, ship {motion}", p,
                      fails, ref)
            p.command("vel 0 0 0")
        # A speaker on the host just south of the hull: its text above it is over the hull
        p.command("pose 33 22 0")
        p.command("put 27 18 1")
        p.command("bystander 32 19 1 0 0")
        log_line(p, "where", "where")
        p.command("vel 0.3 0 0")
        time.sleep(0.3)
        seam_film(case, "speaker on the host south of the hull, its text over the hull, viewer on the host", p, fails, ref)
        p.command("vel 0 0 0")
        # Same speaker moved up 16 pixels, so that it's halfway over the hull's south wall
        p.command("pose 33 22 0")
        p.command("bystander 32 19 1 0 16")
        log_line(p, "where", "where")
        time.sleep(0.3)
        seam_film(case, "speaker shifted 16 px up over the hull's wall, ship at rest, viewer on the host", p, fails, ref)
        # The player walks from the host in through the door while the ship drifts; the bystander stands on board
        # out of the player's way (row 21, east of the door row's end)
        p.command("pose 33 22 0")
        p.command(f"bystander {ship_turf(p, 34, 21)} 0 0")
        p.command("put 27 22 1")
        log_line(p, "where", "where")
        p.command("vel 0.2 0 0")
        time.sleep(0.3)
        seam_film(case, "player walks in across the seam while the ship drifts", p, fails, ref, command="hold 4 6")
        p.command("vel 0 0 0")
        w = log_line(p, "where", "where")
        print(f"  {case}: after the walk the player is at {w[:3] if w else None}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def every_drawn(p):
    return {s.get("icon_state") for s in p.screen().get("sprites", []) if not s.get("screen")}


def wait_drawn(p, want, timeout=3.0):
    end = time.time() + timeout
    got = set()
    while time.time() < end:
        got = every_drawn(p)
        if got >= set(want):
            break
        time.sleep(0.1)
    return got


def crate_tiles(p, want, timeout=3.0):
    """The crate's drawn place in tiles from the player (x east, y north), waited for until it is want"""
    end = time.time() + timeout
    tiles = None
    while time.time() < end and tiles != want:  # The ship's move reaches the client in a tick or two
        sprites = [s for s in p.screen().get("sprites", []) if not s.get("screen")]
        mob = next((s for s in sprites if s.get("icon_state") == "mob"), None)
        crate = next((s for s in sprites if s.get("icon_state") == "crate"), None)
        if mob and crate:
            # Probe y counts from the top
            tiles = (round((crate["x"] - mob["x"]) / mob["w"]), round((mob["y"] - crate["y"]) / mob["h"]))
        time.sleep(0.1)
    return tiles


def run_shuttlez(case, golden, odh, Probe, ProbeError):
    """scenes/shuttlez: a deck above the dock with a hole of open space (vis_contents of the turf below, as /tg/'s
    multi-z). From the deck, through the hole: the station below is drawn (the hole works), and the ship below, held
    at the dock or flying under the hole, with its floor and crate."""
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlez", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.command("held 1")
        check(case, p, "flying where built", "147 152 1", fails)
        # The crate's place below in tiles from the viewer at 10,22: held, ship x 16-22 (crate 17,21); flying with the
        # pivot (the box's centre, 153.5,152.5 from the tiles' corners) at 20.5,22.5: on whole tiles (crate 18,21)
        steps = (("held at the dock", "dockpose 0", "forcedock 0", (7, -1)),
                 ("flying under the hole", "undock", "pose 20 22 0", (8, -1)))
        for label, first, second, crate_at in steps:
            p.command("put 10 22 1")
            p.command(first)
            p.command(second)
            check(case, p, f"{label}, viewer on the station level", "12 22 1", fails)
            near = crate_tiles(p, (crate_at[0] - 2, crate_at[1]))
            print(f"  {case}: {label}: from the station level at 12,22 the crate is drawn {near} tiles away, want "
                  f"{(crate_at[0] - 2, crate_at[1])}")
            if near != (crate_at[0] - 2, crate_at[1]):
                fails.append(f"{case}: {label}: from the station level the crate is drawn {near} tiles away")
            p.command("put 10 22 2")
            log_line(p, "where", "where")
            got = wait_drawn(p, ("stationdoor", "floor", "crate"))
            print(f"  {case}: {label}, viewer on the deck above at 10,22: drawn {sorted(got)}")
            if "stationdoor" not in got:
                fails.append(f"{case}: {label}: the station below is not drawn through the hole: {sorted(got)}")
            elif not {"floor", "crate"} <= got:
                fails.append(f"{case}: {label}: the ship below is not drawn through the hole ({sorted(got)})")
            else:
                tiles = crate_tiles(p, crate_at)
                print(f"  {case}: {label}: the crate below drawn {tiles} tiles from the viewer, want {crate_at}")
                if tiles != crate_at:
                    fails.append(f"{case}: {label}: the crate below is drawn {tiles} tiles from the viewer, want {crate_at}")
                    p.framedump(2, 2)
                    shots = sorted((p.dir / "framedump").glob("*.png"))
                    if shots:
                        out = Path(__file__).resolve().parent.parent / "out" / "shuttlez"
                        out.mkdir(parents=True, exist_ok=True)
                        (out / f"{label.replace(' ', '_')}.png").write_bytes(shots[-1].read_bytes())
        # The ship moves while the viewer is on the deck above: the crate below follows (crate 19,21)
        p.command("pose 21 22 0")
        tiles = crate_tiles(p, (9, -1))
        print(f"  {case}: moved while the viewer is above: the crate below drawn {tiles} tiles away, want (9, -1)")
        if tiles != (9, -1):
            fails.append(f"{case}: moved while the viewer is above: the crate below is drawn {tiles} tiles away")
        p.command("put 12 22 1")
        tiles = crate_tiles(p, (7, -1))
        print(f"  {case}: back on the station level at 12,22: the crate drawn {tiles} tiles away, want (7, -1)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_shuttlez2(case, golden, odh, Probe, ProbeError):
    """scenes/shuttlez2: the ship flies on the deck above, over and beside its hole of open space. From on board the
    station below is drawn through the hole beside the hull (its door at 15,22); and a viewer on the same deck, west of
    the hole, gets drawn the ship objs the server's view() has, the ship partly over the hole."""
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlez2", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        # Ship x 23-29 (pivot 153,152 at 26,22): its west part over the hole's east end
        p.command("pose 26 22 0")
        p.command(f"put {ship_turf(p, 24, 22)}")
        w = log_line(p, "where", "where")
        got = wait_drawn(p, ("stationdoor", "crate"))
        print(f"  {case}: on board at {w[:3] if w else None}: drawn {sorted(got)}")
        if "stationdoor" not in got:
            fails.append(f"{case}: from on board, the station below is not drawn through the hole: {sorted(got)}")
        # West of the ship's door (23,22), standing on the hole (the scene has no falling)
        seen = check(case, p, "on the hole west of the ship", "19 22 2", fails)
        # From the level below, /tg/'s "look up": the eye on the turf above (the hole), the ship there
        p.command("put 19 22 1")
        log_line(p, "lookup 1", "lookup")
        want = set(log_line(p, "seen", "seen") or []) - {"."}
        got = wait_drawn(p, want) & set(SHIP_THINGS)
        print(f"  {case}: looking up from 19,22,1: server view {sorted(want)}, drawn {sorted(got)}")
        if not got >= want or not want:
            fails.append(f"{case}: looking up from below: drawn {sorted(got)}, the server's view() has {sorted(want)}")
        log_line(p, "lookup 0", "lookup")
        if not seen:
            fails.append(f"{case}: from the hole west of the ship the server's view() has no ship obj: too few to check")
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
