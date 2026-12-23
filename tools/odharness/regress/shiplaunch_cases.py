"""scenes/shiplaunch: a lit ship the client saw docked, launched as /tg/ launches by hand (ss14, dock_merge 0, its own
sized level): the light and the Line of sight on board, into it and out of it, docked, flying and turned."""
import os
import time
from pathlib import Path

import numpy as np
from PIL import Image

from light_cases import settled
from lightcut_cases import _run, light_defaults

OUT = Path(__file__).resolve().parent.parent / "out" / "shiplaunch"
VIEW_TILES = 11
SEEN_MIN, HIDDEN_MAX = 25, 4  # of 255, the centre of a tile
SAME_MAX = 10  # a tile's change from docked to flying
CVARS = (("opendream.light_look", "1", "0"), ("opendream.sight_picture", "true", "false"),
         ("opendream.sight_hidden_on", "false", "true"), ("opendream.light_anim", "false", "true"))
# Eye: tiles seen and hidden, from the eye (x east, y north). The ship is 7x7 with its hole at (0, 3), a lamp at (2, 3)
# and an inner wall at (4, 2) to (4, 4). 0: on board at (3, 3); 1: on the host 2 west of the hole; 2: on board at (1, 3).
EYES = {0: (((-1, 0), (-2, 0), (0, 2), (0, -2)), ((2, 0),)),
        1: (((2, 0), (3, 0), (4, 0)), ((3, 2), (3, -2), (4, 2), (4, -2))),
        2: (((-1, 0), (-2, 0), (1, 0), (2, 0)), ((4, 0), (-3, 3), (-3, -3)))}
SETUPS = (("small world", "0 20 20 1 1 0 0"), ("wide world, stacked levels", "1 250 150 13 2 1 1"))


def _tiles(img):
    """Mean of the centre of each tile in view, by its place from the eye"""
    h, w = img.shape[:2]
    t = min(w, h) / VIEW_TILES
    out = {}
    for dx in range(-5, 6):
        for dy in range(-5, 6):
            cx, cy = w / 2 + dx * t, h / 2 - dy * t
            out[dx, dy] = float(img[int(cy - t / 5):int(cy + t / 5), int(cx - t / 5):int(cx + t / 5)].mean())
    return out


def run_shiplaunch(case, golden, odh, Probe, ProbeError, server_log):
    """Eye on board (inner wall), outside at the hull's hole, on board inside it; docked, flying, and on board turned 33
    degrees: the tiles of EYES are seen or black, and each lit tile on board is as bright as docked."""
    OUT.mkdir(parents=True, exist_ok=True)
    fails = []
    for name, setup in SETUPS:
        p = Probe("odprobe", timeout=20)
        odh("scene", "shiplaunch", 352, 352, "--od-only", "--wait", 0, "--cvar", p.cvar)
        try:
            p.wait_ready()
            light_defaults(p)
            p.set_cvar("opendream.perf_display", 0)
            p.set_cvar("opendream.engine_lighting", "true")
            for cvar, value, _ in CVARS:
                p.set_cvar(cvar, value)
            if not _run(p, server_log, f"setup {setup}", "setup world"):
                fails.append(f"{case}: {name}: no setup")
                continue
            docked = {}
            for state in ("docked", "flying", "turned"):
                if state == "flying" and not _run(p, server_log, "launch", "launch 1"):
                    fails.append(f"{case}: {name}: the ship did not launch")
                    break
                if state == "turned":
                    _run(p, server_log, "turn 33", "turn 33")
                for eye, (seen, hidden) in EYES.items():
                    if state == "turned" and eye == 1:
                        continue
                    _run(p, server_log, f"eye {eye}", f"eye {eye}")
                    p.framewatch(6)
                    img = settled(p)
                    if img is None:
                        fails.append(f"{case}: {name}: {state} eye {eye}: no frame")
                        continue
                    Image.fromarray(img.astype(np.uint8)).save(OUT / f"{name.split(' ')[0]}_{state}_{eye}.png")
                    t = _tiles(img)
                    dark = [f"{at} {t[at]:.0f}" for at in seen if t[at] < SEEN_MIN]
                    shown = [f"{at} {t[at]:.0f}" for at in hidden if t[at] > HIDDEN_MAX]
                    docked.setdefault(eye, t)
                    # Out on the host the light through the hole turns with the ship
                    changed = [f"{at} {docked[eye][at]:.0f} -> {t[at]:.0f}" for at in seen
                               if (state != "turned" or eye == 0) and abs(t[at] - docked[eye][at]) > SAME_MAX]
                    print(f"  {case}: {name}: {state} eye {eye}: seen {[round(t[at]) for at in seen]}, hidden "
                          f"{[round(t[at]) for at in hidden]}")
                    for what, bad in (("dark", dark), ("shown but hidden", shown), ("changed from docked", changed)):
                        if bad:
                            fails.append(f"{case}: {name}: {state} eye {eye}: tiles {what}: {', '.join(bad)}")
        except ProbeError as e:
            fails.append(f"{case}: {name}: probe: {e}")
        finally:
            try:
                light_defaults(p)
                for cvar, _, default in CVARS:
                    p.set_cvar(cvar, default)
                p.set_cvar("opendream.engine_lighting", "false")
            except Exception:
                pass
    return fails


def run_shipfan(case, golden, odh, Probe, ProbeError, server_log):
    """A ship's lamp shines out of its hull over space the game did not mark for the engine's light (od_light_tile): that
    space stays as with the lamp off, in both looks; docked, flying and turned. Before, Cast shadows: the light made the
    light plane solid there, and its multiply darkened the space in the light's shape (a dark fan)."""
    OUT.mkdir(parents=True, exist_ok=True)
    fails = []
    p = Probe("odprobe", timeout=20)
    odh("scene", "shiplaunch", 352, 352, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        light_defaults(p)
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_feather", "0.5")
        p.set_cvar("opendream.light_shadow_fill", "0.7")
        _run(p, server_log, "setup 0 20 20 1 1 0 0", "setup world")
        _run(p, server_log, "eye 1", "eye 1")
        for state in ("docked", "flying", "turned"):
            if state == "flying":
                _run(p, server_log, "launch", "launch 1")
            if state == "turned":
                _run(p, server_log, "turn 33", "turn 33")
            for look in ("1", "0"):
                p.set_cvar("opendream.light_look", look)
                p.command("lit")
                time.sleep(0.6)
                on = settled(p)
                p.command("dark")
                time.sleep(0.6)
                off = settled(p)
                if on is None or off is None:
                    fails.append(f"{case}: {state}: no frame")
                    continue
                name = f"fan_{state}_look{look}"
                Image.fromarray(np.hstack([on, off]).astype(np.uint8)).save(OUT / f"{name}.png")
                space = off.max(axis=2) > 30  # the ship is black with its lamp off
                change = np.abs(on - off).max(axis=2)
                share = float((change[space] > 3).mean())
                ship = float(on[~space].mean())
                print(f"  {case}: {name}: space {space.mean():.0%} of the frame, changed by the lamp {share:.2%} of it, most "
                      f"{change[space].max()}; ship {ship:.0f}")
                if space.mean() < 0.2 or ship < 10:
                    fails.append(f"{case}: {name}: no space or no lit ship in view (scene)")
                if share > 0.002:
                    fails.append(f"{case}: {name}: the ship's lamp changes unmarked space: {share:.2%} of it")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            light_defaults(p)
            for cvar, _, default in CVARS + (("opendream.light_feather", "", "0"), ("opendream.light_shadow_fill", "", "0")):
                p.set_cvar(cvar, default)
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails


SPACE_PLANE = 20  # over the light plane (10): the light does not darken it, as /tg/'s space
SHAPE_MAX = 0.01  # of the frame


def run_spacesight(case, golden, odh, Probe, ProbeError, server_log):
    """The Line of sight shading over space on a plane the light does not darken (od_sight_plane), seen out of a ship's hole
    and past its hull, docked, flying and turned: the same seen shape as with that space under the light plane, with and
    without feathering. Before (SPACESIGHT_OLD=1: the plane not named): cut in whole tiles."""
    OUT.mkdir(parents=True, exist_ok=True)
    fails = []
    named = 0 if os.environ.get("SPACESIGHT_OLD") == "1" else 1
    p = Probe("odprobe", timeout=20)
    odh("scene", "shiplaunch", 352, 352, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        light_defaults(p)
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.engine_lighting", "true")
        for cvar, value, _ in CVARS:
            p.set_cvar(cvar, value)
        _run(p, server_log, "setup 0 20 20 1 1 0 0", "setup world")
        p.command("dark")
        for state in ("docked", "flying", "turned"):
            if state == "flying":
                _run(p, server_log, "launch", "launch 1")
            if state == "turned":
                _run(p, server_log, "turn 33", "turn 33")
            for eye in (1, 2):
                _run(p, server_log, f"eye {eye}", f"eye {eye}")
                for feather in ("true", "false"):
                    p.set_cvar("opendream.light_feather_on", feather)
                    _run(p, server_log, "space 0 0", "space 0 sight 0")
                    want = settled(p)
                    _run(p, server_log, f"space {SPACE_PLANE} {named}", f"space {SPACE_PLANE} sight")
                    got = settled(p)
                    if want is None or got is None:
                        fails.append(f"{case}: {state} eye {eye}: no frame")
                        continue
                    name = f"space_{state}_{eye}_{'soft' if feather == 'true' else 'hard'}"
                    Image.fromarray(np.hstack([want, got]).astype(np.uint8)).save(OUT / f"{name}.png")
                    # Space is blue, the ship grey and brown
                    blue = [(i[..., 2] > 50) & (i[..., 2] > i[..., 0] + 15) for i in (want, got)]
                    off = float((blue[0] != blue[1]).mean())
                    print(f"  {case}: {name}: space seen {blue[0].mean():.1%} under the light, {blue[1].mean():.1%} on its "
                          f"own plane, other shape {off:.2%}")
                    if blue[0].mean() < 0.02:
                        fails.append(f"{case}: {name}: no space in view")
                    if off > SHAPE_MAX:
                        fails.append(f"{case}: {name}: the seen space has another shape: {off:.2%} of the frame")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            light_defaults(p)
            for cvar, _, default in CVARS + (("opendream.light_feather_on", "", "true"),):
                p.set_cvar(cvar, default)
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails
