"""Client case shuttlewalk (scenes/shuttlewalk, SHUTTLE-4): walk off and on a flying ship, bump by the hull, attach.

The ship's pivot is ship turf 23,20; place(x, y, a) puts it at host x, y. Its hole is ship 20,20, its airlock 26,20.
Checked from frame dumps (window pixels), the server's world.log and probe commands. No real input.
"""
import math, os, time
from pathlib import Path

from PIL import Image

from shuttle_cases import fly_log, wait_log, dist

COLOURS = {"space": (0x10, 0x18, 0x28), "stationfloor": (0x60, 0x60, 0x60), "stationwall": (0x40, 0x40, 0x40),
           "floor": (0x30, 0x50, 0xC0), "wall": (0x80, 0x88, 0x90), "airlock": (0x30, 0xB0, 0x60),
           "nose": (0xF0, 0xE0, 0x00), "mob": (0xFF, 0xFF, 0xFF), "bystander": (0xFF, 0x00, 0xFF)}
OUT = Path(__file__).resolve().parent.parent / "out" / "shuttlewalk"
PIVOT = (23, 20)


class WalkShot:
    """Pixel counts and centres of the scene's colours in one frame"""
    def __init__(self, path):
        im = Image.open(path).convert("RGB")
        self.path = Path(path)
        self.size = im.size
        px = im.load()
        want = {c: n for n, c in COLOURS.items()}
        acc = {}
        w, h = im.size
        for y in range(0, h, 2):
            for x in range(0, w, 2):
                n = want.get(px[x, y])
                if n is None:
                    continue
                a = acc.setdefault(n, [0, 0, 0])
                a[0] += 1; a[1] += x; a[2] += y
        self.count = {n: a[0] for n, a in acc.items()}
        self.centre = {n: (a[1] / a[0], a[2] / a[0]) for n, a in acc.items() if a[0] >= 5}


def shot(p, frames=3):
    p.framedump(frames, frames)
    files = sorted((p.dir / "framedump").glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
    return WalkShot(files[-1]) if files else None


def keep(s, name):
    if s is not None:
        OUT.mkdir(parents=True, exist_ok=True)
        (OUT / f"{name}.png").write_bytes(s.path.read_bytes())


def where(p):
    mark = len(fly_log(0))
    p.command("where")
    got = wait_log("where", mark, 5)
    return [float(x) for x in got] if got else None


def go(p, d):
    mark = len(fly_log(0))
    p.command(f"go {d}")
    got = wait_log("go", mark, 5)
    return [float(x) for x in got] if got else None


def events(after):
    return [ln.split("world.log: ev ", 1)[1] for ln in fly_log(after) if "world.log: ev " in ln]


def check_ship_seen(case, label, p, timeout=3.0):
    """The ship's floor and walls are drawn (the player stands off the ship, near it)"""
    end = time.time() + timeout
    s = None
    while time.time() < end:
        s = shot(p)
        if s and s.count.get("floor", 0) > 50 and s.count.get("wall", 0) > 50:
            return []
        time.sleep(0.1)
    keep(s, label)
    got = {} if s is None else {n: s.count.get(n, 0) for n in ("floor", "wall", "stationfloor", "mob")}
    return [f"{case}: {label}: the ship is not drawn (sampled px {got}; {OUT})"]


def check_player_seen(case, label, p, timeout=3.0):
    end = time.time() + timeout
    s = None
    while time.time() < end:
        s = shot(p)
        if s and s.count.get("mob", 0) > 50:
            return []
        time.sleep(0.1)
    keep(s, label)
    return [f"{case}: {label}: the player is not drawn ({OUT})"]


def walk(p, case, label, dirs, want, fails):
    """Steps; the player must end at want (x, y, z). Gives the events of the steps."""
    mark = len(fly_log(0))
    for d in dirs:
        go(p, d)
    w = where(p)
    got = tuple(int(v) for v in w[:3]) if w else None
    print(f"  {case}: {label}: player at {got}")
    if got != want:
        fails.append(f"{case}: {label}: player at {got}, want {want}")
    return events(mark)


def has_seq(evs, seq):
    """seq is in evs in this order (other events may come between)"""
    i = 0
    for e in evs:
        if i < len(seq) and e.startswith(seq[i]):
            i += 1
    return i == len(seq)


def film_jumps(p, command, frames=12):
    """Most pixels the nose (yellow) moves on screen from one kept frame to the next, while command runs"""
    p.framedump(frames, frames, command)
    files = sorted((p.dir / "framedump").glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
    at = [WalkShot(f).centre.get("nose") for f in files]
    at = [a for a in at if a]
    jumps = [dist(at[i - 1], at[i]) for i in range(1, len(at))]
    return (max(jumps) if jumps else None), len(at)


def hold(p, d, n):
    """A key held n ticks (scene verb hold: a step each tick). Gives [(x, y, z, dir)]."""
    mark = len(fly_log(0))
    p.command(f"hold {d} {n}")
    got = wait_log("hold", mark, 5 + n * 0.1)
    return [tuple(int(v) for v in s.replace(":", ",").split(",")) for s in got] if got else []


# SHUTTLE-12: a key held through the hole keeps its world direction. Ship turned a; the hole (ship 20,20) faces out
# along the ship's west. From 3 tiles out the key that goes in, 6 steps: 3 tiles inside at ship 23,20 facing the
# ship's east. Then the ship's west key from there, 6 steps: 3 tiles out on the station level, facing that way.
HOLD_POSES = ((180, (36, 30), 8, 8, 4), (90, (30, 24), 1, 8, 2), (270, (30, 36), 2, 8, 1))


def check_hold(p, case, fails):
    for a, out, key_in, key_out, out_dir in HOLD_POSES:
        p.command(f"pose 30 30 {a}")
        p.command(f"put {out[0]} {out[1]} 1")
        path = hold(p, key_in, 6)
        zs = [s[2] for s in path]
        print(f"  {case}: hold in at {a} deg: {path}")
        if not path or path[-1] != (23, 20, 2, 4) or 2 not in zs or 1 in zs[zs.index(2):]:
            fails.append(f"{case}: key held into the hole at {a} deg: path {path}, want straight in to 23,20,2 facing 4")
        p.command("put 23 20 2")
        path = hold(p, key_out, 6)
        zs = [s[2] for s in path]
        print(f"  {case}: hold out at {a} deg: {path}")
        if not path or path[-1] != (out[0], out[1], 1, out_dir) or 1 not in zs or 2 in zs[zs.index(1):]:
            fails.append(f"{case}: key held out of the hole at {a} deg: path {path}, want straight out to {out},1 facing {out_dir}")

    # A step off at 140 degrees: the host tile under the target point (33,28) has its centre under the hole tile. It
    # went there (under the ship, hidden); now the nearest host tile off the hull.
    p.command("pose 30.3 30.2 140")
    p.command("put 20 20 2")
    got = go(p, 8)
    end = tuple(int(v) for v in got[2:5]) if got else None
    print(f"  {case}: step off at 140 degrees: {end}")
    if not end or end[2] != 1 or end[:2] == (33, 28):
        fails.append(f"{case}: step off at 140 degrees: at {end}, want a host tile off the hull (not 33,28 under it)")


def wait_drawn_at(p, x, y, timeout=5):
    """Wait until the player is drawn at this world place (a put to the next tile glides there); False if it never is"""
    end = time.time() + timeout
    while time.time() < end:
        row = p.send("track", "-", 1, "eye")["rows"][-1]
        if row[11] is not None and math.hypot(row[11] - x, row[12] - y) < 0.01:
            return True
    return False


def film_desync(p, hold_cmd, ticks=16, label="film"):
    """SHUTTLE-14: the player's drawn place (probe track eye: world place each frame) against the server's place
    each tick (scene verb trace), while hold_cmd runs. Gives px: most off the server's path, most back along the
    walk, largest move in a frame, drawn end to server end; or None."""
    import threading
    mark = len(fly_log(0))
    out = {}

    def track():
        try:
            old, p.timeout = p.timeout, 15
            out["reply"] = p.send("track", "-", ticks * 50 + 400, "eye")
            p.timeout = old
        except Exception as e:  # noqa: BLE001
            out["error"] = e

    t = threading.Thread(target=track)
    t.start()
    time.sleep(0.1)  # the track starts at the client's next frame; nothing to wait on
    p.command(f"trace {ticks + 8}")
    p.command(hold_cmd)
    t.join(20)
    if "reply" not in out:
        return None
    wait_log("hold", mark, 5)
    srv = {}
    for ln in fly_log(mark):
        if "world.log: tr " in ln:
            v = ln.split("world.log: tr ", 1)[1].split()
            srv[int(v[0])] = (float(v[1]), float(v[2]))
    rows = [r for r in out["reply"]["rows"] if len(r) > 12 and r[11] is not None]
    if not srv or not rows:
        return None

    def seg(pt, a, b):
        ax, ay = a; bx, by = b
        dx, dy = bx - ax, by - ay
        L = dx * dx + dy * dy
        u = 0 if L == 0 else max(0, min(1, ((pt[0] - ax) * dx + (pt[1] - ay) * dy) / L))
        return math.hypot(pt[0] - ax - u * dx, pt[1] - ay - u * dy)

    # The server's path in the world (its places in tick order); the drawn place must stay on it, go only forward
    # along the walk, and end where the server ends. Time is not compared: the glide trails the server by design.
    path = [srv[k] for k in sorted(srv)]
    path = [q for i, q in enumerate(path) if i == 0 or q != path[i - 1]]
    drawn = [(r[11], r[12]) for r in rows]
    # From the first frame at the start place: the put before the film may still glide
    start = next((i for i, pt in enumerate(drawn) if math.hypot(pt[0] - path[0][0], pt[1] - path[0][1]) < 0.1), 0)
    drawn = drawn[start:]
    ms = [r[0] for r in rows][start:]
    off_path = max(min([math.hypot(pt[0] - q[0], pt[1] - q[1]) for q in path] +
                       [seg(pt, a, b) for a, b in zip(path, path[1:])]) for pt in drawn)
    ux, uy = path[-1][0] - path[0][0], path[-1][1] - path[0][1]
    n = math.hypot(ux, uy) or 1
    ux, uy = ux / n, uy / n
    back, top = 0.0, None
    for pt in drawn:
        s = pt[0] * ux + pt[1] * uy
        top = s if top is None else max(top, s)
        back = max(back, top - s)
    # A frame's move past the glide's own (a tile a tick: 0.64 px a ms; a slow frame moves more)
    jump = max([math.hypot(b[0] - a[0], b[1] - a[1]) - 0.02 * (t1 - t0)
                for a, b, t0, t1 in zip(drawn, drawn[1:], ms, ms[1:])] or [0])
    end = math.hypot(drawn[-1][0] - path[-1][0], drawn[-1][1] - path[-1][1])
    import json
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / f"desync_{label.replace(' ', '_')}.json").write_text(
        json.dumps({"srv": srv, "rows": rows}))
    # SHUTTLE-12 camera ease: the most the main map's up (a world angle) turns from one frame to the next
    ups = [r[14] for r in rows[start:] if len(r) > 14 and r[14] is not None]
    turn = max([abs((b - a + 180) % 360 - 180) for a, b in zip(ups, ups[1:])] or [0])
    return {"off": round(off_path * 32, 1), "back": round(back * 32, 1), "jump": round(jump * 32, 1),
            "end": round(end * 32, 1), "frames": len(drawn), "turn": round(turn, 1)}


# Crossings filmed for SHUTTLE-14: (label, pose, velocity, start put, held key, steps)
DESYNC_FILMS = (
    ("in 180", "30 30 180", None, "36 30 1", 8, 6), ("out 180", "30 30 180", None, "23 20 2", 8, 6),
    ("in 33 drift", "30 30 33", "0.3 0.2", None, None, 6), ("out 33 drift", "30 30 33", "0.3 0.2", "23 20 2", 8, 6),
)


def run_desync(p, case, fails, films=DESYNC_FILMS, limit=8):
    """Film each crossing; fail when the drawn player leaves the server's path, goes back, moves in a frame more than
    the glide does, or ends elsewhere, by more than limit px"""
    rows = []
    for label, pose, vel, put, key, n in films:
        p.command(f"pose {pose}")
        if vel:
            p.command(f"vel {vel}")
        if put is None:  # 2 tiles outside the hole (ship 20,20) and the key toward it, at this pose
            x, y, a = (float(v) for v in pose.split())
            c, s = math.cos(math.radians(a)), math.sin(math.radians(a))
            hx, hy = round(x - 5.2 * c), round(y - 5.2 * s)
            put = f"{hx} {hy} 1"
            k = math.degrees(math.atan2(y - 3 * s - hy, x - 3 * c - hx))
            key = (4, 5, 1, 9, 8, 10, 2, 6)[round(k / 45) % 8]
        p.command(f"put {put}")
        where(p)  # The put is done before the film starts
        got = film_desync(p, f"hold {key} {n}", label=label)
        p.command("vel 0 0")
        rows.append((label, got))
        print(f"  {case}: desync {label}: {got} px")
        if limit is not None and (got is None or max(got["off"], got["back"], got["jump"], got["end"]) > limit):
            fails.append(f"{case}: desync {label}: the drawn player {got} px (off the server's path, back along the "
                         f"walk, most in a frame past the glide, end), want each at most {limit}")
        # The picture turns over a few frames at a crossing, not at once (Ship up: at 180 degrees 180 in one frame)
        if got and got["turn"] > TURN_STEP_DEG:
            fails.append(f"{case}: desync {label}: the map turned {got['turn']} degrees in one frame at the crossing, "
                         f"want at most {TURN_STEP_DEG}")
    return rows


TURN_STEP_DEG = 25  # 180 degrees over 0.3 s at 60 fps is about 16 a frame at the middle of the ease


def run_shuttlewalk(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlewalk", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        if os.environ.get("SHUTTLEWALK_DESYNC") == "full":  # the whole table of SHUTTLE-14 (about 40 s more)
            films = [("station walk", "30 30 0", None, "5 20 1", 4, 6)]
            for a in (0, 90, 180, 33):
                for vel in (None, "0.3 0.2"):
                    tag = f"{a}{' drift' if vel else ''}"
                    films += [(f"in {tag}", f"30 30 {a}", vel, None, None, 6),
                              (f"out {tag}", f"30 30 {a}", vel, "23 20 2", 8, 6)]
            run_desync(p, case, fails, films)
        else:
            run_desync(p, case, fails)
        check_hold(p, case, fails)
        # 1. On board, walk west out of the hole: the player is on the host (the station doorway at 15,20, under the
        # place it left), drawn, and the ship stays drawn
        p.command("pose 19 20 0")
        p.command("put 21 20 2")
        walk(p, case, "west out of the hole", (8, 8), (15, 20, 1), fails)
        fails += check_player_seen(case, "left_by_hole", p)
        fails += check_ship_seen(case, "left_by_hole", p)

        # 2. Walk on: from the station east through the doorway into the hole and on board; the procs of Move() on
        # the real turfs. The ship on whole tiles, then off them. Then back off the same way.
        for x, y in ((19, 20), (19.3, 20.2)):
            p.command(f"pose {x} {y} 0")
            p.command("put 13 20 1")
            evs = walk(p, case, f"on board, ship at {x},{y}", (4, 4, 4, 4), (21, 20, 2), fails)
            # Enter() logs after its ..(), which asks Cross() of the mark
            want = ["Exit 15,20,1", "Cross 20,20,2", "Enter 20,20,2", "Exited 15,20,1", "Entered 20,20,2",
                    "Crossed 20,20,2", "Exit 20,20,2", "Enter 21,20,2"]
            if not has_seq(evs, want):
                fails.append(f"{case}: on board, ship at {x},{y}: events {evs}, want in order {want}")
            evs = walk(p, case, f"off again, ship at {x},{y}", (8, 8, 8), (14, 20, 1), fails)
            want = ["Exit 20,20,2", "Cross 15,20,1", "Enter 15,20,1", "Exited 20,20,2", "Entered 15,20,1",
                    "Crossed 15,20,1"]
            if not has_seq(evs, want):
                fails.append(f"{case}: off, ship at {x},{y}: events {evs}, want in order {want}")

        # The airlock: shut, it is bumped; open, the player goes out into space (host 23,20 east of it)
        p.command("pose 19 20 0")
        p.command("airlock 0")
        p.command("put 25 20 2")
        evs = walk(p, case, "into the shut airlock", (4,), (25, 20, 2), fails)
        if not any(e.startswith("Bump /obj/airlock") for e in evs):
            fails.append(f"{case}: shut airlock: no Bump ({evs})")
        p.command("airlock 1")
        walk(p, case, "out of the open airlock", (4, 4), (23, 20, 1), fails)
        fails += check_ship_seen(case, "left_by_airlock", p)
        p.command("airlock 0")

        # get_step() from a turf stays on its level: only a movable's step goes across the hull. /tg/'s lighting
        # corners walk turfs with get_step(); across the hull they took station turfs (37 runtimes at a launch).
        mark = len(fly_log(0))
        p.command("turfstep")
        got = wait_log("turfstep", mark, 5)
        if got != ["19,20,2", "16,20,1"]:
            fails.append(f"{case}: get_step() from turfs at the hull edge gives {got}, want 19,20,2 and 16,20,1")

        # The glide goes on across the hull edge: no jump on screen. The ship off whole tiles and drifting slowly.
        p.command("pose 19.3 20.2 0")
        p.command("put 22 20 2")
        p.command("vel 0.3 0")
        time.sleep(0.3)  # The velocity reaches the client (a tick); nothing to wait on
        got = [film_jumps(p, "go 8") for _ in range(3)]
        p.command("vel 0 0")
        jumps = [j for j, _ in got if j is not None]
        print(f"  {case}: walk off while drifting: most nose move in a frame per step {got} px")
        if len(jumps) < 3 or max(jumps) > 12:
            fails.append(f"{case}: walk off while drifting: the view jumps {got} px in a frame (a glide is about 3)")
        w = where(p)
        if not w or int(w[2]) != 1:
            fails.append(f"{case}: walk off while drifting: player at {w[:3] if w else None}, want on level 1")

        # 3. Bump: the ship flies east at 2 tiles/s over the bystander in space at 28,20. It is pushed ahead of the
        # east wall (ship x + 3), never taken on board, never left under the hull.
        p.command("put 13 20 1")
        p.command("bystander 28 20")
        p.command("pose 19 20 0")
        p.command("vel 2 0")
        end, w, worst = time.time() + 6, None, None
        while time.time() < end:
            w = where(p)
            if w:
                lead = w[7] - (w[4] + 3)  # bystander x - east wall x
                if w[4] + 3.5 >= 27.5 and (worst is None or lead < worst):
                    worst = lead
                if w[4] >= 30:
                    break
            time.sleep(0.15)
        p.command("vel 0 0")
        print(f"  {case}: bump: ship at {w[4] if w else None}, bystander at {w[7:10] if w else None}, "
              f"least lead over the wall {worst}")
        if not w or int(w[9]) != 1 or worst is None or worst < 0.5:
            fails.append(f"{case}: bump: bystander at {w[7:10] if w else None} with the ship at {w[4] if w else None}"
                         f" (least lead over the east wall {worst}): not pushed ahead of the hull")

        # 4. Attach: next to the east wall at rest, hold on; the ship flies east 1 tile/s for 2 s: the player goes
        # along at the same place by the hull. Not when the hull is fast.
        p.command("pose 19 20 0")
        p.command("put 23 21 1")
        mark = len(fly_log(0))
        p.command("attach")
        got = wait_log("attach", mark, 5)
        if not got or got[0] != "1":
            fails.append(f"{case}: attach at rest next to the hull: {got}")
        p.command("vel 1 0")
        time.sleep(2)  # The ship flies; the player is carried each tick (nothing to wait on but time)
        p.command("vel 0 0")
        w = where(p)
        off = (w[0] - w[4], w[1] - w[5]) if w else None
        print(f"  {case}: attach: player at {w[:3] if w else None}, ship at {w[4:6] if w else None}, offset {off}")
        if not w or int(w[2]) != 1 or w[4] < 20.5 or abs(off[0] - 4) > 0.6 or abs(off[1] - 1) > 0.6:
            fails.append(f"{case}: attach: player at {w[:3] if w else None} with the ship at {w[4:6] if w else None}, "
                         f"want offset 4,1 from the pivot")
        p.command("detach")
        p.command("vel 4 0")
        time.sleep(0.2)  # A tick for the velocity
        mark = len(fly_log(0))
        p.command("attach")
        got = wait_log("attach", mark, 5)
        p.command("vel 0 0")
        if not got or got[0] != "0":
            fails.append(f"{case}: attach at 4 tiles/s: {got}, want refused")

        # SHUTTLE-17: no verb. Beside the east side of a drifting ship (0.3 t/s along its own +y) the walker takes
        # hold by near_hull (the scene's game rule), is carried, crawls along the side (it keeps hold), and lets go
        # when it steps away from the hull.
        for a in (0, 33, 180):
            c, s = math.cos(math.radians(a)), math.sin(math.radians(a))
            p.command(f"pose 30 30 {a}")
            p.command(f"put {round(30 + 4 * c - s)} {round(30 + 4 * s + c)} 1")  # Ship 27,21: next to the east wall
            where(p)
            p.command("autohold 1")
            mark = len(fly_log(0))
            p.command(f"vel {-0.3 * s:.3f} {0.3 * c:.3f}")
            took = wait_log("near_hull", mark, 3)
            time.sleep(1)  # Carried a few steps (nothing to wait on but time)
            mark = len(fly_log(0))
            p.command("held")
            h1 = wait_log("held", mark, 3)
            along = (4, 5, 1, 9, 8, 10, 2, 6)[round((a + 90) / 45) % 8]  # The ship's +y, as a world dir
            away = (4, 5, 1, 9, 8, 10, 2, 6)[round(a / 45) % 8]  # The ship's +x
            go(p, along)
            mark = len(fly_log(0))
            p.command("held")
            h2 = wait_log("held", mark, 3)
            go(p, away)
            go(p, away)
            mark = len(fly_log(0))
            p.command("held")
            h3 = wait_log("held", mark, 3)
            p.command("autohold 0")
            p.command("vel 0 0")
            print(f"  {case}: auto hold at {a} deg: took {took}, held {h1}, after a step along {h2}, after steps away {h3}")
            if not took or took[1] != "1" or not h1 or h1[0] != "1":
                fails.append(f"{case}: auto hold at {a} deg: not taken next to the drifting hull ({took}, {h1})")
            elif not h2 or h2[0] != "1":
                fails.append(f"{case}: auto hold at {a} deg: let go after a step along the hull ({h2})")
            elif not h3 or h3[0] != "0":
                fails.append(f"{case}: auto hold at {a} deg: still held after stepping away ({h3})")
        p.command("detach")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
