"""Client case of space drift between tiles (PHYS-2), scenes/drift.

driftfilm: the user: "ensure that stepping off non-drift surfaces is smooth and not stuttery or jumpy". Walkers step
    off a floor into a drift (walk and run speed; tg force 1, 5, 25) and stop at a wall; two plain walks are the
    reference. Probe "track bullet 5000 xy": the drawn place of each, each frame. Per row (put-backs to the start left
    out): largest step back (px), largest speed in one frame against the row's top speed (a jump), frames with no
    motion in the middle of the run (stop-and-go). Films at client fps 20, 60, 240, then with fake lag (server
    net.fakelagmin 0.05, fakelagrand 0.02). The drift rows must be as good as the plain walks.
    DRIFTFILM_BEFORE=1: cvar opendream.drift_glide false (drifts drawn by glide_size as other moves) by hand.
Numbers: out/driftfilm/metrics.txt.
"""
import os
from pathlib import Path

OUT = Path(__file__).resolve().parent.parent / "out" / "driftfilm"
# y: (name, walk delay ticks, tg force or 0, wall x)
ROWS = {3: ("walk f1", 4, 1, 16), 5: ("run f1", 2, 1, 16), 7: ("walk f5", 4, 5, 22), 9: ("walk f25", 4, 25, 28),
        11: ("plain walk", 4, 0, 27), 13: ("plain run", 2, 0, 27)}
FPS = (20, 60, 240)
FILM_MS = 5000
MAX_BACK = 1.0       # px
MAX_SPIKE = 1.6      # frame speed / top speed
MAX_EXTRA_STALLS = 2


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
        for (t0, x0), (t1, x1), (_t2, x2) in zip(pts, pts[1:], pts[2:]):
            dx = x1 - x0
            if dx < -3 or x2 - x1 < -3:  # put back at the start
                continue
            if force and x0 < 10.9 <= x1:
                crossings += 1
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


def drawn_rows(rows, drawn):
    """Only the rows of frames that were drawn: under the loop's 120 a second (display.capped_loop_fps) the client
    updates more often than client.fps draws; a row is drawn when the count of drawn frames goes up after it"""
    if len(drawn) != len(rows):
        return rows
    return [r for i, r in enumerate(rows) if i + 1 < len(rows) and drawn[i + 1] > drawn[i]]


def film(p, label, lines):
    reply = p.send("track", "bullet", FILM_MS, "xy")
    rows = drawn_rows(reply["rows"], [t[1] for t in reply.get("times", [])])
    res = measure(rows)
    for y in sorted(res):
        back, spike, stalls, crossings = res[y]
        line = (f"{label}: {ROWS[y][0]}: step back {back:.2f} px, top frame speed {spike:.2f} x, stalls {stalls}"
                + (f", step-offs filmed {crossings}" if ROWS[y][2] else "") + f"; at x {WHERE.get(y)}")
        lines.append(line)
        with open(OUT / f"path_{label.replace(' ', '_').replace(',', '')}_y{y}.txt", "w", encoding="utf-8") as f:
            f.write("\n".join(f"{t} {x:.4f}" for t, x in PATHS.get(y, [])))
    return res


def check(case, label, res, fails):
    ref = [res[y] for y in (11, 13) if y in res]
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
            fails.append(f"{case}: {label}: {name}: no step-off in the film")
        if back > max(MAX_BACK, ref_back + 0.5):
            fails.append(f"{case}: {label}: {name}: steps back {back:.2f} px (plain walk {ref_back:.2f})")
        if spike > max(MAX_SPIKE, ref_spike * 1.2):
            fails.append(f"{case}: {label}: {name}: a frame at {spike:.2f} x the top speed (plain walk {ref_spike:.2f}): a jump")
        if stalls > ref_stalls + MAX_EXTRA_STALLS:
            fails.append(f"{case}: {label}: {name}: {stalls} frames stood still while moving (plain walk {ref_stalls})")


def run_driftfilm(case, golden, odh, Probe, ProbeError):
    OUT.mkdir(parents=True, exist_ok=True)
    before = "false" if os.environ.get("DRIFTFILM_BEFORE") else "true"
    fails, lines = [], []
    for lag in (False, True):
        p = Probe("odprobe", timeout=FILM_MS / 1000 + 10)
        extra = ("--server-cvar", "net.fakelagmin=0.05", "--server-cvar", "net.fakelagrand=0.02") if lag else ()
        odh("scene", "drift", 480, 300, "--od-only", "--wait", 0, "--cvar", p.cvar, "--cvar", "display.vsync=false", *extra)
        try:
            p.wait_ready()
            p.set_cvar("opendream.drift_glide", before)
            p.set_cvar("opendream.drift_debug", "true" if os.environ.get("DRIFTFILM_DEBUG") else "false")
            # The sprite cache's lists of bodies between tiles: each kept list against one made again
            p.send("spritecache", "verify", "on")
            for fps in FPS:
                p.command(f"setfps {fps}")
                label = f"{fps} fps" + (", lag 50+-20 ms" if lag else "")
                res = film(p, label, lines)
                check(case, label, res, fails)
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
