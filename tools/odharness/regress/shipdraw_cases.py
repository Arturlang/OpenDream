"""How a ship is drawn from on board and from outside, using scenes/shipdraw."""
import os
from pathlib import Path

import numpy as np
from PIL import Image

from light_cases import settled
from lightcut_cases import light_defaults

OUT = Path(__file__).resolve().parent.parent / "out" / "shipdraw"
VIEW_TILES = 15
MAGENTA = (255, 0, 255)


def _tile(img, dx, dy):
    """The middle of the tile that far from the eye's tile"""
    h, w = img.shape[:2]
    t = min(w, h) / VIEW_TILES
    x, y = w / 2 + dx * t, h / 2 - dy * t
    r = t * 0.35
    return img[int(y - r):int(y + r), int(x - r):int(x + r)]


def _save(img, name):
    OUT.mkdir(parents=True, exist_ok=True)
    Image.fromarray(img.astype(np.uint8)).save(OUT / f"{name}.png")


def _start(odh, Probe):
    p = Probe("odprobe", timeout=20)
    odh("scene", "shipdraw", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    p.wait_ready()
    light_defaults(p)
    p.set_cvar("opendream.perf_display", 0)
    return p


def _reset(p):
    for cvar, value in (("engine_lighting", "false"), ("sight_picture", "false"), ("smooth_rotate", "false"), ("shuttle_camera", 0)):
        p.set_cvar(f"opendream.{cvar}", value)


def run_shiphold(case, golden, odh, Probe, ProbeError):
    """Someone who holds onto a ship's hull from outside sees themselves and the hull next to them, turned like the ship"""
    fails = []
    p = _start(odh, Probe)
    try:
        p.set_cvar("opendream.engine_lighting", "false")
        for sight in ("true", "false"):
            p.set_cvar("opendream.sight_picture", sight)
            p.command("board 18 20")
            settled(p)
            for angle in (0, 33, 180):
                # A turned ship's place can round to the next tile of the hull
                for x, y, hull in ((14, 18, [(1, d) for d in range(-1, 5) if d not in (1, 2, 3)]), (26, 20, [(-1, d) for d in range(-3, 4)])):
                    p.command(f"pose 30 30 {angle}")
                    p.command(f"hold {x} {y}")
                    img = settled(p)
                    label = f"Line of sight {'on' if sight == 'true' else 'off'}, {angle} degrees, at {x},{y}"
                    names = [s.get("icon_state") for s in p.screen()["sprites"] if not s.get("screen")]
                    dark = [at for at in hull if _tile(img, *at).max() < 40]
                    print(f"  {case}: {label}: mob drawn {names.count('mob')}, wall sprites {names.count('wall')}, dark hull tiles {dark}")
                    if names.count("mob") != 1 or dark:
                        _save(img, f"hold_{sight}_{angle}_{x}_{y}")
                        fails.append(f"{case}: {label}: mob drawn {names.count('mob')} times, dark hull tiles {dark}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        _reset(p)
    return fails


def run_shipjitter(case, golden, odh, Probe, ProbeError):
    """The player's sprite stays on the same pixel of the screen while they walk on a ship that flies"""
    fails = []
    p = _start(odh, Probe)
    try:
        p.set_cvar("opendream.engine_lighting", "false")
        p.command("board 18 20")
        p.command("fps 60")
        for smooth in ("false", "true"):
            p.set_cvar("opendream.smooth_rotate", smooth)
            for motion in ("0 0 0", "1.7 0.9 0", "1.7 0.9 25"):
                p.command("pose 25 25 17")
                p.command("board 18 20")
                p.command(f"motion {motion}")
                p.command("patrol 14 4")
                p.framewatch(4)
                p.framedump(110, 110)
                places = {}
                for f in sorted((p.dir / "framedump").glob("*.png")):
                    img = np.asarray(Image.open(f).convert("RGB")).astype(np.int16)
                    ys, xs = np.nonzero((np.abs(img - 255).max(axis=2) < 12))
                    if len(xs):
                        at = round(float(xs.mean())), round(float(ys.mean()))
                        places[at] = places.get(at, 0) + 1
                label = f"smooth {smooth}, motion {motion}"
                print(f"  {case}: {label}: the player's places on the screen and frames in each {places}")
                if len(places) != 1:
                    fails.append(f"{case}: {label}: the player is at {len(places)} places on the screen: {places}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        _reset(p)
    return fails


def run_shiplist(case, golden, odh, Probe, ProbeError):
    """The kept sprite list with a ship in view, checked against sprites made again in every frame, while the ship flies and
    things change on it and on the station. SHIPLIST_BREAK=1 makes the list miss changes, which has to fail."""
    fails = []
    p = _start(odh, Probe)
    try:
        p.set_cvar("opendream.engine_lighting", "false")
        p.set_cvar("opendream.kept_list_verify", "true")
        if os.environ.get("SHIPLIST_BREAK") == "1":
            p.send("keptlist", "break", "on")
        for sight in ("true", "false"):
            p.set_cvar("opendream.sight_picture", sight)
            for where in ("board 18 20", "host 30 38", "hold 14 18"):
                p.command("pose 30 30 10")
                p.command(where)
                p.framewatch(10)
                before = p.send("keptlist")
                p.command("motion 1.3 0.7 25")
                if where.startswith("board"):
                    p.command("patrol 12 3")
                for act in ("open", "wall", "move", "look", "step", "spin", "gone", "station", "move", "gone", "spin", "step", "look"):
                    p.command(f"act {act}")
                    p.framewatch(12)
                p.command("motion 0 0 0")
                p.framewatch(5)
                s = p.send("keptlist")
                checked, differ = s["verified"] - before["verified"], s["differ"] - before["differ"]
                label = f"Line of sight {sight}, {where}"
                print(f"  {case}: {label}: {checked} frames checked, {differ} differ, {s['sprites_now']} sprites in the list")
                if checked < 100 or differ or s["sprites_now"] < 100:
                    fails.append(f"{case}: {label}: {checked} frames checked, {differ} differ, {s['sprites_now']} in the list, last {s['last']}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        p.send("keptlist", "break", "off")
        p.set_cvar("opendream.kept_list_verify", "false")
        _reset(p)
    return fails


def run_shiplightkept(case, golden, odh, Probe, ProbeError):
    """The kept light pictures against a full redraw in every frame while the ship flies over a lit station. The eye grid's
    own picture has to be the same. The other grid's is turned, which may move a hard edge by a part of a pixel. With smooth
    rotations the lights near the ship are enlarged, which softens their edges."""
    fails = []
    p = _start(odh, Probe)
    try:
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_look", 1)
        p.set_cvar("opendream.light_anim", "false")
        p.command("lamps 1 2")
        p.set_cvar("opendream.light_keep_verify", "true")
        if os.environ.get("KEPTLIGHT_BREAK"):
            p.send("keptlight", "break", os.environ["KEPTLIGHT_BREAK"])
        # Only the ship's own lamps, with lamps as big as they get too: nothing is turned, so it has to be exact
        p.command("lamps 2 0")
        for size in (0.1, 1):
            p.set_cvar("opendream.light_size", size)
            p.command("pose 41.5 24 10")  # One of the lamps stays clear of the station's walls on this way
            p.command("board 18 20")
            p.command("motion 0 0.7 0")
            p.framewatch(30)
            p.send("keptlight", "reset")
            live = []
            for _ in range(6):
                p.framewatch(8)
                live.append(p.send("keptlight")["live_now"])
            s = p.send("keptlight")
            print(f"  {case}: the ship's lamps alone, size {size}: {s['verified']} frames compared, live lamps {live}, worst {s['worst']}")
            if s["verified"] < 20 or s["worst"] > 1 or min(live) > 1:
                fails.append(f"{case}: the ship's lamps alone, size {size}: {s}")
        p.set_cvar("opendream.light_size", 0.1)
        p.command("lamps 1 2")
        for smooth in ("false", "true"):
            p.set_cvar("opendream.smooth_rotate", smooth)
            for camera in (0, 1):
                p.set_cvar("opendream.shuttle_camera", camera)
                for where in ("board 18 20", "host 30 38"):
                    p.command("pose 30 30 10")
                    p.command(where)
                    p.command("motion 1.3 0.7 25")
                    p.framewatch(30)  # The pictures of the last pose are read back late
                    p.send("keptlight", "reset")
                    before = p.send("keptlight")
                    for act in ("open", "wall", "station"):
                        p.command(f"act {act}")
                        p.framewatch(25)
                    s = p.send("keptlight")
                    turned = s["turned"] - before["turned"]
                    share = s["pixels_over_16"] / max(1, s["pixels"])
                    label = f"smooth {smooth}, {'world' if camera else 'ship'} up, {where}"
                    print(f"  {case}: {label}: {s['verified']} frames compared, {turned} turned pictures, worst {s['worst']}, "
                          f"pixels over 16: {share:.5%}, fallback {s['fallback']}")
                    if s["verified"] < 20 or s["fallback"] or share > (0.0025 if smooth == "true" else 0.0005) or (not turned and smooth == "false" and s["worst"] > 1):
                        fails.append(f"{case}: {label}: {s}")
                    if not turned and where.startswith("board"):
                        fails.append(f"{case}: {label}: the station's light isn't kept")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        p.send("keptlight", "break", "off")
        for cvar, value in (("light_keep_verify", "false"), ("light_look", 0), ("light_size", 0.1)):
            p.set_cvar(f"opendream.{cvar}", value)
        _reset(p)
    return fails


def run_shipbackdrop(case, golden, odh, Probe, ProbeError):
    """A ship in the corner of the view changes neither the light on the station nor what's in front of the map"""
    fails = []
    p = _start(odh, Probe)
    try:
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.sight_picture", "false")
        p.command("lamps 1 1")
        p.command("host 30 30")
        for smooth in ("false", "true"):
            p.set_cvar("opendream.smooth_rotate", smooth)
            p.command("pose 8 23 0")
            away = settled(p)
            if _tile(away, 6, 5).max() < 60:
                fails.append(f"{case}: the station isn't lit")
            # The view's bottom left tile is 23,23, the ship's right side goes through it
            for x, y, angle in ((17.2, 23, 0), (17.5, 23, 0), (17.7, 23, 0), (18.6, 23, 0), (17, 23.4, 33), (16.6, 22, 33), (22, 26, 0), (22, 26, 33)):
                p.command(f"pose {x} {y} {angle}")
                img = settled(p)
                label = f"smooth {'on' if smooth == 'true' else 'off'}, ship at {x},{y} turned {angle}"
                h, w = img.shape[:2]
                station = (slice(0, int(h * 0.35)), slice(int(w * 0.75), w))
                off = int((np.abs(img[station] - away[station]).max(axis=2) > 8).sum())
                hud = [int((np.abs(_tile(img, -6, dy) - MAGENTA).max(axis=2) > 8).sum()) for dy in (-6, -5)]
                print(f"  {case}: {label}: station pixels that changed {off}, HUD pixels covered {hud}")
                if off or any(hud):
                    _save(img, f"backdrop_{smooth}_{x}_{y}_{angle}")
                    fails.append(f"{case}: {label}: {off} station pixels changed, HUD pixels covered {hud}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        _reset(p)
    return fails
