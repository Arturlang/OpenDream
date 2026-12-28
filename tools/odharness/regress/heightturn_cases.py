"""heightwear and emisturn: worn overlays of each kind, see run_pictures().

heightturn: scenes/heightturn, /tg/ humans of five heights (displacement filters on their overlays) that are also
resized, lying or turned. byond*.png are DreamSeeker shots at two screen pixels per map pixel.

With "Smooth rotations" off, every map pixel must match BYOND, for KEEP_TOGETHER mobs with and without PIXEL_SCALE.
With it on the edges look different, so three things are measured on each mob:
  halo:  pixels brighter than anything near that place in BYOND's pictures (blending with the floor can't cause that)
  sharp: contrast between neighbouring pixels, relative to BYOND's
  shift: distance between the middle of the mob and BYOND's, in map pixels
"""
import time
from pathlib import Path

import numpy as np
from PIL import Image

SCENE = Path(__file__).resolve().parent.parent / "scenes" / "heightturn"
CVAR = "opendream.smooth_rotate"
HEIGHTS = ("medium", "short", "tall", "tallest", "dwarf")
TURNS = ("plain", "1.25x", "0.8x", "lying", "1.25x lying", "turned 30", "turning", "1.25x turned 30")
# At 1.25x some pixel centres are right on a texel border, and BYOND isn't consistent about which texel it uses
TIES = {"1.25x", "1.25x lying"}
TIE_PIXELS = 50
FLOOR = (0x3C, 0x46, 0x50)
W, H = 1088, 704


def reference(name):
    """BYOND's window has a scroll bar, so its map starts 9 rows higher than the client area"""
    return np.asarray(Image.open(SCENE / name).convert("RGB")).astype(int)[22:22 + H, 8:8 + W]


def cells(img):
    for r, height in enumerate(HEIGHTS):
        for c, turn in enumerate(TURNS):
            yield height, turn, img[128 * r + 16:128 * r + 144, 128 * c + 32:128 * c + 160]


def unlike(a, b):
    return int((np.abs(a - b)[1::2, 1::2].max(axis=2) > 40).sum())


def unlike_all(a, b):
    return int((np.abs(a - b).max(axis=2) > 40).sum())


def halo(a, b):
    pad = np.pad(b, ((5, 5), (5, 5), (0, 0)), mode="edge")
    top = np.max([pad[5 + y:5 + y + b.shape[0], 5 + x:5 + x + b.shape[1]] for y in range(-5, 6) for x in range(-5, 6)], axis=0)
    return int((a > top + 12).any(axis=2).sum())


def contrast(a):
    return np.abs(np.diff(a, axis=0)).sum() + np.abs(np.diff(a, axis=1)).sum()


def middle(a):
    ys, xs = np.nonzero(np.abs(a - FLOOR).max(axis=2) > 24)
    return np.array((xs.mean(), ys.mean())) / 2 if len(xs) else np.array((0.0, 0.0))


def check_off(img, want):
    fails = []
    for (height, turn, a), (_, _, b) in zip(cells(img), cells(want)):
        n = unlike(a, b)
        if n > (TIE_PIXELS if turn in TIES else 3):
            fails.append(f"{height} {turn}: {n} map px unlike BYOND")
    return fails


def check_on(img, want, crisp, sharp):
    fails = []
    for (height, turn, a), (_, _, b), (_, _, c) in zip(cells(img), cells(want), cells(crisp)):
        if turn in ("plain", "lying"):
            if n := unlike(a, b):
                fails.append(f"{height} {turn}: {n} map px unlike BYOND")
            continue
        h, s, d = halo(a, c), contrast(a) / contrast(b), np.abs(middle(a) - middle(b)).max()
        if h > 16 or s < sharp or d > 0.5:
            fails.append(f"{height} {turn}: halo {h} px, sharpness {s:.2f} of BYOND's, {d:.2f} px off")
    return fails


def run_pictures(case, odh, Probe, ProbeError, window, size, view, columns, lying, soft, place=middle, also=None):
    """Compares each mob of a scene with BYOND's picture. The mobs are 32x32, on every second tile, at map zoom 1.
    lying: columns or rows that must also match with "Smooth rotations" on
    soft: cells drawn bilinear. Only their position is compared, since BYOND darkens the edge of a stretched icon
    place: finds the middle of a mob
    also(probe, BYOND's picture): extra checks after the pictures"""
    w, h = size
    p = Probe("odprobe", timeout=10)
    odh("scene", case, *window, "--od-only", "--wait", 0, "--cvar", p.cvar)
    want = np.asarray(Image.open(SCENE.parent / case / "byond.png").convert("RGB")).astype(int)[22:22 + h - 16, 8:8 + w]
    fails = []

    def check(img, on):
        bad = []
        for r in range((view[1] - 1) // 2):
            for c in range((view[0] - 1) // 2):
                a, b = (i[64 * r + 16:64 * r + 80, 64 * c + 16:64 * c + 80] for i in (img, want))
                n, turn = unlike_all(a, b), columns(r, c)
                if turn in soft or (r, c) in soft or (on and turn not in lying):
                    d = np.abs(place(a) - place(b)).max() * 2
                    if d > 0.75:
                        bad.append(f"row {r + 1} column {c + 1}, {turn}: {d:.1f} px off")
                elif n > (160 if turn == "scaled" else 3):
                    bad.append(f"row {r + 1} column {c + 1}, {turn}: {n} px unlike BYOND")
        return bad

    try:
        p.wait_ready()
        for on in (False, True):
            p.set_cvar(CVAR, "true" if on else "false")
            end = time.time() + 6
            while True:
                p.framedump(2, 2)
                files = sorted((p.dir / "framedump").glob("*.png"))
                img = np.asarray(Image.open(files[-1]).convert("RGB")).astype(int) if files else None
                bad = check(img, on) if img is not None and img.shape == (h, w, 3) else ["no frame"]
                if not bad or time.time() > end:
                    break
                time.sleep(0.2)
            label = f"smooth rotations {'on' if on else 'off'}"
            print(f"  {case}: {label}: {len(bad)} mobs wrong")
            fails += [f"{case}: {label}: {b}" for b in bad]
        if also:
            fails += [f"{case}: clicks: {b}" for b in also(p, want)]
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_heightwear(case, golden, odh, Probe, ProbeError):
    """Every kind of worn overlay from /tg/, on short and tallest mobs"""
    turns = ("plain", "scaled", "0.8x", "lying", "turned 30")
    soft = {(r, c) for r in (8, 9) for c in range(10) if c % 5 in (1, 2, 4)}  # rows without a PIXEL_SCALE group
    return run_pictures(case, odh, Probe, ProbeError, (688, 903), (672, 864), (21, 27), lambda r, c: turns[c % 5],
                        ("plain", "lying"), soft)


def run_emisturn(case, golden, odh, Probe, ProbeError):
    """An overlay on the clothes that leaves the group (KEEP_APART) ignores the mob's transform"""
    turns = ("lying", "scaled", "lying", "turned 30", "moved", "plain")
    return run_pictures(case, odh, Probe, ProbeError, (752, 455), (736, 416), (23, 13), lambda r, c: turns[r],
                        ("plain", "lying", "moved"), {(r, c) for r in (1, 3) for c in (2, 3)})


def run_heightturn(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", case, 1104, 743, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []

    def look(label, check):
        end = time.time() + 6
        bad = ["no frame"]
        while True:
            p.framedump(2, 2)
            files = sorted((p.dir / "framedump").glob("*.png"))
            if files:
                img = np.asarray(Image.open(files[-1]).convert("RGB")).astype(int)
                bad = check(img) if img.shape == (H, W, 3) else [f"frame of {img.shape[1]}x{img.shape[0]}, want {W}x{H}"]
            if not bad or time.time() > end:
                break
            time.sleep(0.2)
        print(f"  {case}: {label}: {len(bad)} of {len(HEIGHTS) * len(TURNS)} mobs wrong")
        fails.extend(f"{case}: {label}: {b}" for b in bad)

    crisp = reference("byond.png")
    try:
        p.wait_ready()
        for flags, picture, sharp in (("PIXEL_SCALE", "byond.png", 0.7), ("no PIXEL_SCALE", "byond_SMOOTH.png", 0.85)):
            want = reference(picture)
            if flags == "no PIXEL_SCALE":
                p.command("nopixelscale")
            p.set_cvar(CVAR, "false")
            look(f"{flags}, smooth rotations off", lambda img: check_off(img, want))
            p.set_cvar(CVAR, "true")
            end = time.time() + 5
            while p.send("perf").get("map_scale", 0) <= 1 and time.time() < end:
                time.sleep(0.1)
            look(f"{flags}, smooth rotations on", lambda img: check_on(img, want, crisp, sharp))
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


# The cells of scenes/filterturn that are clicked: a shadow, a shadow to the side, an alpha mask, the objectify smite
CLICKED = [(r, c) for r in (1, 4, 5, 7) for c in (1, 2, 3, 5, 7, 11, 12)
           if r > 4 or c < 12]  # the shadow is clickable on mobs drawn from a render target


def middle_unshadowed(a):
    """The middle of the mob, ignoring the soft edge of its shadow"""
    ys, xs = np.nonzero(a.max(axis=2) > 100)
    return np.array((xs.mean(), ys.mean())) / 2 if len(xs) else np.array((0.0, 0.0))


def clicks_like_picture(p, want):
    """Clicks must hit the mob where BYOND draws it and nowhere else (the shadow isn't clickable)"""
    drawn = want.max(axis=2) > 100
    fails = []
    for r, c in CLICKED:
        left, top, step = 64 * (c - 1) + 16, 64 * (r - 1) + 16, 3
        names = iter(p.pickgrid(left + 1, top + 1, left + 63, top + 63, step))
        missed = stray = body = 0
        for y in range(top + 1, top + 63, step):
            for x in range(left + 1, left + 63, step):
                hit = next(names, None) == f"f{r}_{c}"
                near = drawn[y - 1:y + 2, x - 1:x + 2]
                body += near.all()
                missed += near.all() and not hit
                stray += hit and not near.any()
        if missed or stray or not body:
            fails.append(f"row {r} column {c}: {missed} of {body} points on the mob miss it, {stray} points off it take it")
    print(f"  filterturn: clicks: {len(fails)} of {len(CLICKED)} mobs wrong")
    return fails


def run_filterturn(case, golden, odh, Probe, ProbeError):
    """Drop shadows, alpha masks and pixel offsets, still and animated, on lying mobs: TGMC's jump, /tg/'s objectify"""
    def turn(r, c):
        return {4: "upside down", 9: "turned 30", 10: "scaled"}.get(c, "plain" if c in (0, 5) else "lying")
    return run_pictures(case, odh, Probe, ProbeError, (880, 583), (864, 544), (27, 17), turn,
                        ("plain", "lying", "upside down"), set(), middle_unshadowed, clicks_like_picture)
