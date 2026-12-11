"""SHUTTLE-22: the screen flashes (black, the user: "flash back, no jumping, ship up") when the rider walks on a moving
ship. Scene shuttlewalk: the ship at 0 / 90 / 180 / 33 degrees drifts (0.4, 0.2 t/s) and turns (8 deg/s); the rider
walks round the deck (scene verb patrol, a step each 3 ticks); probe framedump films the window (client fps 60).
Per frame the mean brightness; black: a frame under FLASH_SHARE of the film's median (every frame counted, also one
the same as the one before); other picture: a kept frame whose pixels differ from both neighbours in more than
CHANGED_SHARE while the neighbours are alike. Before (main 62799ccb and the release e5f7b03f): during the glide of
each step on a ship's level the eye's place was taken as a map place off every grid: black. Both camera modes (opendream.shuttle_camera 0 Ship up, 1 World up), smooth rotations off and on.
Counts per 100 rider steps. OD_ROOT points the harness at other binaries (the release, read-only copy).
Numbers: out/shuttleflash/metrics.txt, flash frames out/shuttleflash/<film>_<frame>.png.
"""
import shutil
from pathlib import Path

import numpy as np
from PIL import Image

OUT = Path(__file__).resolve().parent.parent / "out" / "shuttleflash"
ANGLES = (0, 90, 180, 33)
FRAMES = 150
STEPS = 16
FLASH_SHARE = 0.6
CHANGED_SHARE = 0.5


def frame_means(dump_dir, files):
    """The mean brightness of every frame of the dump (index.txt: a frame the same as the one before is not kept)"""
    kept = {int(f.stem.split("_")[0]): float(np.asarray(Image.open(f).convert("L")).mean()) for f in files}
    index = dump_dir / "index.txt"
    if not index.exists():
        return list(kept.values())
    means, last = [], None
    for ln in index.read_text().splitlines():
        parts = ln.split()
        if not parts or not parts[0].isdigit():
            continue
        last = kept.get(int(parts[0]), last)
        if last is not None:
            means.append(last)
    return means


def analyse(files, dump_dir):
    """(black frames, odd frames, frames, means) of a film. Black: a frame under FLASH_SHARE of the film's median
    brightness (every frame, also one held the same as the one before)."""
    all_means = frame_means(dump_dir, files)
    median = float(np.median(all_means)) if all_means else 0
    black = [i for i, m in enumerate(all_means) if m < FLASH_SHARE * median]
    imgs = [np.asarray(Image.open(f).convert("L"), dtype=np.int16) for f in files]
    means = [float(a.mean()) for a in imgs]
    odd = []
    for i in range(1, len(imgs) - 1):
        a, b, c = imgs[i - 1], imgs[i], imgs[i + 1]
        if a.shape != b.shape or b.shape != c.shape:
            continue
        near = float((np.abs(a - c) > 40).mean())
        diff = min(float((np.abs(b - a) > 40).mean()), float((np.abs(b - c) > 40).mean()))
        if diff > CHANGED_SHARE and near < 0.2:
            odd.append(i)
    return black, odd, len(all_means), all_means


def run_shuttleflash(case, golden, odh, Probe, ProbeError):
    OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=20)
    odh("scene", "shuttlewalk", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    lines, fails = [], []
    total_black = total_odd = total_steps = 0
    try:
        p.wait_ready()
        for camera in (0, 1):
            for smooth in ("false", "true"):
                p.set_cvar("opendream.shuttle_camera", str(camera))
                p.set_cvar("opendream.smooth_rotate", smooth)
                for a in ANGLES:
                    label = f"{'ship up' if camera == 0 else 'world up'} smooth {smooth} {a} deg"
                    p.command("spin 0 0 0")
                    p.command(f"pose 30 30 {a}")
                    p.command("put 21 20 2")
                    p.command("spin 0.4 0.2 8")
                    p.framedump(FRAMES, FRAMES, f"patrol {STEPS} 3")
                    files = sorted((p.dir / "framedump").glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
                    black, odd, n, means = analyse(files, p.dir / "framedump")
                    total_black += len(black)
                    total_odd += len(odd)
                    total_steps += STEPS
                    tag = label.replace(" ", "_")
                    for i in odd[:4]:
                        shutil.copy(files[i], OUT / f"{tag}_{i}.png")
                        shutil.copy(files[i - 1], OUT / f"{tag}_{i}_before.png")
                    dark = [f for f in files if float(np.asarray(Image.open(f).convert("L")).mean()) < FLASH_SHARE * float(np.median(means))]
                    if dark:
                        shutil.copy(dark[0], OUT / f"{tag}_black.png")
                    line = (f"{label}: {n} frames, black {len(black)} {black[:6]}, other picture {len(odd)} {odd[:6]}, "
                            f"mean {min(means):.0f}-{max(means):.0f}")
                    lines.append(line)
                    print(f"  {case}: {line}")
        p.command("spin 0 0 0")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    per100 = 100 / max(total_steps, 1)
    summary = (f"all: {total_steps} rider steps, black frames {total_black} ({total_black * per100:.1f} per 100 steps), "
               f"other-picture frames {total_odd} ({total_odd * per100:.1f} per 100 steps)")
    lines.append(summary)
    print(f"  {case}: {summary}")
    (OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    if total_black or total_odd:
        fails.append(f"{case}: {summary}")
    return fails
