"""Client case tooltip (scenes/tooltip, UI-42: "some clients had issues with tooltips flickering"). The tooltip of
/tg/ and TGMC: a hidden browser control whose page sets size=999x999, measures its box, then sets the box's size,
places and shows the control. The page measured at the control's old size (the resize came frames later): each
tooltip came 2 px wider than the last (its "+ 2" hack), its text wrapped and tall, and when shown the control drew
its last frame (old text, old size) scaled to the new size on a white panel for some frames.
Per UI scale, the mouse goes on each button twice (from the floor); the window's frames from just before: the
tooltip's box in each frame (its blues). Each mouse-over must show the tooltip in one change (no other box first),
both mouse-overs of a button the same box, a text that fits on one line (button mid) on one line, and at each UI
scale the tooltip at the same place under its button as at scale 1."""
import threading
import time

import numpy as np
from PIL import Image

# Map viewport pixels (480x480, view 7): tile x,y centre at (x-1)*32+16, (15-y)*32+16
BUTTONS = {"mid": (240, 240), "long": (144, 240), "edge": (464, 432)}
FLOOR = (48, 48)
SCALES = (1.0, 1.25, 1.5, 1.75)
FRAMES = 90  # frames come fast (100+ a second): the tooltip shows 150-300 ms after the mouse-over


def blue_box(path):
    """The tooltip's box in a frame: its blues (#005CB8 face, #0033CC and #1B2967 borders); None if not drawn"""
    a = np.asarray(Image.open(path).convert("RGB")).astype(np.int16)
    m = (a[:, :, 2] > 100) & (a[:, :, 0] < 40) & (a[:, :, 1] < 110)
    ys, xs = np.nonzero(m)
    if len(xs) < 50:
        return None
    return int(xs.min()), int(ys.min()), int(xs.max()), int(ys.max())


def white(path, box):
    """Rows of the box that are nearly all white: the control's white panel with no page frame on it (the text is
    white too, but no text fills a row)"""
    a = np.asarray(Image.open(path).convert("RGB"))
    x0, y0, x1, y1 = box
    part = a[y0:y1 + 1, x0:x1 + 1]
    w = (part[:, :, 0] > 240) & (part[:, :, 1] > 240) & (part[:, :, 2] > 240)
    return int((w.mean(axis=1) > 0.9).sum())


def run_tooltip(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe")
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    dump = p.dir / "framedump"
    fails = []
    home = None
    try:
        p.wait_ready()
        time.sleep(1.0)
        for scale in SCALES:
            p.set_cvar("display.uiScale", scale)
            time.sleep(0.4)
            finals = {}
            for name, (x, y) in BUTTONS.items():
                for i in range(2):
                    p.hover(*FLOOR)
                    time.sleep(0.35)
                    for f in dump.glob("*.png"):
                        f.unlink()
                    # The dump starts first (the probe answers it at its end), then the mouse-over
                    t = threading.Thread(target=p.framedump, args=(FRAMES, FRAMES))
                    t.start()
                    time.sleep(0.15)
                    p.hover(x, y)
                    t.join()
                    kept = sorted(dump.glob("*.png"))
                    boxes = [blue_box(k) for k in kept]
                    shown = [b for b in boxes if b is not None]
                    final = shown[-1] if shown else None
                    finals.setdefault(name, []).append(final)
                    where = f"{case} {scale} {name} #{i}"
                    print(f"  {where}: boxes {boxes}")
                    if final is None:
                        fails.append(f"{where}: no tooltip in {FRAMES} frames")
                        continue
                    # The map (480x480 at each UI scale) is centred in the window
                    with Image.open(kept[-1]) as im:
                        px, py = (im.width - 480) // 2 + x, (im.height - 480) // 2 + y
                    if final[0] <= px <= final[2] and final[1] <= py <= final[3]:
                        fails.append(f"{where}: tooltip {final} under the pointer {px},{py} (it takes the mouse: "
                                     f"MouseExited, hidden, shown again)")
                    others = sorted({b for b in shown if b != final})
                    if others:
                        fails.append(f"{where}: other boxes {others} before the tooltip's {final} (a flash)")
                    blank = max(white(k, final) for k in kept[1:]) if len(kept) > 1 else 0
                    if blank > 2:
                        fails.append(f"{where}: {blank} white rows in the tooltip's box (the panel with no page)")
            for name, got in finals.items():
                if got[0] and got[1] and got[0] != got[1]:
                    fails.append(f"{case} {scale} {name}: box {got[0]} then {got[1]} on the next mouse-over (it grows)")
            mid = finals.get("mid", [None])[-1]
            # The map is drawn at the same pixels at each UI scale: the tooltip goes at the same place under its
            # button (the page mixed "size" in UI units with "view-size" in pixels)
            if scale == 1.0:
                home = mid
            elif mid and home and (abs(mid[0] - home[0]) > 3 or abs(mid[1] - home[1]) > 3):
                fails.append(f"{case} {scale} mid: tooltip at {mid[:2]}, at UI scale 1 at {home[:2]} (under its button)")
            if mid and mid[3] - mid[1] > 60 * scale:
                fails.append(f"{case} {scale} mid: box {mid} {mid[3] - mid[1]} px high: a short text wrapped")
            long = finals.get("long", [None])[-1]
            if long and long[2] - long[0] < 250 * scale and long[2] < 620:  # (or cut at the window's edge)
                fails.append(f"{case} {scale} long: box {long} {long[2] - long[0]} px wide, want near 302 CSS px")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.set_cvar("display.uiScale", 1)
        except ProbeError:
            pass
    return fails
