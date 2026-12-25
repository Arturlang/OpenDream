"""Client case driftlag (scenes/driftlag): drift bodies on a server with slow ticks. The user, drifting in space at 40 %
time dilation: "you will jump back a bit and that's not acceptable".

Films (probe track bullet, client fps 60): a fast server, every tick at 167 % (40 % dilation), uneven ticks (30-300 %).
Per row the largest step back of the drawn place against its motion (px). None may be over MAX_BACK.
Numbers: out/driftlag/metrics.txt. DRIFTLAG_DEBUG=1: cvar opendream.drift_debug.
"""
import json
import os
import time
from pathlib import Path

OUT = Path(__file__).resolve().parent.parent / "out" / "driftlag"
ROWS = {2: "drift 2 t/s, stops", 4: "walks, let go", 6: "walk into a drift", 8: "drift 6 t/s stopped at a tile",
        10: "drift 20 t/s stopped at a tile", 12: "walk into a wall", 14: "push off into a drift", 18: "along a wall"}
LOADS = (("fast server", 0, 0), ("40 % dilation", 167, 167), ("uneven ticks", 30, 300))
FILM_MS = 14000
MAX_BACK = 0.5  # px


def paths(reply):
    """{row y: [(ms, x, y)]}, by entity (a row can leave its y)"""
    ents = {}
    times = reply.get("times", [])
    for i, row in enumerate(reply["rows"]):
        t = times[i][2] if i < len(times) and len(times[i]) > 2 else row[0]
        for nid, wx, wy, px, py in row[1:]:
            ents.setdefault(nid, []).append((t, wx + px / 32, wy + py / 32))
    out = {}
    for pts in ents.values():
        out[round(min(p[2] for p in pts))] = pts
    return out


def steps_back(pts):
    """(largest step back px, how many over MAX_BACK, where, frames moved)"""
    worst, count, where, moved = 0.0, 0, None, 0
    for (_t0, x0, y0), (t1, x1, y1) in zip(pts, pts[1:]):
        dx, dy = x1 - x0, y1 - y0
        if dx < -2.5:  # put back at the start
            continue
        moved += dx > 1e-4
        back = max(-dx, -dy) * 32
        count += back > MAX_BACK
        if back > worst:
            worst, where = back, (round(x1, 2), round(y1, 2), round(t1))
    return worst, count, where, moved


def run_driftlag(case, golden, odh, Probe, ProbeError):
    OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=FILM_MS / 1000 + 10)
    odh("scene", "driftlag", 480, 400, "--od-only", "--wait", 0, "--cvar", p.cvar, "--cvar", "display.vsync=false")
    fails, lines = [], []
    try:
        p.wait_ready()
        p.set_cvar("opendream.drift_debug", "true" if os.environ.get("DRIFTLAG_DEBUG") else "false")
        p.command("setfps 60")
        for label, least, most in LOADS:
            p.command(f"load {least} {most}")
            time.sleep(1.5)
            reply = p.send("track", "bullet", FILM_MS, "xy")
            (OUT / f"raw_{label.replace(' ', '_').replace('%', 'pc')}.json").write_text(json.dumps(reply), "utf-8")
            got = paths(reply)
            for y, name in ROWS.items():
                if y not in got:
                    fails.append(f"{case}: {label}: {name}: not seen")
                    continue
                worst, count, where, moved = steps_back(got[y])
                lines.append(f"{label}: {name}: largest step back {worst:.2f} px, {count} steps back at {where}, {moved} frames moved")
                if moved < 30:
                    fails.append(f"{case}: {label}: {name}: it moved in {moved} frames only")
                if worst > MAX_BACK:
                    fails.append(f"{case}: {label}: {name}: drawn {worst:.2f} px back ({count} times)")
        p.command("load 0 0")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    for line in lines:
        print(f"  {case}: {line}")
    (OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails
