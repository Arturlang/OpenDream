"""tgtrip: films a console shuttle trip from on board with engine lighting (MISC-61), on a round kept by
`tglight.py --keep --docked` (tglight_probe.dm).

    python -I tgtrip.py [--shuttle mining] [--to DOCK] [--looks 0,1] [--cameras 1,0] [--frames 600]

Per trip (one per look/camera pair, there and back in turn): the player boards; a frame before; the console jump
(tg's timed request, ignition, transit, arrival) filmed by the client probe (framedump, changed frames only) until
the probe says "arrived", and a few seconds more; a frame after; the player walks off through the airlock (filmed) and
back on (filmed). Frames and a contact sheet per part in out/tgtrip<slot>/<trip>/; log.txt has the probe's lines.
The checks are by eye for now (sheets); the script prints the frame counts and times.
"""
import shutil
import sys
import time
from pathlib import Path

import numpy as np
from PIL import Image

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE.parent / "regress"))
import odh  # noqa: E402
import tground  # noqa: E402
from tglight import Log  # noqa: E402
from probe import Probe  # noqa: E402
from light_cases import settled  # noqa: E402

OUT = odh.OUT / f"tgtrip{odh.SLOT or ''}"


def opt(a, name, default):
    return a[a.index(name) + 1] if name in a else default


def sheet(files, path, every=1, cols=6, width=320):
    files = files[::every]
    if not files:
        return
    ims = [Image.open(f).convert("RGB") for f in files]
    w = width
    h = int(ims[0].height * w / ims[0].width)
    rows = (len(ims) + cols - 1) // cols
    out = Image.new("RGB", (cols * w, rows * h))
    for i, im in enumerate(ims):
        out.paste(im.resize((w, h)), ((i % cols) * w, (i // cols) * h))
    out.save(path)


def main(a):
    OUT.mkdir(parents=True, exist_ok=True)
    work = tground.OUT / f"light_world_{Path(opt(a, '--game', r'E:/GithubRepos/_agent-copies/tg-multiz')).name}"
    log = Log(odh.OUT / "od_server.log")
    p = Probe("odprobe", timeout=10)
    frames = int(opt(a, "--frames", 600))
    looks = opt(a, "--looks", "0,1").split(",")
    cameras = opt(a, "--cameras", "1,0").split(",")
    n = [int(time.time()) % 100000]
    lines = []

    def send(*args, rx=None, timeout=60):
        n[0] += 1
        (work / "odl_cmd.txt").write_text(f"{n[0]} {' '.join(map(str, args))}", "utf-8")
        if rx:
            m = log.wait(rx.replace("ID", str(n[0])), timeout)
            lines.append(m.string)
            print(f"  {m.string}", flush=True)
            return m
        return n[0]

    def film(folder, count, until_rx=None, cmd_id=None):
        """Frames into folder until the log line (or count frames once)"""
        folder.mkdir(parents=True, exist_ok=True)
        dump = p.dir / "framedump"
        kept = []
        for part in range(40):
            for f in dump.glob("*.png"):
                f.unlink()
            p.framedump(count, count)
            for f in sorted(dump.glob("*.png"), key=lambda f: int(f.stem.split("_")[0])):
                target = folder / f"{part:02d}_{f.name}"
                shutil.move(str(f), str(target))
                kept.append(target)
            if until_rx is None:
                break
            log.poll()
            if any(l.startswith(until_rx.replace("ID", str(cmd_id))) for l in log.lines):
                break
        return kept

    def one():
        dump = p.dir / "framedump"
        for f in dump.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
        fs = sorted(dump.glob("*.png"))
        return np.asarray(Image.open(fs[-1]).convert("RGB")).astype(np.int16) if fs else None

    def quick(folder, label):
        """As compare, one frame each (in transit there is no time to wait for settled frames)"""
        on = one()
        p.set_cvar("opendream.engine_lighting", "false")
        time.sleep(0.3)
        off = one()
        p.set_cvar("opendream.engine_lighting", "true")
        time.sleep(0.3)
        on2 = one()
        for img, n in ((on, "engine"), (off, "tg"), (on2, "engine2")):
            if img is not None:
                Image.fromarray(img.astype(np.uint8)).save(folder / f"{label}_{n}.png")

    def compare(folder, label):
        """The frame with engine lighting on and off (tg's lighting objects): where the two differ much"""
        on = settled(p, 6)
        # The light with every tile scanned again each frame: a stale opacity scan shows as a difference
        p.set_cvar("opendream.engine_light_always_scan", "true")
        time.sleep(0.5)
        scan = settled(p, 6)
        p.set_cvar("opendream.engine_light_always_scan", "false")
        if scan is not None:
            Image.fromarray(scan.astype(np.uint8)).save(folder / f"{label}_scan.png")
            ds = np.abs(scan.mean(axis=2) - on.mean(axis=2))
            lines.append(f"{label}: engine rescanned differs 30+ in {int((ds > 30).sum())} px")
            print(f"  {lines[-1]}", flush=True)
        p.set_cvar("opendream.engine_lighting", "false")
        time.sleep(0.5)
        off = settled(p, 6)
        p.set_cvar("opendream.engine_lighting", "true")
        time.sleep(0.5)
        settled(p, 6)
        if on is None or off is None:
            return
        Image.fromarray(on.astype(np.uint8)).save(folder / f"{label}_engine.png")
        Image.fromarray(off.astype(np.uint8)).save(folder / f"{label}_tg.png")
        d = on.mean(axis=2) - off.mean(axis=2)
        dif = np.zeros(on.shape, np.uint8)
        dif[..., 0] = np.clip(d * 3, 0, 255)
        dif[..., 2] = np.clip(-d * 3, 0, 255)
        Image.fromarray(dif).save(folder / f"{label}_diff.png")
        line = f"{label}: engine - tg mean {d.mean():.2f}, px brighter by 30+ {int((d > 30).sum())}, darker by 30+ {int((d < -30).sum())}"
        lines.append(line)
        print(f"  {line}", flush=True)

    log.poll()
    log.lines.clear()
    shuttle = opt(a, "--shuttle", "mining")
    send("use", shuttle, rx=r"using ID .*")
    m = send("docks", rx=r"docks ID (.*)")
    home = log.wait(r"using \d+ ok=1 .* docked=(\S+)", 5)[1]
    docks = [d.split("@")[0] for d in m[1].split(",") if d]
    there = opt(a, "--to", "whiteship_home" if "whiteship_home" in docks else next((d for d in docks if d != home), None))
    if not there:
        raise SystemExit(f"tgtrip: no dock for {shuttle} (home {home}, docks {docks})")
    p.set_cvar("opendream.engine_lighting", "true")
    trip = 0
    dest = there
    for look in looks:
        for camera in cameras:
            name = f"t{trip}_{shuttle}_look{look}_cam{camera}_to_{dest}"
            folder = OUT / name
            shutil.rmtree(folder, ignore_errors=True)  # frames of an older run would mix into the film
            folder.mkdir(parents=True, exist_ok=True)
            p.set_cvar("opendream.light_look", look)
            p.set_cvar("opendream.shuttle_camera", camera)
            send("board", rx=r"boarded ID .*")
            time.sleep(1.5)  # the board's glide and light states settle; nothing to wait on
            img = settled(p, 6)
            Image.fromarray(img.astype(np.uint8)).save(folder / "before.png")
            compare(folder, "before")
            cmd = send("jump", dest)
            # One dump from the request through ignition, transit and arrival (no gap between dumps there)
            kept = film(folder / "jump", int(opt(a, "--jump-frames", 2000)))
            kept += film(folder / "jump2", frames, until_rx="arrived ID", cmd_id=cmd)
            m = log.wait(rf"arrived {cmd} (.*)", 120)
            lines.append(m.string)
            print(f"  {name}: {m.string} ({len(kept)} frames kept)", flush=True)
            kept += film(folder / "after", 180)
            img = settled(p, 6)
            Image.fromarray(img.astype(np.uint8)).save(folder / "after.png")
            compare(folder, "after")
            sheet(kept, folder / "sheet_jump.png", every=max(1, len(kept) // 36))
            cmd = send("exit")
            out = film(folder / "exit", 240, until_rx="exited ID", cmd_id=cmd)
            m = log.wait(rf"exited {cmd} (.*)", 60)
            lines.append(m.string)
            compare(folder, "exited")
            cmd = send("enter")
            out += film(folder / "enter", 240, until_rx="entered ID", cmd_id=cmd)
            m = log.wait(rf"entered {cmd} (.*)", 60)
            lines.append(m.string)
            sheet(out, folder / "sheet_walk.png", every=max(1, len(out) // 24))
            print(f"  {name}: walk {len(out)} frames kept", flush=True)
            (folder / "log.txt").write_text("\n".join(lines) + "\n", "utf-8")
            lines.clear()
            dest = home if dest == there else there
            trip += 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
