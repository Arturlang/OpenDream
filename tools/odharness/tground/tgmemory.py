"""Opens the admin memory windows in a /tg/ round and measures how long the od_memory procs stop the server.

    python -I tgmemory.py --game DIR [--keep]

DIR needs code/modules/admin/od_memory. Takes 4-8 minutes, take the /tg/ round lock first. Pictures of the windows, the
server log and the round's memory.log go to out/tgmemory<slot>/.
"""
import re
import shutil
import sys
import time
from pathlib import Path

sys.path[:0] = [str(Path(__file__).resolve().parent), str(Path(__file__).resolve().parent.parent)]
import tground  # noqa: E402
from tground import odh  # noqa: E402
from probe import Probe, ProbeError  # noqa: E402

OUT = odh.OUT / f"tgmemory{odh.SLOT or ''}"
WINDOWS = {"Memory-Stats": ("od_memory_stats", "Memory Stats"), "Memory-By-Type": ("od_memory_types", "Memory By Type"),
           "Memory-Growth": ("od_memory_growth", "Memory Growth"), "Proc-Times": ("od_memory_procs", "Proc Times"),
           "List-Holders": ("od_memory_list_holders", "List Holders"), "List-Makers": ("od_memory_list_makers", "List Makers"),
           "Client-Traffic": ("od_memory_clients", "Client Traffic")}


def wait(rx, secs):
    log, end = odh.OUT / "od_server.log", time.time() + secs
    while time.time() < end:
        m = re.search(rx, log.read_text("utf-8", "replace") if log.exists() else "")
        if m:
            return m
        if not odh.alive(odh.load().get("od_server")):
            raise SystemExit("tgmemory: FAIL server exited")
        time.sleep(0.2)
    raise SystemExit(f"tgmemory: FAIL no '{rx}' in {secs} s")


def rows(p, window, secs=20):
    """Table rows in the window once it has loaded"""
    end = time.time() + secs
    while time.time() < end:
        try:
            got = p.js_eval(window, "document.readyState=='complete'?document.querySelectorAll('.od_memory tbody tr').length:-1", 3)
            if got.isdigit():
                return int(got)
        except ProbeError:
            pass
        time.sleep(0.2)
    return -1


def shot(p, window, name):
    """A picture of a browse() window, cut out of the client"""
    from PIL import Image
    time.sleep(0.7)
    try:
        res = p.send("winshot")
        with Image.open(p.dir / res["file"]) as image:
            place = next(w for w in p.popups() if w["name"] == window)
            image = image.crop((place["x"], place["y"], place["x"] + place["w"], place["y"] + place["h"]))
            image.convert("RGB").save(OUT / f"{name}.png")
    except (ProbeError, StopIteration, OSError) as e:
        print(f"  no picture {name}: {e}")


def click(p, window, text):
    p.js_eval(window, f"[].filter.call(document.links,function(a){{return a.textContent=='{text}'}})[0].click()")


def main(a):
    game = Path(tground.opt(a, "--game", str(tground.DEFAULT_GAME))).resolve()
    if any(game == f.resolve() for f in tground.FORBIDDEN):
        raise SystemExit(f"{game} is the user's own checkout: use a copy (README.md)")
    OUT.mkdir(parents=True, exist_ok=True)
    tground.WORK = tground.OUT / f"world_{game.name}"
    tground.make_work(game, extra=("memory_probe.dm",))
    work, dme = tground.WORK, tground.DME
    fresh, why, record = odh.od_fresh(work / dme, ["CBT"])
    if not fresh:
        print(f"compiling ({why})", flush=True)
        if odh.cmd_compile_od([str(work), dme, "-D", "CBT"]):
            raise SystemExit("tgmemory: FAIL compile")
        record()
    if "--compile" in a:
        return 0

    fails = []
    odh.cmd_stop(["od"])
    try:
        odh.cmd_od_server([str(work), "--json", Path(dme).with_suffix(".json").name, "--wait", "-> Ready"])
        p = Probe("odprobe", timeout=20)
        odh.cmd_od_client([str(work), "--no-wait", "--cvar", p.cvar])
        if wait(r"ODMEM player rights=(\d)", 480)[1] != "0":
            fails.append("the readied player still had admin rights")
        p.command("Memory-Stats")
        log = game / wait(r"ODMEM admin rights=1 log=(\S+)", 60)[1]
        if log.exists():
            fails.append("a player without rights got Memory Stats")
        wait(r"ODMEM ready", 180)
        time.sleep(2)

        p.command("Mark-Memory")
        time.sleep(2)
        p.keys("{ENTER}")
        time.sleep(30)
        for verb, (window, title) in WINDOWS.items():
            p.command(verb)
            count = rows(p, window)
            if verb == "Memory-By-Type":
                shot(p, window, window)
                click(p, window, "Measure Sizes")
                time.sleep(3)
                shot(p, window, window + "_sizes")
                continue
            if verb == "Memory-Growth" and int(p.js_eval(window, "document.links.length")) < 2:
                fails.append("the mark made with Mark Memory is not in Memory Growth")
            if verb == "Proc-Times":
                click(p, window, "Start")
                time.sleep(10)
                click(p, window, "Stop")
                time.sleep(2)
                count = rows(p, window)
            print(f"  {title}: {count} rows", flush=True)
            if count < 1:
                fails.append(f"{title} has no rows")
            shot(p, window, window)

        text = (odh.OUT / "od_server.log").read_text("utf-8", "replace")
        for line in re.findall(r"ODMEM (.*)", text):
            print("  " + line)
        types, objects = re.search(r"ODMEM sum types=(\d+) objects=(\d+)", text).groups()
        if types != objects:
            fails.append(f"{types} objects by type, the engine has {objects}")
        shutil.copy(log, OUT / "memory.log")
        shutil.copy(log.with_name("memory_full.log"), OUT / "memory_full.log")
    finally:
        shutil.copy(odh.OUT / "od_server.log", OUT / "od_server.log")
        if "--keep" not in a:
            odh.cmd_stop(["od"])
    for fail in fails:
        print(f"  ! {fail}")
    print(f"tgmemory: {'FAIL' if fails else 'OK'}")
    return 1 if fails else 0


if __name__ == "__main__":
    import runcap
    runcap.start("tgmemory")
    sys.exit(main(sys.argv[1:]))
