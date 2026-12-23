"""shiplight: in a /tg/ round on a stacked map, a shuttle launched by hand from a lower deck is still drawn for a viewer on
board. The share of bright map pixels in flight must stay near the docked one (black before: tg's planes of the old deck).

    python -I shiplight.py --game DIR [--map map_config.json] [--keep]

--map: a map config, copied to the game copy's data/next_map.json (a stacked map: NebulaStation). 4-6 minutes. Frames and
the server log in out/shiplight<slot>/. Exit 0 pass, 1 fail. Take the /tg/ round lock first.
"""
import re
import shutil
import sys
import time
from pathlib import Path

sys.path[:0] = [str(Path(__file__).resolve().parent), str(Path(__file__).resolve().parent.parent)]
import tground  # noqa: E402
from tground import odh  # noqa: E402
from probe import Probe  # noqa: E402

KEEP_SHARE = 0.7  # of the docked share
OUT = odh.OUT / f"shiplight{odh.SLOT or ''}"
CVARS = ("opendream.engine_lighting=true", "opendream.sight_picture=true", "opendream.sight_hidden_on=false")


def wait(rx, secs):
    log, end = odh.OUT / "od_server.log", time.time() + secs
    while time.time() < end:
        m = re.search(rx, log.read_text("utf-8", "replace") if log.exists() else "")
        if m:
            return m
        if not odh.alive(odh.load().get("od_server")):
            raise SystemExit("shiplight: FAIL server exited")
        time.sleep(0.2)
    raise SystemExit(f"shiplight: FAIL no '{rx}' in {secs} s")


def cmd(words):
    cid = f"c{time.time_ns()}"
    (tground.WORK / "odv_cmd.txt").write_text(f"{cid} {words}", "utf-8")
    text = wait(rf"ODV done {cid} (.*)", 60)[1]
    print(f"  {words}: {text}", flush=True)
    return text


def shot(p, name):
    """A window frame as out/<name>.png, and the share of its map pixels over 60 of 255"""
    from PIL import Image
    folder = p.dir / "framedump"
    for f in folder.glob("*.png"):
        f.unlink()
    p.framedump(1, 1)
    file = sorted(folder.glob("*.png"))[-1]
    shutil.copy(file, OUT / f"{name}.png")
    grey = Image.open(file).convert("L")
    counts = grey.crop((0, 0, grey.width * 340 // 640, grey.height)).histogram()
    return sum(counts[60:]) / sum(counts)


def start(game, map_config=None):
    """The round with shiplight_probe.dm, to the player's spawn; the client's probe"""
    if any(game == f.resolve() for f in tground.FORBIDDEN):
        raise SystemExit(f"{game} is the user's own checkout: use a copy (README.md)")
    if map_config:
        (game / "data").mkdir(exist_ok=True)
        shutil.copy(map_config, game / "data" / "next_map.json")
    OUT.mkdir(parents=True, exist_ok=True)
    tground.WORK = tground.OUT / f"world_{game.name}"
    tground.make_work(game, extra=("shiplight_probe.dm",))
    work, dme = tground.WORK, tground.DME
    fresh, why, record = odh.od_fresh(work / dme, ["CBT"])
    if not fresh:
        print(f"compiling ({why})", flush=True)
        if odh.cmd_compile_od([str(work), dme, "-D", "CBT"]):
            raise SystemExit("shiplight: FAIL compile")
        record()
    odh.cmd_stop(["od"])
    (work / "odv_cmd.txt").unlink(missing_ok=True)
    odh.cmd_od_server([str(work), "--json", Path(dme).with_suffix(".json").name, "--wait", "-> Ready"])
    p = Probe("odprobe", timeout=20)
    odh.cmd_od_client([str(work), "--no-wait", "--cvar", p.cvar, *sum((["--cvar", c] for c in CVARS), [])])
    print("  " + wait(r"ODV ready.*", 480)[0], flush=True)
    time.sleep(12)  # the lobby picture fades
    return p


def main(a):
    game = Path(tground.opt(a, "--game", str(tground.DEFAULT_GAME))).resolve()
    try:
        p = start(game, tground.opt(a, "--map"))
        ship = cmd("lower")
        if ship == "none":
            print("shiplight: FAIL no shuttle on a deck with another above it (use --map)")
            return 1
        cmd(f"board {ship}")
        time.sleep(2)
        docked = shot(p, "docked")
        if "flying=1" not in cmd(f"launch {ship}"):
            print("shiplight: FAIL the shuttle did not launch")
            return 1
        time.sleep(2)
        flying = shot(p, "flying")
        cmd(f"info {ship}")
    finally:
        shutil.copy(odh.OUT / "od_server.log", OUT / "od_server.log")
        if "--keep" not in a:
            odh.cmd_stop(["od"])
    ok = flying >= docked * KEEP_SHARE
    print(f"shiplight: {'OK' if ok else 'FAIL'} bright map pixels on board {docked:.1%} docked, {flying:.1%} in flight")
    return 0 if ok else 1


if __name__ == "__main__":
    import runcap
    runcap.start("shiplight")
    sys.exit(main(sys.argv[1:]))
