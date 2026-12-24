"""PERF-47: kept sprite lists (DreamViewOverlay.SpriteCache) on still views."""
import os
import time
from pathlib import Path

import numpy as np
from PIL import Image

OUT = Path(__file__).resolve().parent.parent / "out"


def run_lookmarks(case, golden, odh, Probe, ProbeError):
    """scenes/lookmarks: an opaque obj 38 tiles from the eye (in its PVS, past the engine light's tiles) changes its
    look every 3 ticks. Its tile goes to the opacity marks: light tile scans a second under 0.5 (before: one for each
    look change, ~6 a second, each scanning all light tiles of every level; LOOKMARKS_OLD=1, probe "opmarks look off",
    fails). The look changes do arrive (marks by look). The picture is the same, bit for bit, with it off."""
    p = Probe("odprobe", timeout=20)
    # A wide PVS: the blinker is past the light's tiles but in view range of the server
    odh("scene", case, 560, 480, "--od-only", "--wait", 0, "--cvar", p.cvar, "--server-cvar", "net.pvs_range=60")
    fails = []
    old = os.environ.get("LOOKMARKS_OLD") == "1"
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.engine_lighting", "true")
        p.send("opmarks", "look", "off" if old else "on")
        time.sleep(1)
        a = p.send("lightparts")
        t0 = time.time()
        time.sleep(4)
        b = p.send("lightparts")
        secs = time.time() - t0
        scans = (b["scans"] - a["scans"]) / secs
        marks = (b["marks_by_look"] - a["marks_by_look"]) / secs
        epochs = (b["epoch_by"][0] - a["epoch_by"][0]) / secs
        print(f"  {case}: a second: {scans:.1f} light tile scans, {epochs:.1f} epochs by look, {marks:.1f} marks by look")
        if scans >= 0.5:
            fails.append(f"{case}: {scans:.1f} light tile scans a second (want under 0.5)")
        if marks + epochs < 2:
            fails.append(f"{case}: the look changes did not arrive ({marks + epochs:.1f} a second)")
        p.framewatch(5)
        on = _frame(p)
        p.send("opmarks", "look", "on" if old else "off")
        p.framewatch(5)
        off = _frame(p)
        if on is None or off is None:
            fails.append(f"{case}: no frame")
        else:
            diff = int(np.abs(on - off).max())
            print(f"  {case}: picture marks / epoch: largest difference {diff}")
            if diff != 0:
                fails.append(f"{case}: the picture with look marks differs from the one with epochs (largest {diff})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("opmarks", "look", "on")
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails


def run_alloccuts(case, golden, odh, Probe, ProbeError):
    """Garbage cut from a walking /tg/ client (PERF-47 d), exact (picture bit for bit the same with it off):
    scenes/premultmask (a plane master with an alpha mask: a premultiplied filter shader): the premultiplied copy is
    kept, copies made a drawn frame under 0.1 (before: one a draw; ALLOCCUTS_OLD=1, probe premultcopies off, fails).
    The kept light readers of a pair of levels (probe levelreaders) need sources on other levels: measured on /tg/
    (clientcpu/lightwalk.py), no scene here has them."""
    fails = []
    old = os.environ.get("ALLOCCUTS_OLD") == "1"
    want = "off" if old else "on"
    p = Probe("odprobe", timeout=20)
    odh("scene", "premultmask", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.send("premultcopies", want)
        p.framewatch(20)
        a = p.send("premultcopies", "get")
        p.framewatch(40)
        b = p.send("premultcopies", "get")
        drawn = max(1, b["frames_rendered"] - a["frames_rendered"])
        made = (b["made"] - a["made"]) / drawn
        kept = (b["kept"] - a["kept"]) / drawn
        print(f"  {case}: premultmask: {made:.2f} premultiplied copies made, {kept:.2f} kept a drawn frame ({drawn})")
        if kept + made < 0.5:
            fails.append(f"{case}: premultmask drew no premultiplied filter ({kept + made:.2f} a frame)")
        if made >= 0.1:
            fails.append(f"{case}: {made:.2f} premultiplied copies made a drawn frame (want under 0.1)")
        on = _frame(p)
        p.send("premultcopies", "off" if not old else "on")
        p.framewatch(5)
        off = _frame(p)
        if on is None or off is None or int(np.abs(on - off).max()) != 0:
            fails.append(f"{case}: premultmask picture with kept copies differs from new copies")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("premultcopies", "on")
        except Exception:
            pass

    return fails


def run_shaderboxes(case, golden, odh, Probe, ProbeError):
    """scenes/lightship, engine light with the SS14 look (a shader instance per lamp quad, its values set each drawn
    frame): a value set again the same keeps its box in the engine (ShaderInstance.KeepEqualBoxes): shader boxes made a
    drawn frame under 10 and the main thread under 40 KB a drawn frame (before: a box for each value each frame;
    SHADERBOXES_OLD=1, probe "shaderboxes off", fails). The picture is the same, bit for bit, with the switch off."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "lightship", 420, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    old = os.environ.get("SHADERBOXES_OLD") == "1"
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.engine_light_grids", "true")
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_look", "1")
        p.command("lamps 1 1 1")
        p.send("shaderboxes", "off" if old else "on")
        p.framewatch(30)
        a = p.send("shaderboxes", "get")
        p.framewatch(60)
        b = p.send("shaderboxes", "get")
        drawn = b["frames_rendered"] - a["frames_rendered"]
        made = (b["made"] - a["made"]) / max(1, drawn)
        kept = (b["kept"] - a["kept"]) / max(1, drawn)
        kb = (b["main_alloc_bytes"] - a["main_alloc_bytes"]) / max(1, drawn) / 1024
        lights = p.send("status").get("lights14")
        print(f"  {case}: a drawn frame: {made:.1f} shader boxes made, {kept:.1f} kept, main thread {kb:.1f} KB "
              f"({drawn} drawn, {lights} lamps per pixel)")
        if drawn < 30:
            fails.append(f"{case}: only {drawn} frames drawn")
        if made >= 10 or kb >= 40:
            fails.append(f"{case}: {made:.1f} shader boxes made and {kb:.1f} KB a drawn frame (want under 10 and 40)")
        on = _frame(p)
        p.send("shaderboxes", "off" if not old else "on")
        p.framewatch(5)
        off = _frame(p)
        if on is None or off is None:
            fails.append(f"{case}: no frame")
        else:
            diff = int(np.abs(on - off).max())
            print(f"  {case}: picture boxes kept / made: largest difference {diff}")
            if diff != 0:
                Image.fromarray(np.uint8(on)).save(OUT / f"{case}_on.png")
                fails.append(f"{case}: the picture with kept boxes differs from the one without (largest {diff})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("shaderboxes", "on")
            p.set_cvar("opendream.light_look", "0")
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails


def _frame(p):
    d = p.dir / "framedump"
    for f in d.glob("*.png"):
        f.unlink()
    p.framedump(1, 1)
    files = sorted(d.glob("*.png"))
    return np.asarray(Image.open(files[-1]).convert("RGB"), dtype=np.int16) if files else None


def _green(img):
    return int(((img[:, :, 1] > 150) & (img[:, :, 0] < 100) & (img[:, :, 2] < 100)).sum())


def _misses(p, frames):
    a = p.send("status")
    p.framewatch(frames)
    b = p.send("status")
    drawn = max(1, b["frames_rendered"] - a["frames_rendered"])
    return (b["sprite_cache_misses"] - a["sprite_cache_misses"]) / drawn, drawn


def run_emptylists(case, golden, odh, Probe, ProbeError):
    """scenes/emptylists: a "light" obj on each of 1200 turfs whose icon file the engine light hides (/tg/'s lighting
    objects), view 34x30, the eye still, one crate animating (each frame is drawn). With engine lighting on the light
    objs make no sprites; their lists must be kept: sprite cache misses a drawn frame under 5 (before: one for each
    light obj, ~1200: EMPTYLISTS_OLD=1, probe "missreasons empty off", fails). The picture equals the one with the
    cache off; engine lighting off shows the light objs again at once (kept empty lists are not stale), on hides them."""
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 560, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    old = os.environ.get("EMPTYLISTS_OLD") == "1"
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.send("missreasons", "empty", "off" if old else "on")
        # The light objs must reach the cache: left out before it (hiddenlights) they would not count
        p.send("hiddenlights", "off")
        p.set_cvar("opendream.sprite_cache", "false")
        p.framewatch(3)
        p.set_cvar("opendream.sprite_cache", "true")
        p.set_cvar("opendream.engine_lighting", "true")
        p.framewatch(30)
        per, drawn = _misses(p, 60)
        print(f"  {case}: still, engine lighting on: {per:.1f} sprite cache misses a drawn frame ({drawn} drawn)")
        if per >= 5:
            fails.append(f"{case}: {per:.1f} sprite cache misses a drawn frame standing still (want under 5)")
        on = _frame(p)
        p.set_cvar("opendream.sprite_cache", "false")
        p.framewatch(5)
        off = _frame(p)
        p.set_cvar("opendream.sprite_cache", "true")
        if on is None or off is None:
            fails.append(f"{case}: no frame")
        else:
            diff = int(np.abs(on - off).max())
            print(f"  {case}: picture cache on / off: largest difference {diff}; green px {_green(on)}")
            if diff > 2:
                Image.fromarray(np.uint8(on)).save(OUT / f"{case}_on.png")
                fails.append(f"{case}: the picture with the cache differs from the one without (largest {diff})")
        # The kept empty lists must not hide the light objs when they are drawn again
        p.set_cvar("opendream.engine_lighting", "false")
        p.framewatch(5)
        shown = _frame(p)
        p.set_cvar("opendream.engine_lighting", "true")
        p.framewatch(5)
        hidden = _frame(p)
        gs, gh = _green(shown), _green(hidden)
        print(f"  {case}: green px engine lighting off {gs}, on again {gh}")
        if gs < 50000 or gh > 5000:
            fails.append(f"{case}: light objs with engine lighting off / on: {gs} / {gh} green px (want many / few)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("missreasons", "empty", "on")
            p.send("hiddenlights", "on")
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails


def run_statememo(case, golden, odh, Probe, ProbeError):
    """scenes/emptylists, engine lighting off: 1200 turfs, 1200 light objs, 4 crates, still. Each icon keeps its parsed
    icon state: lookups of a state by name a drawn frame under 20 (before: one for each frame read, ~4500;
    STATEMEMO_OLD=1, probe "statememo off", fails). The picture equals the one with the memo off; the animating crate
    keeps each frame drawn. Frame and movement states: cases animations, animrestart, movestate, stateguard."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "emptylists", 560, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    old = os.environ.get("STATEMEMO_OLD") == "1"
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.engine_lighting", "false")
        p.send("statememo", "off" if old else "on")
        p.framewatch(30)
        a = p.send("statememo", "get")
        p.framewatch(60)
        b = p.send("statememo", "get")
        drawn = max(1, b["frames_rendered"] - a["frames_rendered"])
        per = (b["lookups"] - a["lookups"]) / drawn
        reads = (b["reads"] - a["reads"]) / drawn
        print(f"  {case}: {per:.1f} state lookups, {reads:.1f} frame reads a drawn frame ({drawn} drawn)")
        if per >= 20:
            fails.append(f"{case}: {per:.1f} state lookups by name a drawn frame (want under 20)")
        on = _frame(p)
        p.send("statememo", "off")
        p.framewatch(5)
        off = _frame(p)
        p.send("statememo", "off" if old else "on")
        if on is None or off is None:
            fails.append(f"{case}: no frame")
        else:
            diff = int(np.abs(on - off).max())
            print(f"  {case}: picture memo on / off: largest difference {diff}")
            if diff > 2:
                Image.fromarray(np.uint8(on)).save(OUT / f"{case}_on.png")
                fails.append(f"{case}: the picture with the memo differs from the one without (largest {diff})")
        # The animating crate keeps each frame drawn (none held)
        if drawn < 50:
            fails.append(f"{case}: {drawn} of 60 frames drawn: the animation stopped")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("statememo", "on")
        except Exception:
            pass
    return fails


def run_parallelcollect(case, golden, odh, Probe, ProbeError):
    """scenes/emptylists, engine lighting off: 1200 light objs and 4 crates drawn, one crate animating. With
    opendream.parallel_collect the entities are looked at on worker threads: over 1000 a drawn frame there, and over
    1000 kept lists found the same tree there (before: none; PARALLEL_OLD=1 leaves the cvar off and fails). The
    animating crate is left to the main thread. Verify (each worker look worked out again on the main thread): 0
    differ. The picture is the same, bit for bit, as with the cvar off."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "emptylists", 560, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    old = os.environ.get("PARALLEL_OLD") == "1"
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.engine_lighting", "false")
        p.set_cvar("opendream.parallel_collect", "false" if old else "true")
        p.set_cvar("opendream.parallel_collect_verify", "true")
        p.framewatch(30)
        a = p.send("parallelcollect", "get")
        p.framewatch(60)
        b = p.send("parallelcollect", "get")
        drawn = max(1, b["frames_rendered"] - a["frames_rendered"])
        workers = (b["workers"] - a["workers"]) / drawn
        main = (b["main"] - a["main"]) / drawn
        same = (b["kept_same"] - a["kept_same"]) / drawn
        differ = b["differ"] - a["differ"]
        print(f"  {case}: a drawn frame: {workers:.1f} entities on workers, {main:.1f} on the main thread, {same:.1f} "
              f"kept lists found the same; verify {b['verified'] - a['verified']} compared, {differ} differ "
              f"({drawn} drawn)")
        if workers < 1000 or same < 1000:
            fails.append(f"{case}: {workers:.1f} entities on workers, {same:.1f} kept lists found the same a drawn "
                         f"frame (want over 1000 each)")
        if main < 1:
            fails.append(f"{case}: no entity on the main thread (the animating crate must be)")
        if differ:
            fails.append(f"{case}: {differ} worker looks differ from the main thread's, last: {b['last']}")
        p.set_cvar("opendream.parallel_collect_verify", "false")
        p.framewatch(5)
        on = _frame(p)
        p.set_cvar("opendream.parallel_collect", "false")
        p.framewatch(5)
        off = _frame(p)
        if on is None or off is None:
            fails.append(f"{case}: no frame")
        else:
            diff = int(np.abs(on - off).max())
            print(f"  {case}: picture threads on / off: largest difference {diff}")
            if diff != 0:
                Image.fromarray(np.uint8(on)).save(OUT / f"{case}_on.png")
                fails.append(f"{case}: the picture with worker threads differs from the one without (largest {diff})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.set_cvar("opendream.parallel_collect", "false")
            p.set_cvar("opendream.parallel_collect_verify", "false")
        except Exception:
            pass
    return fails


def run_keptglide(case, golden, odh, Probe, ProbeError):
    """scenes/emptylists, engine lighting off: the eye walks (gliding) back and forth over 1200 still light objs.
    The world part of each look is kept across eye motion; only the eye part (view box, hidden tile) is made each
    frame: looks made a drawn frame under 60 (entering columns and the animating crates; before: all, ~1300, as an
    eye move changed the frame key; KEPTGLIDE_OLD=1, probe "keptlooks eyekey on", fails). Verify while the eye
    walks (each look made again as with kept looks off, IsVisible): 0 differ."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "emptylists", 560, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    old = os.environ.get("KEPTGLIDE_OLD") == "1"
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.engine_lighting", "false")
        p.set_cvar("opendream.parallel_collect_verify", "false")
        p.send("keptlooks", "on")
        p.send("keptlooks", "eyekey", "on" if old else "off")
        # It only looks at what changed, and doesn't follow the eye's every move
        p.set_cvar("opendream.change_collect", "false")
        p.framewatch(10)
        p.command("pace")
        p.framewatch(30)
        a = p.send("keptlooks", "get")
        p.framewatch(90)
        b = p.send("keptlooks", "get")
        drawn = max(1, b["frames_rendered"] - a["frames_rendered"])
        full = (b["full"] - a["full"]) / drawn
        reused = (b["reused"] - a["reused"]) / drawn
        moves = b["box_moves"] - a["box_moves"]
        print(f"  {case}: eye walking, a drawn frame: {full:.1f} looks made, {reused:.1f} kept ({drawn} drawn, view "
              f"box moved in {moves})")
        if full >= 60:
            fails.append(f"{case}: {full:.1f} looks made a drawn frame while the eye walks (want under 60)")
        if moves < drawn // 2:
            fails.append(f"{case}: the view moved in only {moves} of {drawn} drawn frames")
        p.set_cvar("opendream.parallel_collect_verify", "true")
        p.send("parallelcollect", "reset")
        p.framewatch(60)
        v = p.send("parallelcollect", "get")
        p.set_cvar("opendream.parallel_collect_verify", "false")
        print(f"  {case}: verify while walking: {v['verified']} compared, {v['differ']} differ")
        if v["differ"]:
            fails.append(f"{case}: {v['differ']} kept looks differ from looks made again, last: {v['last']}")
        if v["verified"] < 1000:
            fails.append(f"{case}: verify compared only {v['verified']}")
        p.command("pace")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("keptlooks", "eyekey", "off")
            p.set_cvar("opendream.parallel_collect_verify", "false")
        except Exception:
            pass
    return fails


def run_keptlooks(case, golden, odh, Probe, ProbeError):
    """scenes/emptylists, engine lighting off, the eye still: 1200 light objs, 6 crates (2 animate). The map's look at
    an entity (visibility, place, sight, kept list fits) is used again while the entity and the view are the same:
    entities looked at in full a drawn frame under 20 (before: all, ~1290; KEPTLOOKS_OLD=1, probe "keptlooks off",
    fails). The animating crates are looked at each frame. Verify (each kept look worked out again): 0 differ. A crate
    moved and a light obj's look changed are seen at once (verify and picture). The picture is the same, bit for bit,
    as with kept looks off."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "emptylists", 560, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    old = os.environ.get("KEPTLOOKS_OLD") == "1"
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.engine_lighting", "false")
        # Verify (PARALLEL_COLLECT=1 turns it on) makes each look again: off while counting
        p.set_cvar("opendream.parallel_collect_verify", "false")
        p.send("keptlooks", "off" if old else "on")
        p.set_cvar("opendream.change_collect", "false")  # It doesn't look at them at all
        p.framewatch(30)
        a = p.send("keptlooks", "get")
        p.framewatch(60)
        b = p.send("keptlooks", "get")
        drawn = max(1, b["frames_rendered"] - a["frames_rendered"])
        full = (b["full"] - a["full"]) / drawn
        reused = (b["reused"] - a["reused"]) / drawn
        print(f"  {case}: a drawn frame: {full:.1f} entities looked at in full, {reused:.1f} kept looks used "
              f"({drawn} drawn, {b['epochs'] - a['epochs']} view changes)")
        if full >= 20 or (not old and reused < 1000):
            fails.append(f"{case}: {full:.1f} entities looked at in full, {reused:.1f} kept a drawn frame (want under "
                         f"20 and over 1000)")
        if full < 1:
            fails.append(f"{case}: no entity looked at in full (the animating crates must be)")
        # Verify while things change: a crate moves, a light obj gets a new look
        p.set_cvar("opendream.parallel_collect_verify", "true")
        p.send("parallelcollect", "reset")
        p.framewatch(10)
        p.command("moveacrate")
        p.framewatch(20)
        p.command("relight")
        p.framewatch(20)
        v = p.send("parallelcollect", "get")
        p.set_cvar("opendream.parallel_collect_verify", "false")
        print(f"  {case}: verify: {v['verified']} compared, {v['differ']} differ")
        if v["differ"]:
            fails.append(f"{case}: {v['differ']} kept looks differ from looks made again, last: {v['last']}")
        if v["verified"] < 1000:
            fails.append(f"{case}: verify compared only {v['verified']}")
        p.framewatch(10)
        on = _frame(p)
        p.send("keptlooks", "off")
        p.framewatch(5)
        off = _frame(p)
        if on is None or off is None:
            fails.append(f"{case}: no frame")
        else:
            diff = int(np.abs(on - off).max())
            print(f"  {case}: picture kept looks on / off: largest difference {diff}")
            if diff != 0:
                Image.fromarray(np.uint8(on)).save(OUT / f"{case}_on.png")
                fails.append(f"{case}: the picture with kept looks differs from the one without (largest {diff})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("keptlooks", "on")
            p.set_cvar("opendream.parallel_collect_verify", "false")
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails


def run_loopframes(case, golden, odh, Probe, ProbeError):
    """scenes/loopframes: 1200 water turfs (2 frames) and 40 lamps (3 frames) loop on the one clock. Each such frame is
    worked out once a frame and shared: frames worked out a drawn frame under 10 (before: one for each read, ~1300;
    LOOPFRAMES_OLD=1, probe "loopframes off", fails). The picture is the same, bit for bit, with sharing off."""
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 560, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    old = os.environ.get("LOOPFRAMES_OLD") == "1"
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.send("loopframes", "off" if old else "on")
        p.framewatch(30)
        a = p.send("loopframes", "get")
        p.framewatch(60)
        b = p.send("loopframes", "get")
        drawn = max(1, b["frames_rendered"] - a["frames_rendered"])
        multi = (b["multi_reads"] - a["multi_reads"]) / drawn
        shared = (b["shared"] - a["shared"]) / drawn
        worked = multi - shared
        print(f"  {case}: a drawn frame: {multi:.1f} reads of animated states, {shared:.1f} shared, {worked:.1f} "
              f"worked out ({drawn} drawn)")
        if worked >= 10 or multi < 1000:
            fails.append(f"{case}: {worked:.1f} loop frames worked out of {multi:.1f} reads a drawn frame (want under "
                         f"10 of over 1000)")
        on = _frame(p)
        p.send("loopframes", "off")
        p.framewatch(5)
        off = _frame(p)
        if on is None or off is None:
            fails.append(f"{case}: no frame")
        else:
            diff = int(np.abs(on - off).max())
            print(f"  {case}: picture sharing on / off: largest difference {diff}")
            if diff != 0:
                Image.fromarray(np.uint8(on)).save(OUT / f"{case}_on.png")
                fails.append(f"{case}: the picture with shared frames differs from the one without (largest {diff})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("loopframes", "on")
        except Exception:
            pass
    return fails


def _worked(p, frames):
    a = p.send("hiddenlights", "get")
    p.framewatch(frames)
    b = p.send("hiddenlights", "get")
    drawn = max(1, b["frames_rendered"] - a["frames_rendered"])
    return (b["worked"] - a["worked"]) / drawn, (b["skipped"] - a["skipped"]) / drawn, drawn


def run_hiddenlights(case, golden, odh, Probe, ProbeError):
    """scenes/emptylists: 1200 light objs whose icon the engine light hides, 4 crates (one animating), the eye mob.
    With engine lighting on, the light objs are left out before any work (no IsVisible, no kept list): entities worked
    a drawn frame under 20 (before: ~1205; HIDDENLIGHTS_OLD=1, probe "hiddenlights off", fails). The picture equals the
    one with the skip off; engine lighting off shows the light objs (nothing left out then)."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "emptylists", 560, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    old = os.environ.get("HIDDENLIGHTS_OLD") == "1"
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.send("hiddenlights", "off" if old else "on")
        p.set_cvar("opendream.engine_lighting", "true")
        p.framewatch(30)
        worked, skipped, drawn = _worked(p, 60)
        print(f"  {case}: engine lighting on: {worked:.1f} entities worked, {skipped:.1f} left out a drawn frame "
              f"({drawn} drawn)")
        if worked >= 20:
            fails.append(f"{case}: {worked:.1f} entities worked a drawn frame (want under 20: light objs left out)")
        on = _frame(p)
        p.send("hiddenlights", "off")
        p.framewatch(5)
        off = _frame(p)
        p.send("hiddenlights", "off" if old else "on")
        if on is None or off is None:
            fails.append(f"{case}: no frame")
        else:
            diff = int(np.abs(on - off).max())
            print(f"  {case}: picture skip on / off: largest difference {diff}")
            if diff > 2:
                Image.fromarray(np.uint8(on)).save(OUT / f"{case}_on.png")
                fails.append(f"{case}: the picture with the skip differs from the one without (largest {diff})")
        p.set_cvar("opendream.engine_lighting", "false")
        p.framewatch(5)
        shown = _frame(p)
        worked, skipped, _ = _worked(p, 10)
        gs = _green(shown) if shown is not None else 0
        print(f"  {case}: engine lighting off: green px {gs}, {skipped:.1f} left out a drawn frame")
        if gs < 50000 or skipped > 0:
            fails.append(f"{case}: engine lighting off: {gs} green px, {skipped:.1f} left out (want many, 0)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("hiddenlights", "on")
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails
