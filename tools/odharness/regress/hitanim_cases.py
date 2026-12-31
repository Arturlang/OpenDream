"""The attack, pick up and drop animations of /tg/ and TGMC, using scenes/hitanim."""
import os
import re
import time

import numpy as np
from PIL import Image

# pixel_x of the mob during one lunge, filmed in BYOND
LUNGE = (-2, 4)


def _frame(p):
    d = p.dir / "framedump"
    for f in d.glob("*.png"):
        f.unlink()
    p.framedump(1, 1)
    files = sorted(d.glob("*.png"))
    return np.asarray(Image.open(files[-1]).convert("RGB"), dtype=np.int16)


def run_planekeep(case, golden, odh, Probe, ProbeError, server_log):
    """While something small animates, only its own plane and the ones that show it are drawn again
    (opendream.plane_hold). Each frame is drawn in full as well: not a pixel may differ. Then the switch "planehold
    break", which keeps planes that changed, must be found by that check, and a click must find the same atoms with
    kept planes as without. PLANEKEEP_OLD=1: the option is off."""
    p = Probe("odprobe", timeout=15)
    fails = []

    def act(name):
        seen = len(re.findall(rf"HITANIM did {name}\b", server_log().read_text("utf-8", "replace")))
        p.command(f"act {name}")
        end = time.time() + 12
        while time.time() < end:
            if len(re.findall(rf"HITANIM did {name}\b", server_log().read_text("utf-8", "replace"))) > seen:
                return
            time.sleep(0.03)
        fails.append(f"{case}: {name}: not done")

    def picks():
        found = []
        for x in range(24, 600, 64):
            for y in range(24, 470, 64):
                r = p.pick(x, y)
                found.append((x, y, r.get("name"), r.get("icon_x"), r.get("icon_y")))
        return found

    try:
        odh("scene", "hitanim", 640, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_look", "1")
        keep = "false" if os.environ.get("PLANEKEEP_OLD") else "true"
        p.set_cvar("opendream.plane_hold", keep)
        p.framewatch(20)
        for name in ("body", "vishit", "imagehit", "pick", "drop", "blink", "group", "under", "lamp"):
            p.send("planehold", "verify", "on")
            a = p.send("planehold", "get")
            act(name)
            b = p.send("planehold", "get")
            p.send("planehold", "verify", "off")
            frames = b["frames_rendered"] - a["frames_rendered"]
            held, drawn = b["held"] - a["held"], b["drawn"] - a["drawn"]
            print(f"  {case}: {name}: {frames} frames, a frame {drawn / max(frames, 1):.1f} planes drawn, {held / max(frames, 1):.1f} kept; "
                  f"{b['compared']} compared, {b['differ']} differ")
            if b["differ"] or b["compared"] < 3:
                fails.append(f"{case}: {name}: {b['differ']} of {b['compared']} frames differ: {b['last']}")
            if held < 2 * frames:
                fails.append(f"{case}: {name}: {held / max(frames, 1):.1f} planes kept a frame, want 2 or more")
        with_kept = picks()
        p.set_cvar("opendream.plane_hold", "false")
        p.framewatch(5)
        if picks() != with_kept:
            fails.append(f"{case}: clicks find other atoms with kept planes")
        p.set_cvar("opendream.plane_hold", keep)
        p.framewatch(5)
        p.send("planehold", "break", "on")
        p.send("planehold", "verify", "on")
        act("vishit")
        broken = p.send("planehold", "get")
        print(f"  {case}: with the break {broken['differ']} of {broken['compared']} frames differ")
        if not broken["differ"]:
            fails.append(f"{case}: the check didn't find planes that were kept wrongly")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        for args in (("planehold", "break", "off"), ("planehold", "verify", "off")):
            try:
                p.send(*args)
            except Exception:  # noqa: BLE001 - the client may be gone
                pass
        for name, value in (("opendream.plane_hold", "true"), ("opendream.light_look", "0"), ("opendream.engine_lighting", "false")):
            try:
                p.set_cvar(name, value)
            except Exception:  # noqa: BLE001 - the client may be gone
                pass
    return fails


def run_hitsmooth(case, golden, odh, Probe, ProbeError, server_log):
    """With Smooth rotations on, the map is drawn at a larger scale while something turned is in view. Items put on a table
    and attacking mobs only turn for a moment, so those must not scale it up. Anything that stays turned or keeps turning
    still has to. Counts frames, so a busy PC doesn't matter. HITSMOOTH_OLD=1 counts short turns too."""
    p = Probe("odprobe", timeout=15)
    fails = []

    def act(name):
        seen = len(re.findall(rf"HITANIM did {name}\b", server_log().read_text("utf-8", "replace")))
        p.command(f"act {name}")
        end = time.time() + 8
        while time.time() < end:
            if len(re.findall(rf"HITANIM did {name}\b", server_log().read_text("utf-8", "replace"))) > seen:
                p.framewatch(5)
                return
            time.sleep(0.03)
        fails.append(f"{case}: {name}: not done")

    def scale(what, want, timeout=8.0):
        end = time.time() + timeout
        while time.time() < end:
            if (p.send("perf")["map_scale"] > 1) == want:
                return
            p.framewatch(2)
        fails.append(f"{case}: {what}: the map was {'not ' if want else ''}drawn at scale")

    try:
        odh("scene", "hitanim", 1280, 1040, "--od-only", "--wait", 0, "--cvar", p.cvar)
        p.wait_ready()
        p.send("shortturns", "on" if os.environ.get("HITSMOOTH_OLD") else "off")
        p.set_cvar("opendream.smooth_rotate", "true")
        p.framewatch(20)
        if p.send("perf")["viewport_scale"] < 2:
            return [f"{case}: the window is too small for the map to be drawn at scale"]
        for name in ("body", "vishit", "imagehit", "pick", "drop", "place"):
            a, looks = p.send("perf")["scaled_frames"], p.send("status")["animated_looks"]
            act(name)
            n, looks = p.send("perf")["scaled_frames"] - a, p.send("status")["animated_looks"] - looks
            print(f"  {case}: {name}: {looks} steps of the animation, {n} frames at scale")
            if looks < 5 or n:
                fails.append(f"{case}: {name}: {looks} steps of the animation drawn, {n} frames at scale, want 0")
        if fails:
            return fails
        for name in ("turn", "spin"):
            act(name)
            scale(name, True)
            act(name)
            scale(name, False)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("shortturns", "off")
            p.set_cvar("opendream.smooth_rotate", "false")
        except Exception:  # noqa: BLE001 - the client may be gone
            pass
    return fails


def run_hitanim(case, golden, odh, Probe, ProbeError, server_log):
    """Each animation must only redraw its own sprites, without recalculating light or creating other atoms' icons, even
    though a pick up changes the turf's look. A turf that becomes a wall still has to update the light. The lunge moves
    like in BYOND, and nothing is left behind. HITANIM_OLD=1 treats changed turf looks and new atoms that haven't loaded
    their look as opacity changes."""
    p = Probe("odprobe", timeout=15)
    fails = []

    def act(name):
        seen = len(re.findall(rf"HITANIM did {name}\b", server_log().read_text("utf-8", "replace")))
        p.command(f"act {name}")
        end = time.time() + 8
        while time.time() < end:
            if len(re.findall(rf"HITANIM did {name}\b", server_log().read_text("utf-8", "replace"))) > seen:
                p.framewatch(5)
                return
            time.sleep(0.03)
        fails.append(f"{case}: {name}: not done")

    try:
        odh("scene", case, 640, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_look", "1")
        old = bool(os.environ.get("HITANIM_OLD"))
        p.send("opmarks", "looks", "off" if old else "on")
        p.send("tilevis", "nolook", "on" if old else "off")
        p.framewatch(20)
        sprites = len(p.screen()["sprites"])
        for name in ("body", "vishit", "imagehit", "pick", "drop"):
            a = p.send("status")
            act(name)
            b = p.send("status")
            n = {k: b[k] - a[k] for k in ("frames_rendered", "animated_looks", "light_scans", "light_builds", "icon_updates", "sprite_cache_misses")}
            print(f"  {case}: {name}: {n}")
            if n["animated_looks"] < 5:
                fails.append(f"{case}: {name}: only {n['animated_looks']} steps of the animation were drawn")
            if n["light_scans"] or n["light_builds"]:
                fails.append(f"{case}: {name}: the light was worked out again ({n['light_scans']} scans, {n['light_builds']} builds)")
            if n["icon_updates"] > 8 or n["sprite_cache_misses"] > 8:
                fails.append(f"{case}: {name}: {n['icon_updates']} icons and {n['sprite_cache_misses']} sprite lists made")
        left = len(p.screen()["sprites"])
        if left != sprites:
            fails.append(f"{case}: {sprites} sprites before the animations, {left} after")

        p.command("later")
        timeout, p.timeout = p.timeout, 20
        rows = p.send("track", "mob", 1100, "xy")["rows"]
        p.timeout = timeout
        xs = [r[1][3] for r in rows if len(r) > 1]
        print(f"  {case}: the lunge went from {min(xs)} to {max(xs)} px, BYOND {LUNGE[0]} to {LUNGE[1]}")
        if abs(min(xs) - LUNGE[0]) > 1 or abs(max(xs) - LUNGE[1]) > 1 or xs[-1] != 0:
            fails.append(f"{case}: the lunge went from {min(xs)} to {max(xs)} px and ended at {xs[-1]}, want {LUNGE} and 0")

        start = _frame(p)
        for what in ("wall", "floor"):
            a = p.send("status")
            act("wall")
            b = p.send("status")
            kept = _frame(p)
            p.set_cvar("opendream.engine_light_always_scan", "true")
            p.framewatch(5)
            fresh = _frame(p)
            p.set_cvar("opendream.engine_light_always_scan", "false")
            off = int(np.abs(kept - fresh).max())
            changed = int((np.abs(kept - start).max(axis=2) > 8).sum())
            print(f"  {case}: {what}: {b['light_scans'] - a['light_scans']} scans, {changed} px differ from the start, {off} from a fresh scan")
            if off > 1 or b["light_scans"] == a["light_scans"] or (changed < 2000) != (what == "floor"):
                fails.append(f"{case}: {what}: light {off} off a fresh scan, {changed} px changed since the start")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        for args in (("opmarks", "looks", "on"), ("tilevis", "nolook", "off")):
            try:
                p.send(*args)
            except Exception:  # noqa: BLE001 - the client may be gone
                pass
        for name, value in (("opendream.engine_light_always_scan", "false"), ("opendream.light_look", "0"), ("opendream.engine_lighting", "false")):
            try:
                p.set_cvar(name, value)
            except Exception:  # noqa: BLE001 - the client may be gone
                pass
    return fails
