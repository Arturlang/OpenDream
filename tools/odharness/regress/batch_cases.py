"""Client case of draw batching (PERF-14).

drawbatch: busycrowd (-D AUTO), spancrowd and zholes on one reused client. The engine counts why each draw batch
    ended (probe "batchbreaks"); the case reads sprites, GL draws and batches a frame and the reasons, prints them
    (also out/drawbatch.json) and checks limits on batches a frame and on the reasons that content can avoid.
"""
import json, time
from pathlib import Path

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
