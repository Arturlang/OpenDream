"""Bullet paths on OD through the test probe (scenes/projectile running with the probe cvar).

  python -I probe_paths.py [seconds] [--verbose]

Per bullet: sprite places each frame the probe saw; largest distance from the line start-end, moves backwards,
and the longest time it stood still while flying. Prints JSON.
"""
import json, math, os, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", ".."))
from probe import Probe  # noqa: E402


def stats(pts):
    (t0, x0, y0), (t1, x1, y1) = pts[0], pts[-1]
    dx, dy = x1 - x0, y1 - y0
    length = math.hypot(dx, dy) or 1
    off = max(abs((x - x0) * dy - (y - y0) * dx) / length for _, x, y in pts)
    back = sum(1 for (_, xa, ya), (_, xb, yb) in zip(pts, pts[1:]) if ((xb - xa) * dx + (yb - ya) * dy) / length < -1)
    return {"n": len(pts), "length": round(length), "angle": round(math.degrees(math.atan2(dx, -dy))),
            "max_off_line": round(off, 1), "steps_back": back}


def sample(p, seconds):
    paths = {}
    t_end = time.time() + seconds
    while time.time() < t_end:
        t = time.time()
        for s in p.screen()["sprites"]:
            if s.get("icon_state") == "bullet":
                c = (s["x"] + s["w"] / 2, s["y"] + s["h"] / 2)
                pts = paths.setdefault(s["entity"], [])
                if not pts or pts[-1][1:] != c:
                    pts.append((t, *c))
        time.sleep(0.005)
    return paths


def main():
    seconds = float(sys.argv[1]) if len(sys.argv) > 1 and not sys.argv[1].startswith("-") else 3
    p = Probe("odprobe")
    p.wait_ready()
    paths = sample(p, seconds)
    res = {}
    for e, pts in paths.items():
        if len(pts) >= 4:
            res[e] = stats(pts)
            if "--verbose" in sys.argv:
                print(e, [(round(x), round(y)) for _, x, y in pts])
    print(json.dumps(res, indent=1))


if __name__ == "__main__":
    main()
