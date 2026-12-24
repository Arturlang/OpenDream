"""Cases for the kept picture of the static lights, using scenes/keptlight."""
import os
import re
import time

import numpy as np

# (act, seconds to wait after it, client cvars to set first)
ACTS = [
    ("off", 0, {}), ("on", 0, {}), ("colour", 0, {}), ("range", 0, {}), ("moved", 0, {}), ("new", 0, {}), ("del", 0, {}),
    ("blink", 0.8, {}), ("wall", 0, {}), ("wallgone", 0, {}), ("open", 0, {}), ("close", 0, {}),
    ("east", 0.3, {}), ("west", 0.3, {}), ("north", 0.3, {}), ("diagonal", 0.3, {}), ("walls", 0.3, {}),
    ("cart", 0.8, {}), ("east", 0.3, {}), ("cartgone", 0, {}),
    ("flicker", 0.6, {"opendream.light_anim": "true"}), ("west", 0.3, {}), ("steady", 0.8, {}),
    ("dark", 0, {}), ("west", 0.3, {}), ("darkgone", 0, {}),
    ("jump", 0, {}), ("near", 0, {}), ("down", 0, {}), ("diagonal", 0.3, {}), ("up", 0, {}),
    ("viewbig", 0.3, {}), ("west", 0.3, {}), ("viewsmall", 0.3, {}),
    ("west", 0.3, {"opendream.light_feather": "0"}), ("west", 0.3, {"opendream.light_feather": "0.6"}),
    ("on", 0, {"opendream.light_wall_fade": "true"}), ("on", 0, {"opendream.light_wall_fade": "false"}),
    ("on", 0, {"opendream.engine_light_soft_edge": "false"}), ("on", 0, {"opendream.engine_light_soft_edge": "true"}),
    ("on", 0, {"opendream.light_look": "0"}), ("off", 0, {"opendream.light_look": "1"}),
]


def _start(p, odh):
    odh("scene", "keptlight", 640, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
    p.wait_ready()
    p.set_cvar("opendream.engine_lighting", "true")
    p.set_cvar("opendream.light_look", "1")
    p.set_cvar("opendream.light_anim", "false")
    p.set_cvar("opendream.light_keep", "true")
    p.send("keptlight", "break", "off")
    p.framewatch(10)


def _end(p):
    try:
        for name, value in (("light_keep_verify", "false"), ("light_keep", "true"), ("light_look", "0"),
                            ("light_feather", "0"), ("light_wall_fade", "false"), ("light_anim", "false"),
                            ("engine_light_soft_edge", "true"), ("engine_lighting", "false")):
            p.set_cvar("opendream." + name, value)
        p.send("keptlight", "break", "off")
    except Exception:  # noqa: BLE001 - the client may be gone
        pass


def run_keptlight(case, golden, odh, Probe, ProbeError, server_log):
    """Compares the kept lights to a full redraw every frame while lights, walls and the view change.
    KEPTLIGHT_BREAK=lights or walls makes the client miss those changes, which should fail."""
    p = Probe("odprobe", timeout=15)
    fails = []

    def did(name):
        return len(re.findall(rf"KEPTLIGHT did {name}\b", server_log().read_text("utf-8", "replace")))

    try:
        _start(p, odh)
        p.set_cvar("opendream.light_keep_verify", "true")
        p.send("keptlight", "break", os.environ.get("KEPTLIGHT_BREAK", "off"))
        p.send("keptlight", "reset")
        p.framewatch(10)
        last = p.send("keptlight")
        for name, wait, cvars in ACTS:
            for cvar, value in cvars.items():
                p.set_cvar(cvar, value)
            before = did(name)
            p.command(f"act {name}")
            end = time.time() + 6
            while did(name) == before and time.time() < end:
                time.sleep(0.03)
            if did(name) == before:
                fails.append(f"{case}: {name}: not done")
            time.sleep(wait)
            p.framewatch(8)
            now = p.send("keptlight")
            frames = now["verified"] - last["verified"]
            if now["differ"] > last["differ"]:
                fails.append(f"{case}: {name} {cvars or ''}: {now['differ'] - last['differ']} of {frames} frames differ: "
                             f"{now['last']}")
            if frames < 1 and name != "dark" and cvars.get("opendream.light_look") != "0" and not now["fallback"]:
                fails.append(f"{case}: {name}: no frame checked")
            last = now
        share = last["pixels_off"] / max(1, last["pixels"])
        print(f"  {case}: {len(ACTS)} changes, {last['verified']} frames checked, {last['differ']} off by more than 1, worst "
              f"{last['worst']} of 255, {share:.4%} of the pixels off at all, fallback {last['fallback']}")
        if last["verified"] < 200:
            fails.append(f"{case}: only {last['verified']} frames checked")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        _end(p)
    return fails


def run_keptlightcount(case, golden, odh, Probe, ProbeError):
    """Counts how much is redrawn while standing and gliding. KEPTLIGHT_OLD=1 turns the kept picture off and should fail."""
    p = Probe("odprobe", timeout=15)
    fails = []
    keys = ("cells", "quads", "live")
    try:
        _start(p, odh)
        p.set_cvar("opendream.light_keep", "false" if os.environ.get("KEPTLIGHT_OLD") == "1" else "true")
        p.framewatch(10)

        def cost(command, secs):
            a = p.send("keptlight")
            if command:
                p.command(command)
            time.sleep(secs)
            b = p.send("keptlight")
            return {k: b[k] - a[k] for k in keys} | {"frames": b["frames"] - a["frames"], "lights": b["lights"]}

        # A walk of 6 tiles brings in 6 columns of 17 tiles
        for name, command, secs, most in (("walking", "act east", 2, 6 * 18), ("one lamp off", "act off", 0.5, 330),
                                          ("flicker", "act flicker", 0.8, 700)):
            if name == "flicker":
                p.command("act on")
                p.set_cvar("opendream.light_anim", "true")
                time.sleep(0.8)
            c = cost(command, secs)
            print(f"  {case}: {name}: {c['cells']} tiles redrawn with {c['quads']} quads in {c['frames']} frames, "
                  f"{c['live']} drawn live, {c['lights']} lights")
            # Nothing moves after a lamp goes out, so most of those frames are held
            if c["frames"] < (1 if name == "one lamp off" else 5):
                fails.append(f"{case}: {name}: only {c['frames']} frames from the kept picture")
            if c["cells"] > most:
                fails.append(f"{case}: {name}: {c['cells']} tiles redrawn (at most {most})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        _end(p)
    return fails
