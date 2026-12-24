"""Client case of a web panel's picture on its way to the screen (scenes/panelpaint).

panelpaint: a skin browser and a browse() popup repaint all of their page, a small part, a part 40 times in a row, and
    at a new size. The part has its last colour, the rest of the page is untouched, and the pictures are the same with
    the buffered upload on and off.
"""
import time

import numpy as np
from PIL import Image

CVAR = "display.texture_upload_buffer"
BLUE, YELLOW = (0x20, 0x40, 0x60), (0xc0, 0xc0, 0x20)
SIZES = {"panel": ((400, 300), (330, 220)), "paintpop": ((300, 200), (380, 260))}
# name, script, colour of the box after it
STEPS = (("part", "box('#20c040')", (0x20, 0xc0, 0x40)),
         ("burst", "burst(40,'#c020c0')", (0xc0, 0x20, 0xc0)),
         ("whole", "document.body.style.background='#603010'", (0xc0, 0x20, 0xc0)))


def run_panelpaint(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=15)
    odh("scene", case, 900, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []

    def shot(name):
        x = y = 0
        if name == "paintpop":
            pop = next(q for q in p.popups() if q["name"] == name)
            # The page is under the title bar
            x, y = round(pop["x"]), round(pop["y"] + pop["h"]) - size[name][1]
        p.send("winshot", "")
        im = np.asarray(Image.open(p.dir / "winshot.bmp").convert("RGB")).astype(int)
        return im[y:y + size[name][1], x:x + size[name][0]]

    def page_ok(im, wh, back, box):
        w, h = wh
        if im.shape[0] < h or im.shape[1] < w:
            return f"picture {im.shape[1]}x{im.shape[0]}, page {w}x{h}"
        want = {(2, 2): back, (w - 3, 2): back, (2, h - 3): back, (w - 3, h - 3): YELLOW, (w - 34, h - 10): back,
                (42, 32): box, (87, 67): box, (37, 50): back, (93, 50): back, (60, 27): back, (60, 73): back}
        bad = {xy: tuple(int(v) for v in im[xy[1], xy[0]]) for xy, c in want.items()
               if np.abs(im[xy[1], xy[0]] - np.array(c)).max() > 3}
        return f"pixels {bad}" if bad else ""

    def wait_page(name, back, box):
        end, why, im = time.time() + 5, "", None
        while time.time() < end:
            im = shot(name)
            why = page_ok(im, size[name], back, box)
            if not why:
                return im, ""
            time.sleep(0.05)
        return im, why

    size = {}
    try:
        p.wait_ready()
        # Popups are drawn in the main window, keep this one off the panel
        end = time.time() + 10
        while not any(q["name"] == "paintpop" and q["visible"] and q["x"] > 420 for q in p.popups()):
            if time.time() > end:
                return [f"{case}: the popup didn't move beside the panel: {p.popups()}"]
            p.command('popplace "480,40"')
            time.sleep(0.1)
        shots = {}
        for state in ("true", "false"):
            p.set_cvar(CVAR, state)
            for name, (first, second) in SIZES.items():
                size[name] = first
                box = (0xc0, 0x60, 0x20)
                p.send("js", name, "document.body.style.background='#204060';box('#c06020')")
                back = BLUE
                for step, script, box_after in (("start", "", box),) + STEPS:
                    if script:
                        p.send("js", name, script)
                    if step == "whole":
                        back = (0x60, 0x30, 0x10)
                    shots[state, name, step], why = wait_page(name, back, box_after)
                    if why:
                        fails.append(f"{case}: {name} {step}, buffer {state}: {why}")
                for step, wh in (("resized", second), ("resized back", first)):
                    size[name] = wh
                    if name == "panel":
                        p.command(f'panelsize "{wh[0]}x{wh[1]}"')
                    else:
                        p.command(f'popsize "{wh[0]}x{wh[1]}"')
                    shots[state, name, step], why = wait_page(name, back, (0xc0, 0x20, 0xc0))
                    if why:
                        fails.append(f"{case}: {name} {step}, buffer {state}: {why}")
        for (state, name, step), im in shots.items():
            other = shots["false", name, step]
            if state == "true" and (im.shape != other.shape or np.abs(im - other).max() > 0):
                fails.append(f"{case}: {name} {step}: other picture with the buffer on and off")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
