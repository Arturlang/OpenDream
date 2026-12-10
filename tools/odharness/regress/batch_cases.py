"""Client case of draw batching (PERF-14).

coloratlas: colour-matrix frames on atlas pages (run_coloratlas).
drawbatch: busycrowd (-D AUTO), spancrowd and zholes on one reused client. The engine counts why each draw batch
    ended (probe "batchbreaks"); the case reads sprites, GL draws and batches a frame and the reasons, prints them
    (also out/drawbatch.json) and checks limits on batches a frame and on the reasons that content can avoid.
"""
import json, time
from pathlib import Path

import numpy as np
from PIL import Image

OUT = Path(__file__).resolve().parent.parent / "out"

SCENES = (("busycrowd", 500, ("-D", "AUTO")), ("spancrowd", 500, ()), ("zholes", 400, ()))

# Batches a full frame, at most (window, UI included). Old (main e5f7b03f): busycrowd 386-428 (keep-together group
# textures: no change), spancrowd 19-20 (12 of them a change of icon file), zholes 17.
LIMITS = {"busycrowd": 480, "spancrowd": 25, "zholes": 20}
# GL state calls for batches a frame (texture binds, batch uniforms, blend). Old: 12-13 a batch, each time all.
# A render target pass sets them all again for its first batch.
STATE_CALLS_MAX = {"busycrowd": 3000, "spancrowd": 150, "zholes": 250}


def measure(p, frames=30):
    """Per frame numbers over the next drawn frames: {sprites, gl_draws, batches, reasons{}}"""
    p.framewatch(10)  # Pools, planes and shared frames settle
    a = p.send("batchbreaks", "get")
    p.framewatch(frames)
    b = p.send("batchbreaks", "get")
    n = max(1, b["clyde_frames"] - a["clyde_frames"])
    drawn = max(1, b["frames_rendered"] - a["frames_rendered"])
    reasons = {k: (b["reasons"][k] - a["reasons"].get(k, 0)) / n for k in b["reasons"]}
    return {"frames": n, "drawn": drawn, "held": b["frames_held"] - a["frames_held"],
            "sprites": (b["sprites_drawn"] - a["sprites_drawn"]) / drawn,
            "gl_draws": (b["gl_draws"] - a["gl_draws"]) / n, "batches": (b["batches"] - a["batches"]) / n,
            "quads": (b["clyde_draws"] - a["clyde_draws"]) / n,
            "state_calls": (b["state_calls"] - a["state_calls"]) / n, "reasons": reasons}


def line(name, m):
    top = sorted(((v, k) for k, v in m["reasons"].items() if v >= 0.5), reverse=True)
    total = max(1e-9, sum(m["reasons"].values()))
    return (f"  {name}: sprites {m['sprites']:.0f}, quads {m['quads']:.0f}, gl draws {m['gl_draws']:.0f}, "
            f"batches {m['batches']:.0f} a frame ({m['frames']} frames, {m['drawn']} drawn), "
            f"GL state calls {m['state_calls']:.0f}; ends: " +
            ", ".join(f"{k} {v:.0f} ({100 * v / total:.0f}%)" for v, k in top))


def wait_crowd(p):
    deadline = time.time() + 10
    while time.time() < deadline:
        sprites = p.screen()["sprites"]
        states = [s.get("icon_state") for s in sprites if not s.get("maptext")]
        if states.count("light") >= 60 and states.count(None) >= 61:
            return
        time.sleep(0.1)


def frame_dump(p):
    d = p.dir / "framedump"
    for f in d.glob("*.png"):
        f.unlink()
    p.framedump(1, 1)
    files = sorted(d.glob("*.png"))
    return np.asarray(Image.open(files[-1]).convert("RGBA"), dtype=np.int16) if files else None


def run_coloratlas(case, golden, odh, Probe, ProbeError):
    """scenes/coloratlas: sprites with colour matrices (32x32, 32x48, 64x64; offset, half alpha, turned, scaled, an
    overlay). Their frames are drawn once with the matrix; on atlas pages, sprites of one page draw in one batch.
    The frame must be the same with the atlas off (each frame its own render target, as before) and on, and the
    texture changes to colour frames fewer."""
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, shots, kinds = [], {}, {}
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        for mode in ("off", "on"):
            p.send("coloratlas", mode)
            p.framewatch(5)  # Frames made again, all looks in
            p.send("texkinds", "on")
            p.framewatch(10)
            k = p.send("texkinds", "get")
            p.send("texkinds", "off")
            kinds[mode] = {key: v / 10 for key, v in k.items() if key.startswith(("change to", "sprites"))}
            shots[mode] = frame_dump(p)
        state = p.send("coloratlas", "get")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    off, on = shots["off"], shots["on"]
    if off is None or on is None:
        return [f"{case}: no frame dumped"]
    for mode, img in shots.items():
        Image.fromarray(np.uint8(img)).save(OUT / f"{case}_{mode}.png")
    diff = np.abs(off - on).max(axis=2)
    changed = int((diff > 0).sum())
    sprites = kinds["on"].get("sprites color", 0) + kinds["on"].get("sprites color+smooth", 0)
    print(f"  {case}: colour sprites {sprites:.0f} a frame; texture changes to colour frames off "
          f"{kinds['off'].get('change to color', 0):.0f}, on {kinds['on'].get('change to color', 0):.0f}; "
          f"pixels changed {changed} (max {int(diff.max())}); atlas {state}")
    if sprites < 28:
        fails.append(f"{case}: {sprites:.0f} colour sprites a frame, want the scene's 28")
    if changed:
        Image.fromarray(np.uint8(np.clip(diff * 8, 0, 255))).save(OUT / f"{case}_diff.png")
        fails.append(f"{case}: {changed} pixels differ with the atlas on (max {int(diff.max())}; out/{case}_diff.png)")
    # Off: each colour sprite its own texture; on: one a page (a page a frame size), other sprites between
    if kinds["on"].get("change to color", 0) > 14:
        fails.append(f"{case}: {kinds['on'].get('change to color', 0):.0f} texture changes to colour frames a frame, "
                     "want 14 or less (off: about 23)")
    return fails


def run_drawbatch(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=20)
    fails, results = [], {}
    for scene, size, extra in SCENES:
        odh("scene", scene, size, size, "--od-only", "--wait", 0, *extra, "--cvar", p.cvar)
        try:
            p.wait_ready()
            p.set_cvar("opendream.perf_display", 0)
            if scene == "busycrowd":
                wait_crowd(p)
            p.send("batchbreaks", "detail")
            m = measure(p)
            p.send("batchbreaks", "off")
        except ProbeError as e:
            fails.append(f"{case}: {scene}: probe: {e}")
            continue
        results[scene] = m
        print(line(scene, m))
        # Texture binds, batch uniforms and blend only when they change
        if m["state_calls"] > STATE_CALLS_MAX[scene]:
            fails.append(f"{case}: {scene}: {m['state_calls']:.0f} GL state calls for batches a frame, "
                         f"want {STATE_CALLS_MAX[scene]} or less")
        if m["batches"] > LIMITS[scene]:
            fails.append(f"{case}: {scene}: {m['batches']:.0f} batches a frame, want {LIMITS[scene]} or less")
    (OUT / "drawbatch.json").write_text(json.dumps(results, indent=1), "utf-8")
    return fails
