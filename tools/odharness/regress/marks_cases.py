"""PERF-19 item 1: opaque movables' moves mark sight and light only where those read (OpacityMarks)."""
import os
import time
from pathlib import Path

import numpy as np
from PIL import Image

OUT = Path(__file__).resolve().parent.parent / "out"


def _frame(p):
    d = p.dir / "framedump"
    for f in d.glob("*.png"):
        f.unlink()
    p.framedump(1, 1)
    files = sorted(d.glob("*.png"))
    return np.asarray(Image.open(files[-1]).convert("RGB"), dtype=np.int16) if files else None


def _tile_mean(img, x, y):
    """Mean of a tile (view 5 round 6,8: tiles 1..11, 3..13; 32 px), 4 px inset"""
    px, py = (x - 1) * 32, (13 - y) * 32
    return float(img[py + 4:py + 28, px + 4:px + 28].mean())


def _wait_log(server_log, text, secs=5):
    log = server_log()
    deadline = time.time() + secs
    while time.time() < deadline:
        if log.exists() and text in log.read_text(encoding="utf-8", errors="replace"):
            return True
        time.sleep(0.05)
    return False


def run_farmarks(case, golden, odh, Probe, ProbeError, server_log):
    """scenes/farmarks (engine light on both levels, linked; a hole to the level below). (a) opaque objs far outside
    all light and sight go to nullspace and back 10 times: no light scan or build and no sight work from them
    (FARMARKS_OLD=1: area rule off, every mark counts: fails, as before). (b) an opaque obj off screen between a lamp
    and a seen tile comes and goes: the tile's light changes at once; (c) the same on the level below, seen through the
    hole. Test break "opmarks break on" (marks dropped): (b) and (c) must fail (FARMARKS_BREAK=1). (d) an opaque obj
    in the light's tile box past every source's reach: no light scan (FARMARKS_REACH=0: any mark in the box scans:
    fails); (e) then a lamp whose reach takes that tile (printed: no check can see it, see below)."""
    p = Probe("odprobe", timeout=10)
    extra = ("-D", os.environ["FARMARKS_D"]) if os.environ.get("FARMARKS_D") else ()
    odh("scene", case, 368, 391, "--od-only", "--wait", 0, *extra, "--cvar", p.cvar)
    fails = []
    old = os.environ.get("FARMARKS_OLD") == "1"
    brk = os.environ.get("FARMARKS_BREAK") == "1"
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_look", os.environ.get("FARMARKS_LOOK", "1"))
        p.send("opmarks", "area", "off" if old else "on", "break", "on" if brk else "off",
               "reach", "off" if os.environ.get("FARMARKS_REACH") == "0" else "on",
               "stale", "off" if os.environ.get("FARMARKS_STALE") == "0" else "on",
               "tiles", "off" if os.environ.get("FARMARKS_TILES") == "0" else "on")
        p.framewatch(20)
        # (a)
        a = p.send("opmarks")
        p.command("far 10")
        _wait_log(server_log, "FARMARKS far done")
        p.framewatch(10)
        b = p.send("opmarks")
        d = {k: b[k] - a[k] for k in ("marks", "light_scans", "light_builds", "sight_calcs")}
        print(f"  {case} (a) far moves: {d}")
        if d["light_scans"] or d["light_builds"] or d["sight_calcs"]:
            fails.append(f"{case} (a): far moves made light scans {d['light_scans']}, builds {d['light_builds']}, "
                         f"sight work {d['sight_calcs']} (want 0)")
        # (b), (c): the tile's light with the blocker out, then in; the change must show in the next frames
        # The light layer's tile under the blocker (grid tile indices = DM x, y) and the picture: b only; c (level
        # below): its layer reads no movable (EntitiesInView is the eye's level), so only the scan is checked
        for name, verb, tile, at, picture in (("b", "b2", (9, 13), (2, 10, 13), True),
                                              ("c", "b1", (9, 8), (1, 10, 8), False)):
            before = _frame(p)
            s0 = p.send("opmarks")
            k0 = p.send("lighttile", *at)["kind"]
            p.command(f"{verb} in")
            _wait_log(server_log, f"FARMARKS {verb} in")
            p.framewatch(2)
            k1 = p.send("lighttile", *at)["kind"]
            p.framewatch(2)
            after = _frame(p)
            s1 = p.send("opmarks")
            print(f"  {case} ({name}) in: marks {s1['marks'] - s0['marks']} light scans "
                  f"{s1['light_scans'] - s0['light_scans']} builds {s1['light_builds'] - s0['light_builds']}; "
                  f"light tile {at} {k0} -> {k1}")
            if picture and (k0 != 1 or k1 != 2):
                fails.append(f"{case} ({name}): the light did not read the opaque obj that came in: tile {at} "
                             f"{k0} -> {k1} (want 1 -> 2)")
            # The level below's layers take opaque movables of the eye's level only (as before): its move must still
            # make the layers scan in that frame
            if not picture and s1["light_scans"] - s0["light_scans"] < 1:
                fails.append(f"{case} ({name}): the move below made no light scan")
            p.command(f"{verb} out")
            _wait_log(server_log, f"FARMARKS {verb} out")
            p.framewatch(4)
            back = _frame(p)
            if not picture:
                continue
            if before is None or after is None or back is None:
                fails.append(f"{case} ({name}): no frame")
                continue
            m0, m1, m2 = (_tile_mean(i, *tile) for i in (before, after, back))
            print(f"  {case} ({name}) tile {tile} mean out {m0:.1f} in {m1:.1f} out again {m2:.1f}")
            if m0 - m1 < 8 or abs(m2 - m0) > 2:
                Image.fromarray(np.uint8(after)).save(OUT / f"{case}_{name}_in.png")
                fails.append(f"{case} ({name}): the shadow of the obj that came in did not show at once "
                             f"(tile mean {m0:.1f} -> {m1:.1f} -> {m2:.1f}; out/{case}_{name}_in.png)")
        # (d) in the tile box, past every reach: no scan; (e) a lamp that reaches it: the tile is read again
        s0 = p.send("opmarks")
        k0 = p.send("lighttile", 2, 22, 3)["kind"]
        p.command("mid in")
        _wait_log(server_log, "FARMARKS mid in")
        p.framewatch(4)
        s1 = p.send("opmarks")
        k1 = p.send("lighttile", 2, 22, 3)["kind"]
        p.command("lamp3 1")
        _wait_log(server_log, "FARMARKS lamp3 1")
        p.framewatch(4)
        s2 = p.send("opmarks")
        k2 = p.send("lighttile", 2, 22, 3)["kind"]
        print(f"  {case} (d) mid in: light scans {s1['light_scans'] - s0['light_scans']}, tile 22,3 {k0} -> {k1}; "
              f"(e) lamp3 on: scans {s2['light_scans'] - s1['light_scans']}, tile {k2}")
        if s1["light_scans"] != s0["light_scans"]:
            fails.append(f"{case} (d): a move past every source's reach made {s1['light_scans'] - s0['light_scans']} "
                         f"light scans (want 0)")
        # (e) is printed only: the light reads opaque movables of the entities in view alone, so an obj at 22,3 (off
        # screen) is never read, stale tile or not (k2 stays 1 in every mode)
        p.command("lamp3 0")
        p.command("mid out")
        # (f) turfs: a far turf made a wall and back: no light scan, no sight work (FARMARKS_TILES=0: as before, fails);
        # a turf on screen in the lamp's reach made a wall: the layer reads it in that frame (break: fails)
        f0 = p.send("opmarks")
        for on in (1, 0):
            p.command(f"wall far {on}")
            _wait_log(server_log, f"FARMARKS wall far {on}")
        p.framewatch(4)
        f1 = p.send("opmarks")
        fd = {k: f1[k] - f0[k] for k in ("marks", "light_scans", "sight_calcs")}
        kw0 = p.send("lighttile", 2, 10, 11)["kind"]
        p.command("wall near 1")
        _wait_log(server_log, "FARMARKS wall near 1")
        p.framewatch(2)
        kw1 = p.send("lighttile", 2, 10, 11)["kind"]
        p.command("wall near 0")
        _wait_log(server_log, "FARMARKS wall near 0")
        p.framewatch(2)
        kw2 = p.send("lighttile", 2, 10, 11)["kind"]
        print(f"  {case} (f) far wall: {fd}; near wall: tile 10,11 {kw0} -> {kw1} -> {kw2}")
        if fd["light_scans"] or fd["sight_calcs"]:
            fails.append(f"{case} (f): a far turf change made light scans {fd['light_scans']}, sight work "
                         f"{fd['sight_calcs']} (want 0)")
        if (kw0, kw1, kw2) != (1, 2, 1):
            fails.append(f"{case} (f): the light did not read the near wall at once: {kw0} -> {kw1} -> {kw2}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("opmarks", "area", "on", "break", "off", "reach", "on", "stale", "on", "tiles", "on")
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails
