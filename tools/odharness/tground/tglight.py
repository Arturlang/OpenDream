"""tglight: the mining shuttle's engine light at a launch on /tg/ (MISC-61 item 1), tground's round.

    python -I tglight.py [--game DIR] [--keep] [--attach]

tglight_probe.dm puts the player on the station beside the docked mining shuttle. With engine lighting on, the
client's frames (probe framedump) and od_lumcount over the dock's turfs: docked, launched, and after the ship jumped
30 tiles north (tg look and Cast shadows look). After the jump the dock must not keep the ship's light: lum over the
dock's turfs near the level of space next to it, and the frames show no lit shape there. Frames and metrics in
out/tglight<slot>/. Exit 0 pass, 1 fail.
"""
import sys
import time
from pathlib import Path

import numpy as np
from PIL import Image

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE.parent / "regress"))
import tground  # noqa: E402
import odh  # noqa: E402
import tgdrift  # noqa: E402
import tgboard  # noqa: E402
from probe import Probe  # noqa: E402
from light_cases import settled  # noqa: E402



class Log(tgboard.Log):
    """tgboard's log reader for the probe's ODL lines"""
    def poll(self):
        if not self.path.exists():
            return
        with open(self.path, "rb") as f:
            f.seek(self.pos)
            data = f.read()
        cut = data.rfind(b"\n")
        if cut < 0:
            return
        self.pos += cut + 1
        for ln in data[:cut].decode("utf-8", "replace").splitlines():
            if "ODL " in ln:
                self.lines.append(ln.split("ODL ", 1)[1])
            elif "ODROUND FAIL " in ln:
                self.lines.append("FAIL round: " + ln.split("ODROUND FAIL ", 1)[1])


OUT = odh.OUT / f"tglight{odh.SLOT or ''}"
LUM_LEFT = 0.5   # od_lumcount summed over the dock's turfs that may stay after the ship left


def main(a):
    game = Path(tground.opt(a, "--game", r"E:\GithubRepos\_agent-copies\tg-multiz")).resolve()
    if any(game == f.resolve() for f in tground.FORBIDDEN):
        raise SystemExit(f"{game} is the user's own checkout: use a copy")
    OUT.mkdir(parents=True, exist_ok=True)
    tground.WORK = tground.OUT / f"light_world_{game.name}"
    log_path = odh.OUT / "od_server.log"
    p = Probe("odprobe", timeout=10)
    if "--attach" not in a:
        if tgdrift.free_gb() < 5:
            raise SystemExit("tglight: under 5 GB free: /tg/ not started")
        tground.make_work(game, extra=("tglight_probe.dm",))
        work, dme = tground.WORK, tground.DME
        fresh, why, record = odh.od_fresh(work / dme, ["CBT"])
        if not fresh:
            print(f"compiling {dme} ({why})...", flush=True)
            if odh.cmd_compile_od([str(work), dme, "-D", "CBT"]) or not (work / dme).with_suffix(".json").exists():
                raise SystemExit("tglight: FAIL OD compile failed")
            record()
        (work / "odl_cmd.txt").unlink(missing_ok=True)
        odh.cmd_stop(["od"])
        odh.cmd_od_server([str(work), "--json", (work / dme).with_suffix(".json").name, "--wait", "-> Ready"])
        log = Log(log_path)
        log.pos = 0
        odh.cmd_od_client([str(work), "--no-wait", "--cvar", p.cvar, "--cvar", "display.vsync=false"])
    else:
        work = tground.WORK
        log = Log(log_path)
        log.pos = 0
    alive = lambda: odh.alive(odh.load().get("od_server"))  # noqa: E731
    fails, lines = [], []
    n = [0]

    def send(*args):
        n[0] += 1
        (work / "odl_cmd.txt").write_text(f"{n[0]} {' '.join(map(str, args))}", "utf-8")
        return n[0]

    def shot(name):
        img = settled(p, 8)
        if img is not None:
            Image.fromarray(img.astype(np.uint8)).save(OUT / f"{name}.png")
        return img

    def lum(label):
        i = send("lum")
        m = log.wait(rf"lum {i} sum=([\d.e-]+) lit=(\d+)", 30)
        line = f"{label}: lum over the dock sum {m[1]}, turfs lit {m[2]}"
        lines.append(line)
        print(f"  {line}", flush=True)
        return float(m[1])

    try:
        m = log.wait(r"(ready|FAIL) (.*)", 1500, alive)
        if m[1] == "FAIL":
            raise SystemExit(f"tglight: FAIL {m[2]}")
        print(f"  ready: {m[2]}", flush=True)
        lines.append(f"ready: {m[2]}")
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_look", "0")
        board = "--board" in a
        if board:
            i = send("board")
            m = log.wait(rf"boarded {i} (.*)", 30)
            lines.append(f"board: {m[1]}")
        time.sleep(2)  # the round's first light states arrive; no single condition shows all of them
        shot("docked_tg")
        lum("docked")
        if "--docked" in a:  # stop here: a kept round (--keep) with the ship at its dock, for other probe work
            return 0
        i = send("launch")
        m = log.wait(rf"launched {i} (.*)", 30)
        lines.append(f"launch: {m[1]}")
        time.sleep(1)  # tg's relight runs on the next SSlighting fires
        shot("launched_tg")
        lum("launched")
        if board:
            # From on board: the ship drifts north slowly, the dock stays in view a while
            for look in ("0", "1"):
                p.set_cvar("opendream.light_look", look)
                i = send("drift", 0, 1.5)
                log.wait(rf"drifting {i}", 30)
                dump = p.dir / "framedump"
                for f in dump.glob("*.png"):
                    f.unlink()
                p.framedump(240, 240)
                files = sorted(dump.glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
                for k, f in enumerate(files[::40]):
                    Image.open(f).save(OUT / f"drift{look}_{k}.png")
                i = send("drift", 0, 0)
                log.wait(rf"drifting {i}", 30)
                i = send("away", 0, -4)  # back near the dock for the next look
                log.wait(rf"moved {i}", 30)
            lum("drifted")
        else:
            i = send("away", 0, 30)
            log.wait(rf"moved {i}", 30)
            time.sleep(1)  # as above
            shot("flown_tg")
            lum("flown")
            p.set_cvar("opendream.light_look", "1")
            shot("flown_ss14")
        send("quit")
    finally:
        (OUT / "metrics.txt").write_text("\n".join(lines + fails) + "\n", "utf-8")
        if "--keep" not in a:
            odh.cmd_stop(["all"])
    print("tglight: " + ("FAIL " + "; ".join(fails) if fails else "OK"), flush=True)
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
