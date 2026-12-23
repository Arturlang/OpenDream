"""tghall: station hallways with engine lighting on /tg/, in pictures (LIGHT-73), on tground's round.

    python -I tghall.py [--game DIR] [--keep] [--attach] [--spots N] [--area TEXT]

tghall_probe.dm puts the player by fire alarms of hallways (whose area type has TEXT in it). At each spot, the hallway's lights on and off: the tg look and
the Cast shadows look with Walls fade off and on. Prints the GPU and map time a frame of each. Frames in
out/tghall<slot>/. Checks nothing: a person looks at the frames.
"""
import sys
import time
from pathlib import Path

import numpy as np
from PIL import Image

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE.parent / "regress"), str(HERE.parent), str(HERE)]
import tground  # noqa: E402
import odh  # noqa: E402
import tgdrift  # noqa: E402
import tglight  # noqa: E402
from probe import Probe  # noqa: E402
from light_cases import settled  # noqa: E402

OUT = odh.OUT / f"tghall{odh.SLOT or ''}"
LOOKS = (("tg", "0", "false"), ("cast", "1", "false"), ("cast_fade", "1", "true"))


def main(a):
    game = Path(tground.opt(a, "--game", r"E:\GithubRepos\_agent-copies\tg-shuttles")).resolve()
    if any(game == f.resolve() for f in tground.FORBIDDEN):
        raise SystemExit(f"{game} is the user's own checkout: use a copy")
    OUT.mkdir(parents=True, exist_ok=True)
    tground.WORK = tground.OUT / f"hall_world_{game.name}"
    p = Probe("odprobe", timeout=15)
    log = tglight.Log(odh.OUT / "od_server.log")
    work = tground.WORK
    if "--attach" not in a:
        tground.make_work(game, extra=("tghall_probe.dm",))
        dme = tground.DME
        fresh, why, record = odh.od_fresh(work / dme, ["CBT"])
        if not fresh:
            print(f"compiling {dme} ({why})...", flush=True)
            if odh.cmd_compile_od([str(work), dme, "-D", "CBT"]) or not (work / dme).with_suffix(".json").exists():
                raise SystemExit("tghall: FAIL OD compile failed")
            record()
        if "--compile" in a:
            return 0
        if tgdrift.free_gb() < 6:
            raise SystemExit("tghall: under 6 GB free: /tg/ not started")
        (work / "odl_cmd.txt").unlink(missing_ok=True)
        odh.cmd_stop(["od"])
        odh.cmd_od_server([str(work), "--json", (work / dme).with_suffix(".json").name, "--wait", "-> Ready"])
        log.pos = 0
        odh.cmd_od_client([str(work), "--no-wait", "--cvar", p.cvar, "--cvar", "display.vsync=false",
                           "--cvar", "display.width=1700", "--cvar", "display.height=1000"])
    log.pos = 0
    alive = lambda: odh.alive(odh.load().get("od_server"))  # noqa: E731
    n = [int(time.time()) % 100000]

    def send(*args):
        n[0] += 1
        (work / "odl_cmd.txt").write_text(f"{n[0]} {' '.join(map(str, args))}", "utf-8")
        return n[0]

    try:
        if "--attach" not in a:
            m = log.wait(r"(ready|FAIL) (.*)", 1500, alive)
            if m[1] == "FAIL":
                raise SystemExit(f"tghall: FAIL {m[2]}")
            print(f"  ready: {m[2]}", flush=True)
        p.wait_ready()
        for name, value in (("opendream.engine_lighting", "true"), ("opendream.light_anim", "false"),
                            ("opendream.sight_picture", "false")):
            p.set_cvar(name, value)
        i = send("alarms")
        log.wait(rf"alarms {i} (\d+)", 30)
        alarms = [ln.split() for ln in log.lines if ln.startswith("alarm ")]
        seen, spots = set(), []
        for _, x, y, z, area in alarms:
            if area not in seen and tground.opt(a, "--area", "") in area:
                seen.add(area)
                spots.append((x, y, z, area))
        print(f"  {len(alarms)} alarms, {len(spots)} areas", flush=True)
        for k, (x, y, z, area) in enumerate(spots[:int(tground.opt(a, "--spots", "4"))]):
            i = send("go", x, y, z)
            log.wait(rf"at {i}", 30)
            for lights in (1, 0):
                i = send("lights", lights)
                log.wait(rf"lights {i} (\d+)", 30)
                time.sleep(1.5)  # tg's lighting fires, then the client gets the light states
                for name, look, fade in LOOKS:
                    p.set_cvar("opendream.light_look", look)
                    p.set_cvar("opendream.light_wall_fade", fade)
                    time.sleep(0.3)
                    p.set_cvar("opendream.perf_display", "2")
                    s0 = p.send("loopstats")
                    time.sleep(1)
                    s1 = p.send("loopstats")
                    p.set_cvar("opendream.perf_display", "0")
                    time.sleep(0.2)
                    img = settled(p, 2)
                    label = f"{k}_{area.rsplit('/', 1)[-1]}_{'lit' if lights else 'dark'}_{name}"
                    if img is not None:
                        Image.fromarray(img.astype(np.uint8)).save(OUT / f"{label}.png")
                    frames = max(s1["frames"] - s0["frames"], 1)
                    gpu = (s1["gpu_ms"] - s0["gpu_ms"]) / max(s1["gpu_frames"] - s0["gpu_frames"], 1)
                    print(f"  {label} at {x},{y},{z}: frames {frames}, GPU {gpu:.2f} ms, map "
                          f"{(s1['map_ms'] - s0['map_ms']) / frames:.2f} ms a frame, lights "
                          f"{p.send('status').get('lights14')}", flush=True)
        return 0
    finally:
        if "--keep" not in a:
            odh.cmd_stop(["od"])


if __name__ == "__main__":
    import runcap
    if hasattr(runcap, "start"):
        runcap.start("tghall")
    sys.exit(main(sys.argv[1:]))
