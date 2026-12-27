"""Client case walkhitch: walk glides through a busy server tick (scenes/walkhitch).

A /tg/ server has ticks of 100-300 ms a few times a minute; then it runs the late ticks back to back and their steps
reach the client in a burst. The client's mob (the eye, the camera follows it) and four other mobs walk east at
glide_size 32 / delay (delay 1, 2, 3, 4 ticks). Verb hitches: the server is busy MS ms each 0.75 s. Films (probe
track xy for the mobs, track eye for the camera) at client fps 20, 60, 240. Per row: the largest frame speed against
the glide speed (a jump), the largest step back (px), the longest catch-up (ms the speed over 100 ms stays over
1.05x the glide speed) and for the eye the most it was drawn behind its server place (tiles).
Limits in the hitch films: no frame over MAX_SPIKE, no step back over MAX_BACK.
WALKHITCH_FULL=1: also hitches 100 and 500 ms and the films with no hitch (the measurement table).
WALKHITCH_OFF=1: cvar opendream.walk_late_glide false (the glide as before).
WALKHITCH_DEBUG=1: cvar opendream.drift_debug (client log: a "glide" line each step during a glide).
Numbers: out/walkhitch/metrics.txt.
"""
import json
import os
from pathlib import Path

from held import films, judged

OUT = Path(__file__).resolve().parent.parent / "out" / "walkhitch"
# y: (name, step delay ticks)
ROWS = {4: ("npc 2 ticks", 2), 6: ("npc 3 ticks", 3), 8: ("own mob 3 ticks", 3), 10: ("npc 4 ticks", 4), 12: ("npc 1 tick", 1)}
FPS = (20, 60, 240)
FILM_MS = 4000
MAX_SPIKE = 1.35
MAX_BACK = 1.0


def metrics(pts, top):
    """pts [(ms, x)] -> (step back px, top frame speed / top, longest catch-up ms)"""
    gaps = sorted(b[0] - a[0] for a, b in zip(pts, pts[1:]) if b[0] > a[0])
    frame = gaps[len(gaps) // 2] / 1000 if gaps else 0
    back = spike = 0.0
    ok = judged([p[0] for p in pts])
    for (t0, x0), (t1, x1), a_ok, b_ok in zip(pts, pts[1:], ok, ok[1:]):
        dx = x1 - x0
        if not (a_ok and b_ok) or dx < -3 or x0 < 2.01:  # reset to the start, or the first step after that
            continue
        back = max(back, -dx * 32)
        dt = max((t1 - t0) / 1000, frame / 2)
        if dt > 0:
            spike = max(spike, dx / dt / top)
    # Catch-up: spans where the speed over 100 ms is over 1.05x
    spans = []
    j = 0
    for i in range(len(pts)):
        j = max(j, i)
        while j < len(pts) and pts[j][0] - pts[i][0] < 100:
            j += 1
        if j >= len(pts):
            break
        dx = pts[j][1] - pts[i][1]
        if not (ok[i] and ok[j]) or dx < 0 or pts[i][1] < 2.01:
            continue
        if dx / ((pts[j][0] - pts[i][0]) / 1000) > 1.05 * top:
            spans.append((pts[i][0], pts[j][0]))
    longest, cur = 0, None
    for a, b in spans:
        if cur and a <= cur[1]:
            cur = (cur[0], max(cur[1], b))
        else:
            cur = (a, b)
        longest = max(longest, cur[1] - cur[0])
    return back, spike, longest


def frame_rows(reply, clock_index):
    rows = reply["rows"]
    times = reply.get("times", [])
    if clock_index is None:  # xy: times [game ms, frames drawn, frame clock ms]
        if len(times) == len(rows) and all(len(t) > 2 for t in times):
            rows = [[t[2]] + r[1:] for r, t in zip(rows, times)]
            drawn = [t[1] for t in times]
            rows = [r for i, r in enumerate(rows) if i + 1 < len(rows) and drawn[i + 1] > drawn[i]]
        return rows
    rows = [r for i, r in enumerate(rows) if i + 1 < len(rows) and rows[i + 1][2] > r[2] and r[5] is not None]
    return [[r[clock_index]] + r[1:] for r in rows]


def worst(old, new):
    """The highest value of each number over all films of a label"""
    return tuple(map(max, old, new)) if old and new else old or new


def film(p, label, lines, results):
    """Films until there are enough valid frames (held.py). Returns None or why there weren't."""
    short = films(lambda n: film_mobs(p, label, lines, results, n), FILM_MS)
    return short or films(lambda n: film_camera(p, label, lines, results, n), FILM_MS)


def film_mobs(p, label, lines, results, n):
    whole, label = label, label + (f", film {n + 1}" if n else "")
    reply = p.send("track", "bullet|mob", FILM_MS, "xy")
    tag = label.replace(" ", "_").replace(",", "")
    (OUT / f"raw_{tag}.json").write_text(json.dumps(reply), "utf-8")
    paths = {}
    frames = frame_rows(reply, None)
    for row in frames:
        for _nid, wx, wy, px, py in row[1:]:
            y = round(wy + py / 32)
            if y in ROWS:
                paths.setdefault(y, []).append((row[0], wx + px / 32))
    for y in sorted(ROWS):
        name, delay = ROWS[y]
        if y not in paths:
            lines.append(f"{label}: {name}: not seen")
            results.setdefault((whole, name), None)
            continue
        res = metrics(paths[y], 20 / delay)
        results[(whole, name)] = worst(results.get((whole, name)), res)
        lines.append(f"{label}: {name}: back {res[0]:.2f} px, top frame {res[1]:.2f} x, catch-up {res[2]:.0f} ms")
        with open(OUT / f"path_{tag}_y{y}.txt", "w", encoding="utf-8") as f:
            f.write("\n".join(f"{t} {x:.4f}" for t, x in paths[y]))
    return [r[0] for r in frames]


def film_camera(p, label, lines, results, n):
    """The eye's drawn position, and how far its mob was drawn behind the server's position"""
    whole, label = label, label + (f", film {n + 1}" if n else "")
    tag = label.replace(" ", "_").replace(",", "")
    reply = p.send("track", "-", FILM_MS, "eye")
    rows = frame_rows(reply, 15)
    pts = [(r[0], r[3]) for r in rows]
    lag = max((r[7] - r[5] for r in rows if r[7] is not None and r[5] is not None and abs(r[7] - r[5]) < 3), default=0)
    res = metrics(pts, 20 / 3) + (lag,)
    results[(whole, "camera")] = worst(results.get((whole, "camera")), res)
    lines.append(f"{label}: camera: back {res[0]:.2f} px, top frame {res[1]:.2f} x, catch-up {res[2]:.0f} ms, "
                 f"most behind its server place {lag:.2f} tiles")
    with open(OUT / f"path_{tag}_eye.txt", "w", encoding="utf-8") as f:
        f.write("\n".join(f"{r[0]} {r[3]:.4f} {r[5]:.4f} {r[7]:.4f}" for r in rows))
    return [r[0] for r in rows]


def run_walkhitch(case, golden, odh, Probe, ProbeError):
    OUT.mkdir(parents=True, exist_ok=True)
    full = bool(os.environ.get("WALKHITCH_FULL"))
    hitches = (0, 100, 250, 500) if full else (250,)
    fails, lines, results = [], [], {}
    p = Probe("odprobe", timeout=FILM_MS / 1000 + 10)
    odh("scene", "walkhitch", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar, "--cvar", "display.vsync=false")
    try:
        p.wait_ready()
        try:
            p.set_cvar("opendream.walk_late_glide", "false" if os.environ.get("WALKHITCH_OFF") else "true")
        except ProbeError as e:  # a client from before the cvar
            lines.append(f"cvar: {e}")
        if os.environ.get("WALKHITCH_DEBUG"):  # client log: a "glide" line a step
            p.set_cvar("opendream.drift_debug", "true")
        for ms in hitches:
            p.command(f"hitches {1 if ms else 0} {ms}")
            for fps in FPS:
                p.command(f"setfps {fps}")
                label = f"{fps} fps, " + (f"hitches {ms} ms" if ms else "no hitch")
                before = p.send("status").get("walk_late_steps", 0)
                short = film(p, label, lines, results)
                # On time (no hitch, a PC not loaded by other runs) this is 0: the glide is as before the late rule
                lines.append(f"{label}: steps glided by the late rule {p.send('status').get('walk_late_steps', 0) - before}")
                if not ms:
                    continue
                if short:
                    fails.append(f"{case}: {label}: {short}")
                for (lab, name), res in results.items():
                    if lab != label:
                        continue
                    if res is None:
                        fails.append(f"{case}: {label}: {name} not seen")
                        continue
                    if res[1] > MAX_SPIKE:
                        fails.append(f"{case}: {label}: {name}: a frame at {res[1]:.2f} x the glide speed (most {MAX_SPIKE})")
                    if res[0] > MAX_BACK:
                        fails.append(f"{case}: {label}: {name}: steps back {res[0]:.2f} px")
        p.command("hitches 0 0")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    for line in lines:
        print(f"  {case}: {line}")
    (OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    (OUT / "results.json").write_text(json.dumps({f"{a}|{b}": v for (a, b), v in results.items()}), "utf-8")
    return fails


DIAG_OUT = Path(__file__).resolve().parent.parent / "out" / "diagwalk"
DIAG_FPS = (60, 120, 240)
DIAG_FILM_MS = 5000
DIAG_MAX_STILL = 0


def diag_metrics(pts, straight):
    """pts [(ms, x, y)]: (top frame speed on an axis / straight walk speed, where, still frames, where). A still frame:
    an axis that moved the same way the frame before and after did not move in this one."""
    gaps = sorted(b[0] - a[0] for a, b in zip(pts, pts[1:]) if b[0] > a[0])
    frame = gaps[len(gaps) // 2] / 1000 if gaps else 0
    top, where, still, still_at = 0.0, None, 0, []
    ok = judged([p[0] for p in pts])
    for i in range(1, len(pts) - 2):
        if not all(ok[i - 1:i + 3]):
            continue
        p, a, b, c = pts[i - 1], pts[i], pts[i + 1], pts[i + 2]
        if any(abs(q[k] - r[k]) > 1.5 for q, r in ((p, a), (a, b), (b, c)) for k in (1, 2)):
            continue  # put back at the start
        dt = max((b[0] - a[0]) / 1000, frame / 2)
        for k in (1, 2):
            s = abs(b[k] - a[k]) / dt / straight if dt > 0 else 0
            if s > top:
                top, where = s, (round(b[1], 2), round(b[2], 2))
            # Moves under 0.1 px (an axis closing a tiny lag in proportion) round to still rows: not counted
            if abs(b[k] - a[k]) < 1e-4 and min(abs(a[k] - p[k]), abs(c[k] - b[k])) > 0.002 and (a[k] - p[k]) * (c[k] - b[k]) > 0:
                still += 1
                still_at.append((round(b[1], 2), round(b[2], 2)))
    return top, where, still, still_at


def run_diagwalk(case, golden, odh, Probe, ProbeError):
    """MOVE-27, the user: "sometimes when moving diagonally (switching to diagonal, just moving straight is fine) has a
    bit of a stutter". Scene diagwalk: the eye walks as /tg/'s client/Move (3 ticks a straight step, 4 a diagonal one,
    glide_size 32 / delay), switching between straight and diagonal keys. Films (track eye) at fps 60, 120, 240: the
    own mob's drawn place and the camera per frame. Fails on a still frame on an axis that moves the same way before
    and after (the stutter), or a frame over MAX_SPIKE x the straight walk."""
    DIAG_OUT.mkdir(parents=True, exist_ok=True)
    fails, lines = [], []
    p = Probe("odprobe", timeout=DIAG_FILM_MS / 1000 + 10)
    odh("scene", "diagwalk", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar, "--cvar", "display.vsync=false")
    try:
        p.wait_ready()
        for fps in DIAG_FPS:
            p.command(f"setfps {fps}")

            def take(n):
                label = f"{fps} fps" + (f", film {n + 1}" if n else "")
                rows = frame_rows(p.send("track", "-", DIAG_FILM_MS, "eye"), 15)
                (DIAG_OUT / f"rows_{fps}{f'_{n + 1}' if n else ''}.json").write_text(json.dumps(rows), "utf-8")
                for name, ix, iy in (("mob", 5, 6), ("camera", 3, 4)):
                    pts = [(r[0], r[ix], r[iy]) for r in rows]
                    top, where, still, still_at = diag_metrics(pts, 20 / 3)
                    lines.append(f"{label}: {name}: top frame on an axis {top:.2f} x the straight walk at {where}, "
                                 f"still frames {still} at {still_at[:6]}")
                    if top > MAX_SPIKE:
                        fails.append(f"{case}: {label}: {name}: a frame at {top:.2f} x the straight walk")
                    if still > DIAG_MAX_STILL:
                        fails.append(f"{case}: {label}: {name}: {still} still frames on an axis at a switch")
                return [r[0] for r in rows]

            short = films(take, DIAG_FILM_MS)
            if short:
                fails.append(f"{case}: {fps} fps: {short}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    for line in lines:
        print(f"  {case}: {line}")
    (DIAG_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


REST_OUT = Path(__file__).resolve().parent.parent / "out" / "restpush"
REST_ROWS = {4: "a dense obj comes beside", 8: "a dense mob comes beside", 12: "nothing comes (reference)"}
REST_MAX = 0.02  # tiles a body at rest may be drawn moving with no key


def rest_pushes(pts):
    """pts [(ms, x)] of one walker: per cycle (stop x, most it was drawn away from there before the reset, ms of it).
    A stop: the first place it stays at for 150 ms after moving."""
    out, cycle = [], []
    for a, b in zip(pts, pts[1:]):
        cycle.append(a)
        if abs(b[1] - a[1]) > 1.5:  # put back at the start (through a far tile)
            out.append(cycle)
            cycle = []
    out.append(cycle + pts[-1:])
    res = []
    for c in out:
        stop = None
        for i in range(len(c)):
            j = i
            while j + 1 < len(c) and abs(c[j + 1][1] - c[i][1]) < 1e-4:
                j += 1
            if c[i][1] > 3.2 and c[j][0] - c[i][0] >= 150:
                stop = i
                break
        if stop is None:
            continue
        after = c[stop:]
        far = max(abs(p[1] - c[stop][1]) for p in after)
        moving = [p[0] for p in after if abs(p[1] - c[stop][1]) > 1e-3]
        res.append((round(c[stop][1], 3), far, (moving[-1] - moving[0]) if moving else 0))
    return res


def run_restpush(case, golden, odh, Probe, ProbeError):
    """MOVE-28, the user: "you being slowly pushed to the center of the tile for no reason". Scene restpush: walkers
    with no momentum (od_drift Trail, /tg/'s gravity pixel walk) stop between tiles (x 4.33); then a dense obj or mob
    comes into the tile east of it. Film (track xy) at 60 fps: after the stop, with no key, it must not be drawn moving
    (it slid back to its tile's centre at 2 tiles a second)."""
    REST_OUT.mkdir(parents=True, exist_ok=True)
    fails, lines = [], []
    p = Probe("odprobe", timeout=8)
    odh("scene", "restpush", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar, "--cvar", "display.vsync=false")
    try:
        p.wait_ready()
        p.command("setfps 60")
        reply = p.send("track", "bullet", 5000, "xy")
        (REST_OUT / "raw.json").write_text(json.dumps(reply), "utf-8")
        paths = {}
        for row in frame_rows(reply, None):
            for _nid, wx, wy, px, py in row[1:]:
                y = round(wy + py / 32)
                if y in REST_ROWS:
                    paths.setdefault(y, []).append((row[0], wx + px / 32))
        for y, name in REST_ROWS.items():
            res = rest_pushes(paths.get(y, []))
            lines.append(f"{name}: per stop (x, drawn moved after it, ms) {[(s, round(f, 3), round(t)) for s, f, t in res]}")
            if not res:
                fails.append(f"{case}: {name}: no stop filmed")
            for s, f, t in res:
                if f > REST_MAX:
                    fails.append(f"{case}: {name}: at rest at {s}, then drawn {f:.3f} tiles away over {t:.0f} ms with no key")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    for line in lines:
        print(f"  {case}: {line}")
    (REST_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails
