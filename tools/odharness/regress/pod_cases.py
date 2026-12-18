"""ICON-36: /tg/ supply pods that land with no picture (scenes/podfall)."""
import os
import re
import time

import numpy as np
from PIL import Image


def run_podfall(case, golden, odh, Probe, ProbeError, server_log):
    """Rounds of 8 pods made, launched and landed as /tg/'s express console does (see scenes/podfall/scene.dm). After
    each landing the pod's tile must not show the bare floor, and the probe must list no pod sprite without a texture.
    PODFALL_ROUNDS (default 4) rounds; PODFALL_CVARS="k=v,..." more client cvars (a cold cache:
    opendream.rsc_cache=RscCacheNew, lag: net.fakelagmin=0.06)."""
    p = Probe("odprobe", timeout=30)
    extra = sum((["--cvar", c] for c in filter(None, os.environ.get("PODFALL_CVARS", "").split(","))), [])
    rounds = int(os.environ.get("PODFALL_ROUNDS", "4"))
    odh("scene", case, 496, 520, "--od-only", "--wait", 0, "--cvar", p.cvar, *extra)
    # After the start: a server started ahead writes to its own log
    log = server_log()
    fails = []
    missing_total, pods_total = 0, 0
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        # The scene server is reused: podhigh's missile mode must not stay
        p.command("podmode 4 4 0 0")
        # PODFALL_FALL=N: N single pods filmed from launch to landing; a frame with no pod after it first shows
        for t in range(int(os.environ.get("PODFALL_FALL", "0"))):
            d = p.dir / "framedump"
            for f in d.glob("*.png"):
                f.unlink()
            p.framedump(1400, 400, "pods 1")
            files = sorted(d.glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
            seen, gaps = None, []
            for f in files:
                img = np.asarray(Image.open(f).convert("RGB"), dtype=np.int16)
                # The pod magenta; closed, its cyan door under the yellow decal shows light green
                magenta = (img[:, :, 0] > 200) & (img[:, :, 1] < 60) & (img[:, :, 2] > 200)
                green = (img[:, :, 1] > 200) & (img[:, :, 0] > 90) & (img[:, :, 0] < 180) & (img[:, :, 2] < 180)
                pod = (magenta | green).any()
                if pod and seen is None:
                    seen = f.stem
                elif not pod and seen is not None:
                    gaps.append(f.stem)
            print(f"  {case}: fall {t}: {len(files)} frames kept, pod first at {seen}, missing after that {gaps[:10]}")
            if seen is None:
                fails.append(f"{case}: fall {t}: the pod never showed")
            if gaps:
                fails.append(f"{case}: fall {t}: pod not drawn in {len(gaps)} frames after it showed")
            p.command("clearpods")
            time.sleep(0.5)
        for r in range(rounds):
            start = log.stat().st_size
            p.command("pods 8")
            landed = []
            end = time.time() + 20
            while time.time() < end and len(landed) < 8:
                text = log.read_bytes()[start:].decode("utf-8", "replace")
                landed = [tuple(map(int, m)) for m in re.findall(r"POD opened (\d+) (\d+)", text)]
                time.sleep(0.2)
            time.sleep(0.6)
            d = p.dir / "framedump"
            for f in d.glob("*.png"):
                f.unlink()
            p.framedump(1, 1)
            img = np.asarray(Image.open(sorted(d.glob("*.png"))[-1]).convert("RGB"), dtype=np.int16)
            tile_w, tile_h = img.shape[1] / 15, img.shape[0] / 15
            missing = []
            for x, y in landed:
                px = int((x - 1 + 0.5) * tile_w)
                py = int((15 - y + 0.5) * tile_h)
                cell = img[py - 3:py + 4, px - 3:px + 4]
                if (abs(cell - 0x20) < 12).all():
                    missing.append((x, y))
            screen = p.screen()
            blank = [s for s in screen["sprites"] if s.get("icon_state") in ("pod", "pod_door", "decal") and not s.get("w")]
            print(f"  {case}: round {r}: landed {len(landed)}, bare floor at {missing}, pod sprites with no texture "
                  f"{len(blank)}")
            missing_total += len(missing)
            pods_total += len(landed)
            if len(landed) < 8:
                fails.append(f"{case}: round {r}: only {len(landed)} of 8 pods landed")
            if missing:
                fails.append(f"{case}: round {r}: landed pods not drawn at {missing}")
            if blank:
                fails.append(f"{case}: round {r}: {len(blank)} pod sprites with no texture")
            p.command("clearpods")
            time.sleep(float(os.environ.get("PODFALL_GAP", "0.5")))
        print(f"  {case}: {missing_total} of {pods_total} pods not drawn")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_podhigh(case, golden, odh, Probe, ProbeError, server_log):
    """DEV-50: /tg/'s admin pod launcher pods in missile mode with a 3 s fall, from 12 tiles above their landing tile
    (out of the view at the start), deleted on landing (scenes/podfall, verb podmode 12 30 1). Each of 3 pods must be
    drawn in at least a third of the frames of its fall. Before: the client's lookup tree held the pod at the place of
    its first frame (its animate() moves only the drawn look), out of the view, so the map never drew it (the user:
    "every pod after the first is invisible and never shows")."""
    p = Probe("odprobe", timeout=30)
    odh("scene", "podfall", 496, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.command("podmode 12 30 1 " + os.environ.get("PODHIGH_HOLDING", "1"))
        for t in range(3):
            d = p.dir / "framedump"
            for f in d.glob("*.png"):
                f.unlink()
            # 3 s transit, 3 s fall: the frames from 3.2 s to 5.8 s are the fall
            p.framedump(900, 400, "pods 1")
            fall, drawn = 0, 0
            for line in (d / "index.txt").read_text("utf-8").splitlines():
                parts = line.split()
                if len(parts) < 2:
                    continue
                ms = float(parts[1])
                if 3200 <= ms <= 5800:
                    fall += 1
            for f in d.glob("*.png"):
                ms = int(f.stem.split("_")[1])
                if not 3200 <= ms <= 5800:
                    continue
                img = np.asarray(Image.open(f).convert("RGB"), dtype=np.int16)
                magenta = (img[:, :, 0] > 200) & (img[:, :, 1] < 60) & (img[:, :, 2] > 200)
                green = (img[:, :, 1] > 200) & (img[:, :, 0] > 90) & (img[:, :, 0] < 180) & (img[:, :, 2] < 180)
                if (magenta | green).any():
                    drawn += 1
            kept = len([f for f in d.glob("*.png") if 3200 <= int(f.stem.split("_")[1]) <= 5800])
            print(f"  {case}: pod {t}: fall frames {fall}, kept {kept}, pod drawn in {drawn}")
            if kept == 0 or drawn * 3 < kept:
                fails.append(f"{case}: pod {t}: drawn in {drawn} of {kept} kept frames of its fall")
            time.sleep(0.5)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
