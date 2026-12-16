"""tgcount: counts the engine lights a client has round a /tg/ shuttle before and after it starts to fly (MISC-61),
on a round kept by `tglight.py --keep --docked` (tglight_probe.dm).

    python -I tgcount.py [--shuttle mining] [--eye board|dock] [--looks 0,1] [--speed 2]

Before launch: the game's lit atoms on and round the ship (probe "kinds": light_system, type, place) and the client's
light entities (probe "lights": world place, map, parent) and light layers' sources. The ship launches (od_ship, hand
flight) and drifts north at --speed tiles a second. At 0.3, 1, 2 and 4 s: the client's lights again. A light that was
inside the ship's box before must have moved with the ship; one still at its old world place (same map, under
0.05 tile) is "left behind". Also counted: light entities new in the old box, and layer sources (static light fields)
still in the old box. Output out/tgcount<slot>/<eye>_look<n>.txt; exit 1 when a light is left behind.
"""
import re
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE.parent))
import odh  # noqa: E402
import tground  # noqa: E402
from tglight import Log  # noqa: E402
from probe import Probe  # noqa: E402

OUT = odh.OUT / f"tgcount{odh.SLOT or ''}"
TIMES = (0.3, 1.0, 2.0, 4.0)


def opt(a, name, default):
    return a[a.index(name) + 1] if name in a else default


def parse_lights(lines):
    lights, layers = {}, []
    for ln in lines:
        if ln.startswith("L "):
            kv = dict(re.findall(r"(\w+)=(\S+)", ln))
            uid = int(ln.split()[1])
            wx, wy = (float(v) for v in kv["world"].split(","))
            lights[uid] = {"map": kv["map"], "x": wx, "y": wy, "dyn": kv["dyn"] == "1", "parent": kv["parent"],
                           "grid": kv["grid"], "range": float(kv["range"]), "line": ln}
        elif ln.startswith("Y ") or ln.startswith("M "):
            layers.append(ln)
        elif ln.startswith("E "):
            lights["eyemap"] = re.search(r"eyemap=(\S+)", ln)[1]
    return lights, layers


def mask_in_box(layers, box):
    """Tiles of the box the host level's light mask (od_light_tile) has lit"""
    x1, y1, x2, y2, z = box
    for ln in layers:
        if ln.startswith("M ") and f" z={z} " in ln:
            tiles = [t.split(",") for t in re.search(r"lit=(\S*)", ln)[1].split(";") if t]
            return sum(1 for tx, ty in tiles if x1 <= int(tx) <= x2 and y1 <= int(ty) <= y2)
    return -1


def flight(label, send, out, p, log, box, speed):
    """One launch from the dock with counts; the number of lights left behind"""
    x1, y1, x2, y2, z = box
    out(f"== {label}")
    cmd = send("kinds")
    m = log.wait(rf"kinds {cmd} n=(\d+)", 30)
    for ln in log.lines:
        if ln.startswith(f"kind {cmd} "):
            out("  game " + ln)
    before, layers0 = parse_lights(p.send("lights")["lines"])
    host_map = before.pop("eyemap", None)
    inside = {u: l for u, l in before.items() if l["map"] == host_map
              and x1 - 0.6 <= l["x"] <= x2 + 0.6 and y1 - 0.6 <= l["y"] <= y2 + 0.6}
    left_total = 0
    out(f"before: client lights {len(before)}, in the ship box {len(inside)} "
        f"(static {sum(1 for l in inside.values() if not l['dyn'])}, moving {sum(1 for l in inside.values() if l['dyn'])})")
    for l in inside.values():
        out("  " + l["line"])
    for ln in layers0:
        out("  " + ln[:300])
    mask0 = mask_in_box(layers0, box)
    out(f"before: host light mask lit on {mask0} tiles of the ship box")
    m = send("launch", rx=r"launched ID (.*)", timeout=60)
    out(f"launch: {m[1]}")
    send("drift", 0, speed, rx=r"drifting ID")
    t0 = time.time()
    for t in TIMES:
        time.sleep(max(0.0, t0 + t - time.time()))
        now, layers = parse_lights(p.send("lights")["lines"])
        now.pop("eyemap", None)
        left, moved, gone = [], [], []
        for u, l in inside.items():
            if u not in now:
                gone.append(u)
                continue
            c = now[u]
            if c["map"] == l["map"] and abs(c["x"] - l["x"]) < 0.05 and abs(c["y"] - l["y"]) < 0.05:
                left.append(c)
            else:
                moved.append((u, c["x"] - l["x"], c["y"] - l["y"]))
        new_in_box = [c for u, c in now.items() if u not in before and c["map"] == host_map
                      and x1 - 0.6 <= c["x"] <= x2 + 0.6 and y1 - 0.6 <= c["y"] <= y2 + 0.6] if inside else []
        mask = mask_in_box(layers, box)
        out(f"t={t}s: moved {len(moved)}, left behind {len(left)}, gone {len(gone)}, new in the old box {len(new_in_box)}, "
            f"host light mask still lit on {mask} tiles of the old box")
        left_total += max(0, mask)
        for c in left + new_in_box:
            out("  LEFT " + c["line"])
        if moved:
            dx = sorted(d[1] for d in moved)
            dy = sorted(d[2] for d in moved)
            out(f"  moved by x {dx[0]:.2f}..{dx[-1]:.2f}, y {dy[0]:.2f}..{dy[-1]:.2f}")
        for ln in layers:
            if f" z={z} " not in ln:
                continue  # other layers' sources are in their own grid's tiles
            src = re.search(r"src=(\S*)", ln)
            tiles = [s for s in (src[1].split(";") if src else []) if s]
            stale = [s for s in tiles if not s.endswith("c")
                     and x1 <= int(s.split(",")[0]) <= x2 and y1 <= int(s.split(",")[1].rstrip("c")) <= y2]
            if stale:
                out(f"  layer sources still in the old box: {stale} :: {ln[:120]}")
        left_total += len(left) + len(new_in_box)
    return left_total


def main(a):
    OUT.mkdir(parents=True, exist_ok=True)
    work = tground.OUT / f"light_world_{Path(opt(a, '--game', r'E:/GithubRepos/_agent-copies/tg-multiz')).name}"
    log = Log(odh.OUT / "od_server.log")
    p = Probe("odprobe", timeout=10)
    eye = opt(a, "--eye", "board")
    speed = float(opt(a, "--speed", 2))
    n = [int(time.time()) % 100000]
    report, left_total = [], 0

    def send(*args, rx=None, timeout=60):
        n[0] += 1
        (work / "odl_cmd.txt").write_text(f"{n[0]} {' '.join(map(str, args))}", "utf-8")
        if rx:
            return log.wait(rx.replace("ID", str(n[0])), timeout)
        return n[0]

    def out(line):
        report.append(line)
        print(line, flush=True)

    log.poll()
    log.lines.clear()
    m = send("use", opt(a, "--shuttle", "mining"), rx=r"using ID ok=1 .*box=\[(\d+),(\d+),(\d+),(\d+),(\d+)\]")
    box = tuple(int(v) for v in m.groups())
    out(f"ship box {box[0]},{box[1]}-{box[2]},{box[3]} z{box[4]}")
    p.set_cvar("opendream.engine_lighting", "true")
    if eye == "board":
        send("board", rx=r"boarded ID .*")
        send("flashlight", rx=r"flashlight ID .*")
    for look in opt(a, "--looks", "0").split(","):
        p.set_cvar("opendream.light_look", look)
    time.sleep(2)  # light states of the board and the flashlight arrive; no single condition
    left_total += flight("first launch (docked at round start)", send, out, p, log, box, speed)
    send("drift", 0, 0, rx=r"drifting ID")
    m = send("redock", rx=r"redocked ID (.*)", timeout=60)
    out(f"redock: {m[1]}")
    time.sleep(2)  # the dock's relight runs on tg's next lighting fires
    left_total += flight("second launch (after a hand dock)", send, out, p, log, box, speed)
    send("drift", 0, 0, rx=r"drifting ID")
    (OUT / f"{eye}_look{opt(a, '--looks', '0')}.txt").write_text("\n".join(report) + "\n", "utf-8")
    print(f"tgcount: {'FAIL' if left_total else 'OK'} {left_total} light(s) left behind", flush=True)
    return 1 if left_total else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
