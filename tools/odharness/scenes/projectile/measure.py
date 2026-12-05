"""Bullet paths in a film of scenes/projectile (odh.py film <engine> <ms> <name> --scene).

  python -I measure.py <film dir> [--verbose]

Each frame: the magenta bar's centre of each bullet (blobs). A bullet on the 60 degree path moves right and up, on
the 120 degree path right and down. Per path: largest distance from the straight line through the starts, and the
speed (px per second along the path) between frames, median and spread. Prints JSON.
"""
import json, math, os, statistics, sys
from PIL import Image


def blobs(img):
    w, h = img.size
    px = img.load()
    pts = [(x, y) for y in range(h) for x in range(w) if px[x, y][0] > 200 and px[x, y][1] < 60 and px[x, y][2] > 200]
    groups = []
    for p in pts:
        for g in groups:
            if abs(g[-1][0] - p[0]) + abs(g[-1][1] - p[1]) < 40 or any(abs(q[0] - p[0]) + abs(q[1] - p[1]) < 6 for q in g[-20:]):
                g.append(p)
                break
        else:
            groups.append([p])
    return [(sum(q[0] for q in g) / len(g), sum(q[1] for q in g) / len(g), len(g)) for g in groups if len(g) >= 4]


def frames(folder):
    out = []
    for f in sorted(os.listdir(folder), key=lambda n: int(n.split(".")[0]) if n.split(".")[0].isdigit() else 0):
        if f.endswith(".png") and f.split(".")[0].isdigit():
            out.append((int(f.split(".")[0]), blobs(Image.open(os.path.join(folder, f)).convert("RGB"))))
    return out


def track(fr):
    """Each frame's blobs joined to flights: a flight's next point is near its last one and further along."""
    flights = []
    for t, bs in fr:
        for x, y, n in bs:
            down = None
            for fl in flights:
                lt, lx, ly = fl["pts"][-1]
                if t - lt <= 120 and 0 <= x - lx <= 60 and abs(y - ly) <= 60 and fl["live"]:
                    if (fl["dir"] is None) or (fl["dir"] == (1 if y >= ly else -1)) or abs(y - ly) < 2:
                        down = fl
                        break
            if down is None:
                flights.append({"pts": [(t, x, y)], "dir": None, "live": True})
            else:
                lt, lx, ly = down["pts"][-1]
                if down["dir"] is None and abs(y - ly) >= 2:
                    down["dir"] = 1 if y > ly else -1
                down["pts"].append((t, x, y))
    return [f for f in flights if len(f["pts"]) >= 5]


def path_stats(pts):
    (t0, x0, y0), (t1, x1, y1) = pts[0], pts[-1]
    dx, dy = x1 - x0, y1 - y0
    length = math.hypot(dx, dy) or 1
    off = max(abs((x - x0) * dy - (y - y0) * dx) / length for _, x, y in pts)
    back = 0
    speeds = []
    for (ta, xa, ya), (tb, xb, yb) in zip(pts, pts[1:]):
        along = ((xb - xa) * dx + (yb - ya) * dy) / length
        if along < -1:
            back += 1
        if tb > ta:
            speeds.append(along / (tb - ta) * 1000)
    return {"frames": len(pts), "length": round(length), "angle": round(math.degrees(math.atan2(dx, -dy))),
            "max_off_line": round(off, 1), "steps_back": back,
            "speed_median": round(statistics.median(speeds)) if speeds else 0,
            "speed_min": round(min(speeds)) if speeds else 0, "speed_max": round(max(speeds)) if speeds else 0}


def main():
    folder = sys.argv[1]
    fl = track(frames(folder))
    res = [path_stats(f["pts"]) for f in fl]
    if "--verbose" in sys.argv:
        for f in fl:
            print([(t, round(x), round(y)) for t, x, y in f["pts"]])
    print(json.dumps(res, indent=1))


if __name__ == "__main__":
    main()
