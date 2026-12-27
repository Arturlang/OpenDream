"""Client case of space drift between tiles (PHYS-2), scenes/drift.

driftfilm: the user: "ensure that stepping off non-drift surfaces is smooth and not stuttery or jumpy". Walkers step
    off a floor into a drift (walk and run speed; tg force 1, 5, 25) and stop at a wall; two plain walks are the
    reference. Probe "track bullet 5000 xy": the drawn place of each, each frame. Per row (put-backs to the start left
    out): largest step back (px), largest speed in one frame against the row's top speed (a jump), frames with no
    motion in the middle of the run (stop-and-go). Films at client fps 20, 60, 240, then with fake lag (server
    net.fakelagmin 0.05, fakelagrand 0.02). The drift rows must be as good as the plain walks.
    DRIFTFILM_BEFORE=1: cvar opendream.drift_glide false (drifts drawn by glide_size as other moves) by hand.
    WALKLATE_OFF=1: cvar opendream.walk_late_glide false (walk glides catch late steps up as before). The hitch
    film holds the plain walks to PLAIN_HITCH_SPIKE.
    Frames around a gap in the client's own frames (a busy PC) are ignored, see judged().
Numbers: out/driftfilm/metrics.txt.
"""
import json
import os
import time
from pathlib import Path

from held import FILMS, gaps, judged, too_busy

OUT = Path(__file__).resolve().parent.parent / "out" / "driftfilm"
# y: (name, walk delay ticks, tg force or 0, wall x)
ROWS = {3: ("walk f1", 4, 1, 16), 5: ("run f1", 2, 1, 16), 7: ("walk f5", 4, 5, 22), 9: ("walk f25", 4, 25, 28),
        11: ("plain walk", 4, 0, 27), 13: ("plain run", 2, 0, 27), 15: ("trail walk", 2, 0, 19)}
FPS = (20, 60, 240)
FILM_MS = 5000
FAR_FILM_MS = 9000   # covers a full cycle of the long drift
MAX_BACK = 1.0       # px
MAX_SPIKE = 1.6      # frame speed / top speed
MAX_EXTRA_STALLS = 2
PLAIN_HITCH_SPIKE = 1.35  # plain walks in the server hitch film


def tg_speed(force):
    return 10 / (5 / (0.625 + 0.375 * force))


def measure(rows):
    """{y: (back px, spike, stalls, transitions seen)} from probe track rows"""
    paths = {}
    for row in rows:
        for _nid, wx, wy, px, py in row[1:]:
            y = round(wy + py / 32)
            if y in ROWS:
                paths.setdefault(y, []).append((row[0], wx + px / 32))
    out = {}
    for y, pts in paths.items():
        _name, delay, force, wall = ROWS[y]
        top = max(20 / delay, tg_speed(force) if force else 0)
        back = spike = 0.0
        stalls = crossings = 0
        where = {}
        # The frame time: the median (the probe's per-frame times are coarse)
        gaps = sorted(b[0] - a[0] for a, b in zip(pts, pts[1:]) if b[0] > a[0])
        frame = gaps[len(gaps) // 2] / 1000 if gaps else 0
        ok = judged([p[0] for p in pts])
        for i, ((t0, x0), (t1, x1), (_t2, x2)) in enumerate(zip(pts, pts[1:], pts[2:])):
            if not (ok[i] and ok[i + 1] and ok[i + 2]):
                continue
            dx = x1 - x0
            if dx < -3 or x2 - x1 < -3:  # put back at the start
                continue
            if force and x0 < 10.9 <= x1:
                crossings += 1
            # A drift row's walk on the floor is a plain walk (the plain rows measure that): from the last step on
            if force and x1 < 10:
                continue
            if -dx * 32 > back:
                back, where["back"] = -dx * 32, round(x1, 2)
            # Speed in this frame: its own time, at least half the median (two rows can have one time)
            dt = max((t1 - t0) / 1000, frame / 2)
            if dt > 0 and dx / dt / top > spike:
                spike, where["jump"] = dx / dt / top, round(x1, 2)
            # A frame with no motion between frames that move, away from the start and the wall
            if 3 < x1 < wall - 1.5 and abs(dx) < 1e-4 and x2 - x1 > 1e-4 and dx >= 0 and x0 >= pts[0][1]:
                stalls += 1
                where.setdefault("stalls", []).append(round(x1, 2))
        out[y] = (back, spike, stalls, crossings)
        WHERE[y] = where
        PATHS[y] = pts
    return out


WHERE, PATHS = {}, {}
HELD = {}  # delayed frames (over FRAME_GAP) in the films of each label


def busy(label):
    return too_busy(HELD.get(label, 0))


def frame_clock(probe_ms, game_ms):
    """Each frame's time on the clock it was drawn for: the game time (glides follow it), made monotonic (where it
    goes back, a reset, the probe's step is taken). The probe's own clock is read late in the frame: on a frame that
    took long to render it is off by that time (a 13 ms frame then a 3 ms one: a smooth walk measured as a 4x jump).
    That is the PC's frame pacing, not the drawing."""
    out = []
    for i, (p, g) in enumerate(zip(probe_ms, game_ms)):
        if i == 0:
            out.append(p)
            continue
        step = g - game_ms[i - 1]
        out.append(out[-1] + (step if step > 0 else p - probe_ms[i - 1]))
    return out


def drawn_rows(rows, drawn):
    """Only the rows of frames that were drawn: under the loop's 120 a second (display.capped_loop_fps) the client
    updates more often than client.fps draws; a row is drawn when the count of drawn frames goes up after it"""
    if len(drawn) != len(rows):
        return rows
    return [r for i, r in enumerate(rows) if i + 1 < len(rows) and drawn[i + 1] > drawn[i]]


def still_stops(pts):
    """(stops, stops with a still frame in the last 0.6 tiles, valid frames) of the trail walk"""
    ok = judged([t for t, _x in pts])
    stops = still = 0
    for i in range(1, len(pts) - 1):
        x = pts[i][1]
        if not (pts[i - 1][1] < x and x == pts[i + 1][1] and min(abs(x - 9), abs(x - 19.5), abs(x - 20)) < 0.01):
            continue
        near = i
        while near > 0 and 0 <= x - pts[near - 1][1] < 0.6:
            near -= 1
        if near == 0 or not all(ok[near:i + 1]):
            continue
        stops += 1
        still += any(a[1] == b[1] for a, b in zip(pts[near:i], pts[near + 1:i]))
    return stops, still


def film(p, label, lines, rows=(3, 5, 7, 9), ms=FILM_MS):
    """Films until every drift row has a valid step-off. On a busy PC the server's cycle can be longer than a film, or the
    client's frames are delayed. Returns the worst result of each row over all films."""
    total = {}
    for n in range(FILMS):
        res = film_once(p, label, lines, n, ms)
        for y, (back, spike, stalls, crossings) in res.items():
            old = total.get(y, (0, 0, 0, 0))
            total[y] = (max(back, old[0]), max(spike, old[1]), max(stalls, old[2]), crossings + old[3])
        if all(total.get(y, (0, 0, 0, 0))[3] for y in rows):
            break
        lines.append(f"{label}: film {n + 1}: not every row stepped off in it, filmed again")
    return total


def film_once(p, label, lines, n, ms):
    whole = label
    label += f", film {n + 1}" if n else ""
    reply = p.send("track", "bullet", ms, "xy")
    (OUT / f"raw_{label.replace(' ', '_').replace(',', '')}.json").write_text(json.dumps(reply), "utf-8")
    times = reply.get("times", [])
    rows = reply["rows"]
    if len(times) == len(rows) and all(len(t) > 2 for t in times):
        rows = [[t[2]] + r[1:] for r, t in zip(rows, times)]  # The frame clock (FrameClockSystem)
    elif len(times) == len(rows):
        rows = [[t] + r[1:] for r, t in zip(rows, frame_clock([r[0] for r in rows], [t[0] for t in times]))]
    rows = drawn_rows(rows, [t[1] for t in times])
    HELD[whole] = (HELD.get(whole, 0) if n else 0) + gaps([r[0] for r in rows])
    res = measure(rows)
    for y in sorted(res):
        back, spike, stalls, crossings = res[y]
        line = (f"{label}: {ROWS[y][0]}: step back {back:.2f} px, top frame speed {spike:.2f} x, stalls {stalls}"
                + (f", step-offs filmed {crossings}" if ROWS[y][2] else "") + f"; at x {WHERE.get(y)}")
        lines.append(line)
        with open(OUT / f"path_{label.replace(' ', '_').replace(',', '')}_y{y}.txt", "w", encoding="utf-8") as f:
            f.write("\n".join(f"{t} {x:.4f}" for t, x in PATHS.get(y, [])))
    return res


def check(case, label, res, fails, own_limit=(), stalls_too=True, plain_limit=None):
    """own_limit: rows held to MAX_SPIKE whatever the plain walks do (under server hitches the plain walks jump
    too; a drift up to 5 t/s is drawn on through a 250 ms hitch and must not). stalls_too False: still frames are
    not compared (in a long hitch a drift must wait at the last place the server let it to, a plain walk is drawn a
    tile behind the server and goes on)"""
    for y in own_limit:
        if y in res and res[y][1] > MAX_SPIKE:
            fails.append(f"{case}: {label}: {ROWS[y][0]}: a frame at {res[y][1]:.2f} x the top speed (most {MAX_SPIKE}): a jump")
    for y in (11, 13) if plain_limit else ():
        if y in res and res[y][1] > plain_limit:
            fails.append(f"{case}: {label}: {ROWS[y][0]}: a frame at {res[y][1]:.2f} x the glide speed (most {plain_limit}): "
                         "a late step caught up in a jump")
    ref =[res[y] for y in (11, 13) if y in res]
    if len(ref) < 2:
        fails.append(f"{case}: {label}: the plain walks were not seen")
        return
    ref_back = max(r[0] for r in ref)
    ref_spike = max(r[1] for r in ref)
    ref_stalls = max(r[2] for r in ref)
    for y in (3, 5, 7, 9):
        if y not in res:
            fails.append(f"{case}: {label}: {ROWS[y][0]} not seen")
            continue
        back, spike, stalls, crossings = res[y]
        name = ROWS[y][0]
        if crossings == 0:
            fails.append(f"{case}: {label}: {name}: no step-off in {FILMS} films{busy(label)}")
        if back > max(MAX_BACK, ref_back + 0.5):
            fails.append(f"{case}: {label}: {name}: steps back {back:.2f} px (plain walk {ref_back:.2f})")
        if spike > max(MAX_SPIKE, ref_spike * 1.2):
            fails.append(f"{case}: {label}: {name}: a frame at {spike:.2f} x the top speed (plain walk {ref_spike:.2f}): a jump")
        if stalls_too and stalls > ref_stalls + MAX_EXTRA_STALLS:
            fails.append(f"{case}: {label}: {name}: {stalls} frames stood still while moving (plain walk {ref_stalls})")
    # PHYS-3: a walk with no momentum (Trail) that stops at once: never drawn back, smooth as a plain walk
    if 15 not in res:
        fails.append(f"{case}: {label}: trail walk not seen")
    else:
        back, spike, stalls, _c = res[15]
        if back > MAX_BACK:
            fails.append(f"{case}: {label}: trail walk: steps back {back:.2f} px at a stop")
        if spike > max(MAX_SPIKE, ref_spike * 1.2):
            fails.append(f"{case}: {label}: trail walk: a frame at {spike:.2f} x the top speed (plain walk {ref_spike:.2f})")
        # Its rest at x 9 (one a cycle) is not a stall
        stalls = len([x for x in WHERE.get(15, {}).get("stalls", []) if abs(x - 9) > 0.05])
        if stalls_too and stalls > ref_stalls + MAX_EXTRA_STALLS:
            fails.append(f"{case}: {label}: trail walk: {stalls} frames stood still while moving (plain walk {ref_stalls})")


LAND_NEAR = (300, 400)   # ms to check before and after a landing
WALK_SPEED = 5           # tiles a second, of stepoff 4
CATCH_UP = 1.25          # DriftGlideSystem.CloseFactor
MUST_COUNT = (100, 300)  # ms around a step-off or landing that need to be free of delayed frames, or it's filmed again
SHIP_OUT = Path(__file__).resolve().parent.parent / "out" / "driftship"


def path_metrics(pts, top, stops=False):
    """pts is [(ms, x, y, valid)] in world tiles. Returns (px moved backwards, top frame speed / top, stalls)"""
    gaps = sorted(b[0] - a[0] for a, b in zip(pts, pts[1:]) if b[0] > a[0])
    frame = gaps[len(gaps) // 2] / 1000 if gaps else 0
    back = spike = 0.0
    stalls = 0
    ok = [p[3] for p in pts]
    for i in range(1, len(pts)):
        if not (ok[i - 1] and ok[i]):
            continue
        dx, dy = pts[i][1] - pts[i - 1][1], pts[i][2] - pts[i - 1][2]
        # The way it goes: over three frames before and after
        a, b = pts[max(0, i - 4)], pts[min(len(pts) - 1, i + 3)]
        wx, wy = b[1] - a[1], b[2] - a[2]
        wl = (wx * wx + wy * wy) ** 0.5
        if wl > 1e-3:
            along = (dx * wx + dy * wy) / wl
            back = max(back, -along * 32)
        dt = max((pts[i][0] - pts[i - 1][0]) / 1000, frame / 2)
        if dt > 0 and top > 0:
            spike = max(spike, (dx * dx + dy * dy) ** 0.5 / dt / top)
    i = 1
    while i < len(pts) - 1:
        still = lambda k: (ok[k - 1] and ok[k] and abs(pts[k][1] - pts[k - 1][1]) < 1e-4
                           and abs(pts[k][2] - pts[k - 1][2]) < 1e-4)
        if still(i):
            j = i
            while j < len(pts) and still(j):
                j += 1
            # Stop-and-go: it goes on (more than a hundredth of a tile within 100 ms), not a settle at a stop
            k = j
            while k < len(pts) and pts[k][0] - pts[j - 1][0] < 100:
                k += 1
            far = j < len(pts) and ((pts[k - 1][1] - pts[j - 1][1]) ** 2 + (pts[k - 1][2] - pts[j - 1][2]) ** 2) ** 0.5 > 0.01
            if i >= 2 and ok[i - 2] and ok[i - 1] and not still(i - 1) and far and pts[j - 1][0] - pts[i - 1][0] < 100:
                stalls += j - i
            i = j
        else:
            i += 1
    return back, spike, stalls


def eye_points(p, ms):
    """[(ms, x, y, on the ship, valid)] of each drawn frame, using the frame clock"""
    rows = p.send("track", "-", ms, "eye")["rows"]
    rows = [r for i, r in enumerate(rows) if i + 1 < len(rows) and rows[i + 1][2] > r[2]]
    ok = judged([r[15] for r in rows], [r[10] for r in rows])
    return [(r[15], r[11], r[12], abs(r[5] - r[11]) + abs(r[6] - r[12]) > 0.5, o) for r, o in zip(rows, ok)]


def write_path(label, pts):
    with open(SHIP_OUT / f"path_{label.replace(' ', '_').replace(',', '')}.txt", "w", encoding="utf-8") as f:
        f.write("\n".join(f"{t} {x:.4f} {y:.4f} {int(s)}" for t, x, y, s, _ok in pts))


def counts_near(pts, k):
    """True when no frame around frame k was delayed"""
    return all(q[4] for q in pts if -MUST_COUNT[0] <= q[0] - pts[k][0] <= MUST_COUNT[1])


def run_driftship(case, golden, odh, Probe, ProbeError):
    """Stepping off a moving ship's deck into a drift (scenes/shuttlewalk, verb stepoff): the rider walks west on
    the deck and off through the hole in the west wall, then drifts at 2 t/s the way it stepped (the hull's velocity
    added by the engine). Ship at 0 / 90 / 180 / 33 degrees, still / drifting (0.4, 0.2 t/s) / turning (8 deg/s),
    camera Ship up and World up, client fps 60; at 33 degrees turning also fps 20 and 240. The rider's drawn place in
    the world each drawn frame (probe track eye). The walk on the deck is the reference: the step off and the drift
    must be as good as it (as driftfilm)."""
    SHIP_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=15)
    odh("scene", "shuttlewalk", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar, "--cvar", "display.vsync=false")
    fails, lines = [], []
    films = [(cam, ship, a, 60) for cam in (0, 1) for ship in ("still", "drifting", "turning") for a in (0, 90, 180, 33)]
    films += [(0, "turning", 33, 20), (0, "turning", 33, 240)]
    spins = {"still": "0 0 0", "drifting": "0.4 0.2 0", "turning": "0 0 8"}
    try:
        p.wait_ready()
        for cam, ship, a, fps in films:
            label = f"{'ship up' if cam == 0 else 'world up'}, {ship}, {a} deg, {fps} fps"
            p.set_cvar("opendream.shuttle_camera", str(cam))
            p.command(f"setfps {fps}")
            count = 0
            for n in range(FILMS):
                p.command("spin 0 0 0")
                p.command(f"pose 30 30 {a}")
                p.command("put 22 20 2")
                time.sleep(0.4)
                p.command(f"spin {spins[ship]}")
                p.command("stepoff 4 40")
                pts = eye_points(p, 3400)
                held = sum(not q[4] for q in pts)
                count += held
                on_ship = [(t, x, y, o) for t, x, y, s, o in pts if s]
                off = [k for k, q in enumerate(pts) if not q[3]]
                if len(on_ship) < 5 or not off:
                    if held:
                        continue
                    fails.append(f"{case}: {label}: no step off filmed ({len(on_ship)} frames on the deck, {len(off)} off)")
                    break
                first_off = off[0]
                ref_pts = on_ship[2:]
                drift_pts = [(t, x, y, o) for t, x, y, _s, o in pts[max(0, first_off - 4):]]
                speeds = lambda q: sorted(((b[1] - a_[1]) ** 2 + (b[2] - a_[2]) ** 2) ** 0.5 / max((b[0] - a_[0]) / 1000, 1e-3)
                                          for a_, b in zip(q, q[1:]))
                med = lambda s: s[len(s) // 2] if s else 0
                # Use at least the walk's speed. The median can come from the slower drift if most of the walk was delayed
                top = max(WALK_SPEED, med(speeds(ref_pts)), med([v for v in speeds(drift_pts) if v > 0.05]))
                ref = path_metrics(ref_pts, top)
                got = path_metrics(drift_pts, top)
                line = (f"{label}: deck walk: back {ref[0]:.2f} px, top {ref[1]:.2f} x, stalls {ref[2]}; "
                        f"step off and drift: back {got[0]:.2f} px, top {got[1]:.2f} x, stalls {got[2]}")
                lines.append(line)
                print(f"  {case}: {line}")
                write_path(f"{label}, film {n + 1}", pts)
                if got[0] > max(MAX_BACK, ref[0] + 0.5):
                    fails.append(f"{case}: {label}: steps back {got[0]:.2f} px (deck walk {ref[0]:.2f})")
                if got[1] > max(MAX_SPIKE, ref[1] * 1.2):
                    fails.append(f"{case}: {label}: a frame at {got[1]:.2f} x (deck walk {ref[1]:.2f}): a jump")
                if got[2] > ref[2] + MAX_EXTRA_STALLS:
                    fails.append(f"{case}: {label}: {got[2]} still frames (deck walk {ref[2]})")
                if counts_near(pts, first_off):
                    break
            else:
                fails.append(f"{case}: {label}: no step off that counts in {FILMS} films (the PC was too busy: {count} frames don't count)")
        # Floating onto the deck through the hole and stopping there (as /tg/'s gravity): the landing drawn with no
        # jump. Before: on a drifting ship the stop got minus the hull's velocity and was drawn half a tile off.
        # (Turning at 180 the straight float meets the turning west wall before the hole: no landing to film)
        floats = [(0, "still", 180)] + [(cam, "drifting", a) for cam in (0, 1) for a in (180, 198)]
        floats += [(cam, "turning", 198) for cam in (0, 1)]
        for cam, ship, a in floats:
            label = f"float on, {'ship up' if cam == 0 else 'world up'}, {ship}, {a} deg"
            p.set_cvar("opendream.shuttle_camera", str(cam))
            p.command("setfps 60")
            # Allow one miss, on a turning ship the float can hit the wall next to the hole
            misses = count = 0
            for n in range(FILMS):
                p.command("spin 0 0 0")
                p.command(f"pose 30 30 {a}")
                p.command(f"spin {spins[ship]}")
                time.sleep(0.3)
                p.command("floaton 3 2 50")
                pts = eye_points(p, 2600)
                held = sum(not q[4] for q in pts)
                count += held
                # The landing: the first frame on the deck after frames in space (the film can start on the deck
                # of the float before, the put into space not drawn yet)
                first_off = next((k for k, q in enumerate(pts) if not q[3]), len(pts))
                on = [k for k, q in enumerate(pts) if q[3] and k > first_off]
                if not on or on[0] < first_off + 5:
                    misses += not held
                    if misses == 2:
                        fails.append(f"{case}: {label}: no landing filmed ({len(on)} frames on the deck)")
                        break
                    time.sleep(1.0)
                    continue
                write_path(f"{label}, film {n + 1}", pts)
                counts = counts_near(pts, on[0])
                pts = pts[first_off:]
                land = on[0] - first_off
                near = [q for q in pts if -LAND_NEAR[0] <= q[0] - pts[land][0] <= LAND_NEAR[1]]
                sp = sorted(((b[1] - a_[1]) ** 2 + (b[2] - a_[2]) ** 2) ** 0.5 / max((b[0] - a_[0]) / 1000, 1e-3)
                            for a_, b in zip(pts[:land], pts[1:land]))
                top = max(sp[len(sp) // 2] if sp else 0, 0.5)
                back, spike, _stalls = path_metrics([(t, x, y, o) for t, x, y, _s, o in near], top)
                line = f"{label}: landing: back {back:.2f} px, top {spike:.2f} x the float ({top:.2f} t/s)"
                lines.append(line)
                print(f"  {case}: {line}")
                if back > MAX_BACK:
                    fails.append(f"{case}: {label}: steps back {back:.2f} px at the landing")
                # After a delay it's still catching up when it lands
                if spike > MAX_SPIKE * (CATCH_UP if held else 1):
                    fails.append(f"{case}: {label}: a frame at {spike:.2f} x the float at the landing: a jump")
                time.sleep(1.0)
                if counts:
                    break
            else:
                fails.append(f"{case}: {label}: no landing that counts in {FILMS} films (the PC was too busy: {count} frames don't count)")
        p.command("spin 0 0 0")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    (SHIP_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


def run_driftfilm(case, golden, odh, Probe, ProbeError):
    OUT.mkdir(parents=True, exist_ok=True)
    before = "false" if os.environ.get("DRIFTFILM_BEFORE") else "true"
    fails, lines = [], []
    # DRIFTFILM_ONLY=hitch: only the server hitch film, N times (DRIFTFILM_REPEAT) in one launch (a bisect)
    only_hitch = os.environ.get("DRIFTFILM_ONLY") == "hitch"
    for lag in ((False,) if only_hitch else (False, True)):
        p = Probe("odprobe", timeout=FAR_FILM_MS / 1000 + 10)
        extra = ("--server-cvar", "net.fakelagmin=0.05", "--server-cvar", f"net.fakelagrand={os.environ.get('DRIFTFILM_LAGRAND', '0.02')}") if lag else ()
        odh("scene", "drift", 480, 300, "--od-only", "--wait", 0, "--cvar", p.cvar, "--cvar", "display.vsync=false", *extra)
        try:
            p.wait_ready()
            p.set_cvar("opendream.drift_glide", before)
            if os.environ.get("WALKLATE_OFF"):  # the walk glide before the late rule, by hand
                p.set_cvar("opendream.walk_late_glide", "false")
            p.set_cvar("opendream.drift_debug", "true" if os.environ.get("DRIFTFILM_DEBUG") else "false")
            # The sprite cache's lists of bodies between tiles: each kept list against one made again
            p.send("spritecache", "verify", "on")
            for fps in (() if only_hitch else FPS):
                p.command(f"setfps {fps}")
                label = f"{fps} fps" + (", lag 50+-20 ms" if lag else "")
                res = film(p, label, lines)
                check(case, label, res, fails)
                if fps == 240 and not lag:
                    # The stopping state doesn't move the transform, which can freeze the body for a frame
                    stops, still = still_stops(PATHS.get(15, []))
                    lines.append(f"{label}: trail walk: {still} of {stops} stops with a still frame before the rest")
                    if stops > 1 and still == stops:
                        fails.append(f"{case}: {label}: trail walk: a still frame before the rest at each of {stops} stops")
            if not lag:
                # A loaded server (the full suite on a busy PC): busy 250 ms each 0.75 s, then the late ticks back to
                # back. The states of those ticks come in a burst.
                p.command(f"hitches 1 {os.environ.get('DRIFTFILM_HITCH', '250')}")
                p.command("setfps 20")
                for n in range(int(os.environ.get("DRIFTFILM_REPEAT", "1")) if only_hitch else 1):
                    label = "20 fps, server hitches 250 ms" + (f" #{n + 1}" if n else "")
                    # 20 t/s (walk f25) runs into the last tile let in within a hitch: as the plain walks. The plain
                    # walks catch the late steps up at most 1.25x (opendream.walk_late_glide)
                    check(case, label, film(p, label, lines), fails, own_limit=(3, 5, 7), stalls_too=False, plain_limit=PLAIN_HITCH_SPIKE)
                # A body drawn slower than a lagging server must not fall behind and then jump
                p.command("farwall")
                p.command("hitches 1 350")
                label = "20 fps, long drift, server hitches 350 ms"
                res = film(p, label, lines, rows=(7,), ms=FAR_FILM_MS)
                if not res.get(7, (0, 0, 0, 0))[3]:
                    fails.append(f"{case}: {label}: {ROWS[7][0]}: no step-off in {FILMS} films{busy(label)}")
                elif res[7][1] > MAX_SPIKE:
                    fails.append(f"{case}: {label}: {ROWS[7][0]}: a frame at {res[7][1]:.2f} x the top speed (most {MAX_SPIKE}): a jump")
                p.command("hitches 0 0")
            v = p.send("spritecache", "verify", "get")
            p.send("spritecache", "verify", "off")
            lines.append(f"sprite cache{' (lag)' if lag else ''}: kept lists compared {v['compared']}, differ {v['mismatches']}")
            if v["mismatches"]:
                fails.append(f"{case}: {v['mismatches']} of {v['compared']} kept sprite lists differ (last: {v['last']})")
        except ProbeError as e:
            fails.append(f"{case}: probe: {e}")
    for line in lines:
        print(f"  {case}: {line}")
    (OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails
