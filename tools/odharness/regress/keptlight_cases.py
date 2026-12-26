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
    ("west", 0.3, {"opendream.light_feather": "0"}), ("west", 0.3, {"opendream.light_feather": "1"}),
    ("west", 0.3, {"opendream.light_feather": "0.6"}),
    ("west", 0.3, {"opendream.light_size": "0"}), ("west", 0.3, {"opendream.light_size": "0.1"}),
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
    p.set_cvar("opendream.light_feather", "0.5")
    p.send("keptlight", "break", "off")
    p.framewatch(10)


def _end(p):
    try:
        for name, value in (("light_keep_verify", "false"), ("light_keep", "true"), ("light_look", "0"),
                            ("light_feather", "0"), ("light_size", "0.1"), ("light_wall_fade", "true"), ("light_anim", "false"),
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


def run_holdwalk(case, golden, odh, Probe, ProbeError, server_log):
    """Frames of a glide that move nothing by a whole pixel show the last image again, and it's the one a full draw gives.
    HOLDWALK_OLD=1 draws them all, HOLDWALK_BREAK=1 doesn't put the eye on whole pixels: both should fail."""
    p = Probe("odprobe", timeout=15)
    fails = []

    def act(name, wait):
        seen = len(re.findall(rf"KEPTLIGHT did {name}\b", server_log().read_text("utf-8", "replace")))
        p.command(f"act {name}")
        end = time.time() + 6
        while len(re.findall(rf"KEPTLIGHT did {name}\b", server_log().read_text("utf-8", "replace"))) == seen and time.time() < end:
            time.sleep(0.03)
        time.sleep(wait)

    try:
        _start(p, odh)
        act("rays", 0.2)
        p.set_cvar("opendream.hold_walk", "false" if os.environ.get("HOLDWALK_OLD") == "1" else "true")
        p.send("holdwalk", "break", "on" if os.environ.get("HOLDWALK_BREAK") == "1" else "off")
        p.framewatch(10)
        # 3 tiles at 64 pixels a second, with several frames for each pixel
        p.set_cvar("display.vsync", "false")
        a = p.send("holdwalk")
        act("slow", 0.1)
        b = p.send("holdwalk")
        drawn, held = b["drawn"] - a["drawn"], b["held"] - a["held"]
        print(f"  {case}: a glide of 96 pixels: {drawn} frames drawn, {held} held")
        if not 90 <= drawn <= 125 or held < 100:
            fails.append(f"{case}: {drawn} frames drawn and {held} held for 96 pixels (want about 100 drawn, the rest held)")
        p.set_cvar("opendream.hold_verify", "true")
        p.send("holdwalk", "reset")
        last = p.send("holdwalk")
        for name, look in (("west", "1"), ("north", "1"), ("walls", "1"), ("cart", "1"), ("open", "1"), ("diagonal", "1"),
                           ("torch", "1"), ("east", "1"), ("west", "0"), ("north", "0"), ("close", "0"), ("diagonal", "0")):
            p.set_cvar("opendream.light_look", look)
            act(name, 0.2)
            now = p.send("holdwalk")
            if now["differ"] > last["differ"]:
                fails.append(f"{case}: {name}, look {look}: {now['differ'] - last['differ']} of {now['verified'] - last['verified']} "
                             f"held frames differ: {now['last']}")
            last = now
        print(f"  {case}: {last['verified']} held frames drawn again, {last['differ']} differ")
        if last["verified"] < 200:
            fails.append(f"{case}: only {last['verified']} held frames checked")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.set_cvar("opendream.hold_verify", "false")
            p.set_cvar("opendream.hold_walk", "false")
            p.set_cvar("display.vsync", "true")
            p.send("holdwalk", "break", "off")
        except Exception:  # noqa: BLE001 - the client may be gone
            pass
        _end(p)
    return fails


def run_holdeye(case, golden, odh, Probe, ProbeError, server_log):
    """The sight shading follows the glide more closely than the sprites do. Without hold_walk, a frame where only the
    shading moved has to be drawn: each held frame of a slow glide is the one a full draw gives."""
    p = Probe("odprobe", timeout=15)
    fails = []

    def act(name):
        def count():
            return len(re.findall(rf"KEPTLIGHT did {name}\b", server_log().read_text("utf-8", "replace")))

        seen = count()
        p.command(f"act {name}")
        end = time.time() + 6
        while count() == seen and time.time() < end:
            time.sleep(0.03)
        if count() == seen:
            fails.append(f"{case}: {name}: not done")

    try:
        _start(p, odh)
        act("rays")
        p.set_cvar("opendream.hold_walk", "false")
        p.set_cvar("display.vsync", "false")
        p.set_cvar("opendream.hold_verify", "true")
        p.framewatch(10)
        for look in ("0", "1"):
            p.set_cvar("opendream.light_look", look)
            p.send("holdwalk", "reset")
            act("slow")
            time.sleep(0.3)
            r = p.send("holdwalk")
            print(f"  {case}: look {look}: {r['verified']} held frames drawn again, {r['differ']} differ")
            if r["differ"] or r["verified"] < 10:
                fails.append(f"{case}: look {look}: {r['differ']} of {r['verified']} held frames differ: {r['last']}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.set_cvar("opendream.hold_verify", "false")
            p.set_cvar("display.vsync", "true")
        except Exception:  # noqa: BLE001 - the client may be gone
            pass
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
        # The scene's lights and walls can still be arriving
        cells, end = -1, time.time() + 5
        while time.time() < end and (now := p.send("keptlight")["cells"]) != cells:
            cells = now
            time.sleep(0.4)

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
