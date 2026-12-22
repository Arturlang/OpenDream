"""Client case of draw batching (PERF-14).

coloratlas: colour-matrix frames on atlas pages (run_coloratlas).
spritecache: work the map draw keeps from frame to frame never shows an old picture (run_spritecache).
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
LIMITS = {"busycrowd": 480, "spancrowd": 12, "zholes": 20}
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
    overlay) and plain ones from four icon files. Colour frames are drawn once with the matrix, on atlas pages now;
    icon files share atlas textures (opendream.dmi_atlas): sprites of one page draw in one batch. "new": both on.
    "old": the same objects from copies of the files, loaded with both off (as before: each colour frame and each
    file its own texture). Same pixels; fewer texture changes to colour frames."""
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, shots, kinds = [], {}, {}
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        for mode in ("new", "old"):
            if mode == "old":
                p.set_cvar("opendream.dmi_atlas", "false")
                p.send("coloratlas", "off")
                sheets = p.send("coloratlas", "get")["dmi_sheets"]
                p.command("copies")
                deadline = time.time() + 5
                while time.time() < deadline:  # The copies drawn
                    states = [s.get("icon_state") for s in p.screen()["sprites"]]
                    if states.count("Conqueror Walking") >= 4 and states.count("tall") >= 8:
                        break
                    time.sleep(0.05)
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
    finally:
        try:
            p.set_cvar("opendream.dmi_atlas", "true")
            p.send("coloratlas", "on")
        except ProbeError:
            pass
    old, new = shots["old"], shots["new"]
    if old is None or new is None:
        return [f"{case}: no frame dumped"]
    for mode, img in shots.items():
        Image.fromarray(np.uint8(img)).save(OUT / f"{case}_{mode}.png")
    diff = np.abs(old - new).max(axis=2)
    changed = int((diff > 0).sum())
    sprites = kinds["new"].get("sprites color", 0) + kinds["new"].get("sprites color+smooth", 0)
    to_color = {m: kinds[m].get("change to color", 0) for m in kinds}
    print(f"  {case}: colour sprites {sprites:.0f} a frame; texture changes to colour frames old {to_color['old']:.0f}, "
          f"new {to_color['new']:.0f}; pixels changed {changed} (max {int(diff.max())}); {state}")
    if sprites < 28:
        fails.append(f"{case}: {sprites:.0f} colour sprites a frame, want the scene's 28")
    if state["dmi_sheets"] != sheets:
        fails.append(f"{case}: {state['dmi_sheets'] - sheets} icon files went to the atlas with it off")
    if changed:
        Image.fromarray(np.uint8(np.clip(diff * 8, 0, 255))).save(OUT / f"{case}_diff.png")
        fails.append(f"{case}: {changed} pixels differ from the old way (max {int(diff.max())}; out/{case}_diff.png)")
    # Old: each colour sprite its own texture; new: one a page (a page a frame size), other sprites between
    if to_color["new"] > 17:
        fails.append(f"{case}: {to_color['new']:.0f} texture changes to colour frames a frame, want 17 or less "
                     f"(old {to_color['old']:.0f})")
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


SC_COLOURS = {"floor": (64, 64, 64), "white": (255, 255, 255), "cyan": (0, 255, 255), "blue": (0, 0, 255),
              "red": (255, 0, 0), "green": (0, 255, 0), "yellow": (255, 255, 0), "purple": (255, 0, 255)}


def spritecache_want(n):
    odd = n % 2 == 1
    return {(8, 11): "floor" if odd else "white", (14, 13): "white" if odd else "floor", (16, 16): "cyan",
            (10, 11): ("blue", "red", "green", "red")[n], (12, 11): "purple" if odd else "yellow",
            (12, 9): "blue" if odd else "red", (10, 9): "cyan" if odd else "green",
            # PERF-16 sprite list cache paths (scene.dm lists them)
            (6, 6): "red" if odd else "white", (8, 6): "floor" if odd else "white",
            (10, 6): "floor" if odd else "white", (11, 6): "white" if odd else "floor",
            (12, 6): "blue" if odd else "green", (14, 6): "blue" if odd else "white",
            (16, 6): "cyan" if odd else "yellow", (6, 14): "floor" if odd else "white",
            (7, 14): "white" if odd else "floor", (8, 14): "green" if odd else "floor",
            (10, 14): "purple" if odd else "yellow", (12, 14): "purple" if odd else "white",
            (12, 13): "blue" if odd else "red", (6, 9): "floor", (6, 11): "red" if odd else "white",
            (14, 9): "cyan" if odd else "yellow"}


def hudcache_want(n):
    odd = n % 2 == 1
    want = {(2, 2): "floor" if odd else "white", (4, 2): "white" if odd else "floor",
            (6, 2): "blue" if odd else "red", (8, 2): "white" if odd else "green",
            (2, 4): "floor" if odd else "yellow", (4, 4): "purple" if odd else "white",
            (6, 4): "cyan" if odd else "yellow", (6, 6): "floor" if odd else "white",
            (8, 6): "floor" if odd else "white", (9, 6): "white" if odd else "floor"}
    for x in (2, 3, 4):
        want[(x, 6)] = "green" if odd else "cyan"
    return want


def run_hudcache(case, golden, odh, Probe, ProbeError, server_log):
    """scenes/hudcache (PERF-16): screen objects keep their sprite lists from frame to frame (opendream.screen_cache).
    Steps 0-3 twice: a screen_loc change, icon_state, an overlay, out of and back into client.screen, a client image,
    a looping animate() with an icon_state change, maptext, a stretched screen_loc, alpha, pixel_x; step 3 also a
    view size change (kept lists checked only). After each step the frame shows each tile's colour now, and each kept
    list equals one made again in the same frame (verify). 11x11 tiles of 32 px, screen_loc 1,1 at the south-west."""
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 352, 352, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.screen_cache", "true")
        p.send("spritecache", "verify", "on")
        start = p.send("spritecache")
        for rnd, n in enumerate((0, 1, 2, 3, 0, 1, 2, 3)):
            if rnd:
                log = server_log()
                at = log.stat().st_size if log.exists() else 0
                p.command(f"step-to-state {n}")
                deadline = time.time() + 5
                while time.time() < deadline:
                    with open(log, "rb") as f:
                        f.seek(at)
                        if f"HUDCACHE step {n}" in f.read().decode("utf-8", "replace"):
                            break
                    time.sleep(0.05)
            if n == 3:
                p.framewatch(10)
                continue
            want = hudcache_want(n)
            deadline, img, bad = time.time() + 1.5, None, []
            while time.time() < deadline:
                p.framewatch(3)
                img = frame_dump(p)
                bad = []
                for (x, y), name in want.items():
                    if img is None:
                        bad.append(f"{x},{y} no frame")
                        continue
                    # The map is scaled to the square in the middle of the frame
                    side = min(img.shape[0], img.shape[1])
                    step, x0, y0 = side / 11, (img.shape[1] - side) / 2, (img.shape[0] - side) / 2
                    px, py = int(x0 + (x - 0.75) * step), int(y0 + (11.25 - y) * step)
                    tile = img[py:py + int(step / 2), px:px + int(step / 2), :3]
                    off = np.abs(tile - np.array(SC_COLOURS[name], dtype=np.int16)).max(axis=2)
                    if off.max() > 8:
                        oy, ox = np.unravel_index(int(off.argmax()), off.shape)
                        bad.append(f"{x},{y} want {name} got {tuple(int(v) for v in tile[oy, ox])}")
                if not bad:
                    break
            if bad:
                if img is not None:
                    Image.fromarray(np.uint8(img)).save(OUT / f"{case}_step{rnd}.png")
                fails.append(f"{case}: step {n} (round {rnd}): {'; '.join(bad)} (out/{case}_step{rnd}.png)")
                break
        v = p.send("spritecache", "verify", "get")
        p.send("spritecache", "verify", "off")
        hits = v["screen_hits"] - start["screen_hits"]
        print(f"  {case}: kept lists compared {v['compared']}, differ {v['mismatches']}; screen lists used again {hits}, "
              f"made {v['screen_misses'] - start['screen_misses']}")
        if v["mismatches"]:
            fails.append(f"{case}: {v['mismatches']} of {v['compared']} kept sprite lists differ from lists made again "
                         f"(last: {v['last']})")
        if hits < 200:
            fails.append(f"{case}: {hits} screen lists used again, want 200 or more")
    except ProbeError as e:
        return fails + [f"{case}: probe: {e}"]
    return fails


def run_spritecache(case, golden, odh, Probe, ProbeError, server_log):
    """scenes/spritecache (PERF-16): objects change place, float layer overlays, a keep-together group's overlay, a
    vis_contents member's look and a member overlay's own overlay (steps 0-3, then 0-3 again). After each step the
    frame must show each tile's colour now: work kept from frame to frame (visibility test, float layer order, group
    textures) must not show the step before. Eye at 11,11, view 5 (tiles 6..16), 32 px tiles."""
    fails = []
    for label, extra in ((case, ()), (case + "-side", ("-D", "SIDE"))):
        fails += _spritecache_once(case, label, extra, odh, Probe, ProbeError, server_log)
    return fails


def _spritecache_once(case, label, extra, odh, Probe, ProbeError, server_log):
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 368, 391, "--od-only", "--wait", 0, *extra, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.sprite_cache", "true")  # the cache is what this guards
        # Each kept list is also compared with the list made again in the same frame
        p.send("spritecache", "verify", "on")
        for rnd, n in enumerate((0, 1, 2, 3, 0, 1, 2, 3)):
            if rnd:
                log = server_log()
                start = log.stat().st_size if log.exists() else 0
                p.command(f"step-to-state {n}")
                deadline = time.time() + 5
                while time.time() < deadline:
                    with open(log, "rb") as f:
                        f.seek(start)
                        if f"SPRITECACHE step {n}" in f.read().decode("utf-8", "replace"):
                            break
                    time.sleep(0.05)
            # The step's game state, its looks drawn; then frames from kept work
            want = spritecache_want(n)
            deadline, img, bad = time.time() + 1.5, None, []
            while time.time() < deadline:
                p.framewatch(3)
                img = frame_dump(p)
                bad = []
                for (x, y), name in want.items():
                    # Each pixel of the tile: a glide still on the way fails
                    px, py = (x - 6) * 32, (16 - y) * 32
                    if img is None:
                        bad.append(f"{x},{y} no frame")
                        continue
                    tile = img[py:py + 32, px:px + 32, :3]
                    off = np.abs(tile - np.array(SC_COLOURS[name], dtype=np.int16)).max(axis=2)
                    if off.max() > 8:
                        oy, ox = np.unravel_index(int(off.argmax()), off.shape)
                        got = tuple(int(v) for v in tile[oy, ox])
                        bad.append(f"{x},{y} want {name} got {got} at {ox},{oy} ({int((off > 8).sum())} px)")
                if not bad:
                    break
            if bad:
                if img is not None:
                    Image.fromarray(np.uint8(img)).save(OUT / f"{label}_step{rnd}.png")
                fails.append(f"{label}: step {n} (round {rnd}): {'; '.join(bad)} (out/{label}_step{rnd}.png)")
                break
            # Kept frames after the change: the same picture for 20 more frames
            p.framewatch(20)
            again = frame_dump(p)
            if again is not None and img is not None and np.abs(again - img).max() > 8:
                Image.fromarray(np.uint8(again)).save(OUT / f"{label}_late{rnd}.png")
                Image.fromarray(np.uint8(img)).save(OUT / f"{label}_early{rnd}.png")
                fails.append(f"{label}: step {n} (round {rnd}): the picture changed again 20 frames later "
                             f"(out/{label}_late{rnd}.png)")
                break
        v = p.send("spritecache", "verify", "get")
        p.send("spritecache", "verify", "off")
        print(f"  {label}: kept lists compared {v['compared']}, differ {v['mismatches']}; hits {v['hits']}, "
              f"made again from animated looks {v['refreshes']}, made {v['misses']}")
        if v["mismatches"]:
            fails.append(f"{label}: {v['mismatches']} of {v['compared']} kept sprite lists differ from lists made "
                         f"again (last: {v['last']})")
        if v["compared"] < 100:
            fails.append(f"{label}: {v['compared']} kept lists compared, want 100 or more")
    except ProbeError as e:
        return fails + [f"{label}: probe: {e}"]
    return fails


def run_animcache(case, golden, odh, Probe, ProbeError):
    """scenes/animcache (PERF-16): 81 objects animating colour, alpha, turn, pixel_x, a keep-together group's colour, a
    vis_contents item's pixel_y (4 s loops), the eye walking over them. With opendream.sprite_cache on and probe
    "spritecache verify on" each kept sprite list is compared, in the same frame, with the list made again: all
    values (place, colour, alpha, transform, plane, layer, order, ids) must be equal. A film of frames off against on
    cannot do it: the animations move between two frames more than any tolerance. Also: the picture moves with the
    cache on, and kept lists with animated values are used."""
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 368, 391, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        deadline = time.time() + 10
        while len([s for s in p.screen()["sprites"] if s.get("icon_state") == "white"]) < 81 and time.time() < deadline:
            time.sleep(0.1)
        p.set_cvar("opendream.sprite_cache", "true")
        p.framewatch(5)
        p.send("spritecache", "verify", "on")
        first = frame_dump(p)
        p.command("walk 1")
        p.framewatch(120)
        p.command("walk 0")
        p.framewatch(60)
        v = p.send("spritecache", "verify", "get")
        p.send("spritecache", "verify", "off")
        last = frame_dump(p)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    moved = float(np.abs(first[:, :, :3] - last[:, :, :3]).mean()) if first is not None and last is not None else 0
    print(f"  {case}: kept lists compared {v['compared']}, differ {v['mismatches']} ({v['last']}); hits {v['hits']}, "
          f"made again from animated looks {v['refreshes']}, made {v['misses']}; picture moved {moved:.1f}")
    fails = []
    if v["mismatches"]:
        fails.append(f"{case}: {v['mismatches']} of {v['compared']} kept sprite lists differ from lists made again "
                     f"(last: {v['last']})")
    if v["compared"] < 2000:
        fails.append(f"{case}: {v['compared']} kept lists compared, want 2000 or more (the cache was not used)")
    if v["refreshes"] < 1000:
        fails.append(f"{case}: {v['refreshes']} kept lists with animated values, want 1000 or more")
    if moved < 2:
        fails.append(f"{case}: the picture did not move with the cache on ({moved:.1f})")
    return fails


def run_idlebrowser(case, golden, odh, Probe, ProbeError):
    """scenes/idlebrowser (PERF-16 part 3): two browser controls with a page that animates (CSS) and logs a timer
    tick each second; "hiddenwin" starts hidden. A browser not shown must paint at most 12 frames a second (it
    painted 60), the shown one 20 or more; the hidden page's timer must run as before (8 or more ticks a second, it
    is not a throttled hidden page); shown (verb showwin) it paints 20 or more a second again; hidden again, 12 or
    fewer."""
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)

    def paints():
        return {b["name"]: b["paints"] for b in p.send("browsers")["browsers"]}

    def rates(secs):
        a, t0 = paints(), time.time()
        time.sleep(secs)
        b = paints()
        dt = time.time() - t0
        return {k: (b.get(k, 0) - a.get(k, 0)) / dt for k in b}

    def last_tick(which):
        best = 0
        for r in p.send("jsreplies")["replies"]:
            text = str(r)
            key = f"{which} tick "
            if key in text:
                try:
                    best = max(best, int(text[text.index(key) + len(key):].split()[0].strip("'\"}")))
                except ValueError:
                    pass
        return best

    fails = []
    try:
        p.wait_ready()
        time.sleep(2)  # The pages load
        hidden = rates(2)
        t0, tick0 = time.time(), last_tick("hidden")
        time.sleep(2)
        ticks = (last_tick("hidden") - tick0) / (time.time() - t0)
        p.command("showwin")
        time.sleep(0.5)
        shown = rates(1)
        p.command("hidewin")
        time.sleep(1)
        again = rates(2)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    print(f"  {case}: paints a second hidden {hidden}, shown {shown}, hidden again {again}; hidden page timer "
          f"{ticks:.1f} ticks a second")
    if hidden.get("hiddenbrowser", 99) > 12:
        fails.append(f"{case}: the browser not shown paints {hidden.get('hiddenbrowser')} frames a second, want 12 or less")
    if hidden.get("shownbrowser", 0) < 20:
        fails.append(f"{case}: the shown browser paints {hidden.get('shownbrowser')} frames a second, want 20 or more")
    if ticks < 8:
        fails.append(f"{case}: the hidden page's timer ran {ticks:.1f} ticks a second, want 8 or more")
    if shown.get("hiddenbrowser", 0) < 20:
        fails.append(f"{case}: shown, the browser paints {shown.get('hiddenbrowser')} frames a second, want 20 or more")
    if again.get("hiddenbrowser", 99) > 12:
        fails.append(f"{case}: hidden again, the browser paints {again.get('hiddenbrowser')} a second, want 12 or less")
    return fails


# PERF-16 part 4: bytes the main thread may allocate a frame in each part of the map draw (probe mapsplit
# alloc_bytes, per frame drawn or held). Before the cuts: busycrowd walking tiles 13681, entities 35000 (an animated
# look each frame for each blinking eyelid, its values the same for 20 s), sprites 10584 and planes 4360 (a closure
# and a delegate for each render target pass and each plane).
GARBAGE_LIMITS = {
    # sort: the kept sort's arrays are kept (0 bytes a frame measured)
    "busycrowd walk": {"tiles": 2000, "entities": 5000, "sprites": 2000, "planes": 2000, "sort": 200},
    # Translucent humans: a shader copy for each group drawn (99391 bytes a frame in planes before; 12139 with
    # the shader copies kept, before the closures went)
    "busycrowd tint": {"planes": 2000},
    # PERF-11 engine light (scenes/lightship, 3 lamps, pose 33, eye on the host): light = the light's update each
    # frame, lightdraw = its draws. Before: a new field, view arrays and tile objects for each source of another grid
    # each frame: 45000-48500 bytes a frame drifting / turning.
    "light still": {"light": 400, "lightdraw": 1500},
    "light drift": {"light": 3000, "lightdraw": 1500},
    # A turning ship changes the field's size each frame: buffers that only grow (1644 bytes a frame when made again)
    "light turn": {"light": 600, "lightdraw": 1500},
    "light off drift": {"light": 3000},
}


def run_mapgarbage(case, golden, odh, Probe, ProbeError):
    """The map draw's garbage (PERF-16 part 4): bytes allocated a frame in each part of the map draw, in scenes that
    work each path: scenes/busycrowd (-D AUTO, fire, bonfires and chat off: no particles), the eye walking (sight
    worked out each frame the view moves). Limits in GARBAGE_LIMITS."""
    p = Probe("odprobe", timeout=30)
    got = {}

    def split(label, secs=2.0):
        p.send("mapsplit", "on")
        a = p.send("loopstats")
        time.sleep(secs)
        s = p.send("mapsplit", "get")
        b = p.send("loopstats")
        n = max(1, b["frames"] - a["frames"])
        got[label] = {k: round(v / n) for k, v in s["alloc_bytes"].items()}

    odh("scene", "busycrowd", 500, 500, "--od-only", "--wait", 0, "-D", "AUTO", "--cvar", p.cvar)
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 2)  # loopstats count frames with it on
        wait_crowd(p)
        for c in ("bonfire 0", "burn 0", "chat 0"):
            p.command(c)
        p.command("eyewalk 1")
        # The crowd's looks settle for 1-3 s after the commands above (about 300 KB in the entities part, once):
        # the window starts after two half seconds in a row of the walk with nothing allocated there (it comes in
        # bursts), else after 8 s anyway
        time.sleep(1.5)
        t_settle, quiet = time.time(), 0
        while time.time() - t_settle < 8 and quiet < 2:
            p.send("mapsplit", "on")
            time.sleep(0.5)
            quiet = 0 if p.send("mapsplit", "get")["alloc_bytes"].get("entities") else quiet + 1
        print(f"  {case}: busycrowd settled {time.time() - t_settle:.1f} s after the first 1.5 s")
        split("busycrowd walk")
        p.command("tint 1")  # still walking: a held frame draws nothing
        time.sleep(1)
        split("busycrowd tint")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    odh("stop", "all")
    # The engine light while a lit ship moves: its own and the host's lamps are other grids' sources for each layer
    p = Probe("odprobe", timeout=30)
    odh("scene", "lightship", 500, 500, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 2)
        p.set_cvar("opendream.engine_lighting", "true")
        p.command("lamps 1 1 1")
        p.command("eye 0")
        p.command("pose 33")
        for label, cmd, pixel in (("light still", "drift 0 0 0", "true"), ("light drift", "drift 1 0.4 0", "true"),
                                  ("light turn", "drift 0 0 15", "true"), ("light off drift", "drift 1 0.4 0", "false")):
            p.set_cvar("opendream.engine_light_pixel_sources", pixel)
            p.command(cmd)
            time.sleep(0.7)
            split(label, 1.5)
            if label == "light turn" and not p.send("status").get("light_pixel_sources"):
                return [f"{case}: lightship drew no pixel sources: the light's moving path was not worked"]
            p.command("drift 0 0 0")
            p.command("pose 33")
    except ProbeError as e:
        return [f"{case}: lightship probe: {e}"]
    fails = []
    for label, parts in got.items():
        print(f"  {case}: {label}: bytes a frame by part {({k: v for k, v in parts.items() if v})}")
        for part, limit in GARBAGE_LIMITS.get(label, {}).items():
            if parts.get(part, 0) > limit:
                fails.append(f"{case}: {label}: {parts[part]} bytes a frame allocated in the map draw's {part}, "
                             f"want {limit} or less")
    return fails


KS_COLOURS = dict(SC_COLOURS, redblue=(127, 0, 128), tealblue=(0, 127, 128))


def keptsort_want(n, side):
    odd = n % 2 == 1
    want = {(2, 4): "red" if odd else "blue", (3, 4): "red" if odd else "blue",
            (4, 4): ("redblue", "tealblue", "redblue", "green")[n], (5, 4): "cyan" if odd else "white",
            (7, 4): "purple" if odd else "white", (8, 4): "white" if odd else "green",
            (3, 6): "white" if odd else "red"}
    if odd:
        want.update({(9, 7): "blue", (9, 8): "blue", (9, 9): "red"})
    else:
        want.update({(9, 6): "red", (9, 7): "red" if side else "blue", (9, 8): "blue"})
    return want


def _tiles_bad(img, want, colours=KS_COLOURS, tol=10):
    bad = []
    for (x, y), name in want.items():
        if img is None:
            return ["no frame"]
        x0, y0, x1, y1 = _turfcache_box(img, x, y)
        tile = img[y0:y1, x0:x1, :3]
        off = np.abs(tile - np.array(colours[name], dtype=np.int16)).max(axis=2)
        if off.max() > tol:
            oy, ox = np.unravel_index(int(off.argmax()), off.shape)
            bad.append(f"{x},{y} want {name} got {tuple(int(v) for v in tile[oy, ox])}")
    return bad


def _wait_log(server_log, start, text, secs=5):
    log = server_log()
    deadline = time.time() + secs
    while time.time() < deadline:
        if log.exists():
            with open(log, "rb") as f:
                f.seek(start)
                if text in f.read().decode("utf-8", "replace"):
                    return True
        time.sleep(0.05)
    return False


def _log_size(server_log):
    log = server_log()
    return log.stat().st_size if log.exists() else 0


def run_keptsort(case, golden, odh, Probe, ProbeError, server_log):
    """scenes/keptsort (PERF-16): the map's sprite order is kept from frame to frame (opendream.kept_sort) and must
    never draw an old order: a layer change, a plane change, an overlay added between two other objects and over
    them, a new object, one that enters the view, one deleted, an object over a turf's overlay, a tall object that
    moves behind another on a SIDE_MAP map. Steps 0-3 twice, topdown and SIDE_MAP; after each, each tile's colour,
    and the same 20 frames later. Each kept sort is compared with a full sort of the same list (probe keptsort
    verify): 0 differ; the kept order must be used."""
    fails = []
    for label, extra in ((case, ()), (case + "-side", ("-D", "SIDE"))):
        fails += _keptsort_once(label, extra, odh, Probe, ProbeError, server_log)
    return fails


def _keptsort_once(label, extra, odh, Probe, ProbeError, server_log):
    p = Probe("odprobe", timeout=20)
    odh("scene", "keptsort", 352, 352, "--od-only", "--wait", 0, *extra, "--cvar", p.cvar)
    side = bool(extra)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        for c in ("sprite_cache", "turf_cache", "kept_sort"):
            p.set_cvar(f"opendream.{c}", "true")
        p.send("keptsort", "verify", "on")
        p.send("spritecache", "verify", "on")
        k0 = p.send("keptsort", "verify", "get")
        for rnd, n in enumerate((0, 1, 2, 3, 0, 1, 2, 3)):
            if rnd:
                start = _log_size(server_log)
                p.command(f"ksort-step {n}")
                _wait_log(server_log, start, f"KEPTSORT step {n}")
            want = keptsort_want(n, side)
            deadline, img, bad = time.time() + 1.5, None, []
            while time.time() < deadline:
                p.framewatch(3)
                img = frame_dump(p)
                bad = _tiles_bad(img, want)
                if not bad:
                    break
            if bad:
                if img is not None:
                    Image.fromarray(np.uint8(img)).save(OUT / f"{label}_step{rnd}.png")
                fails.append(f"{label}: step {n} (round {rnd}): {'; '.join(bad)} (out/{label}_step{rnd}.png)")
                break
            p.framewatch(20)
            again = frame_dump(p)
            bad = _tiles_bad(again, want)
            if bad:
                Image.fromarray(np.uint8(again)).save(OUT / f"{label}_late{rnd}.png")
                fails.append(f"{label}: step {n} (round {rnd}), 20 frames later: {'; '.join(bad)} "
                             f"(out/{label}_late{rnd}.png)")
                break
        k = p.send("keptsort", "verify", "get")
        v = p.send("spritecache", "verify", "get")
        p.send("keptsort", "verify", "off")
        p.send("spritecache", "verify", "off")
        frames = k["frames"] - k0["frames"]
        placed = k["placed"] - k0["placed"]
        full = k["full"] - k0["full"]
        print(f"  {label}: kept sorts {frames} (full {full}), compared {k['compared']}, differ {k['differ']}; "
              f"sprites placed from the last order {placed}, merged {k['loose'] - k0['loose']}, "
              f"moved {k['moved'] - k0['moved']}; kept lists differ {v['mismatches']} of {v['compared']}")
        if k["differ"]:
            fails.append(f"{label}: {k['differ']} of {k['compared']} kept sorts differ from a full sort "
                         f"(last: {k['last']})")
        if k["compared"] < 100:
            fails.append(f"{label}: {k['compared']} kept sorts compared, want 100 or more")
        if placed < 10 * max(1, frames - full):
            fails.append(f"{label}: {placed} sprites placed from the last order in {frames - full} kept sorts: the "
                         "kept order was not used")
        if v["mismatches"]:
            fails.append(f"{label}: {v['mismatches']} kept sprite lists differ (last: {v['last']})")
    except ProbeError as e:
        return fails + [f"{label}: probe: {e}"]
    return fails


CACHE_CVARS = ("sprite_cache", "turf_cache", "kept_sort")


def _caches(p, on):
    for c in CACHE_CVARS:
        p.set_cvar(f"opendream.{c}", "true" if on else "false")


def run_cachejumps(case, golden, odh, Probe, ProbeError, server_log, scene_port):
    """scenes/keptsort (PERF-16): the sprite cache, the turf cache and the kept sort when the view jumps: an eye
    teleport (6,6 to 30,30 and back, kept turf lists still there), client.view 5 -> 7 -> 5, a reconnect (the client
    leaves and joins again). The pictures with the caches off are taken first; with all caches on and both verify
    modes on, the picture after each jump must be the same (within 1.5 s and 20 frames later) and no kept list or
    kept sort may differ. Topdown and SIDE_MAP."""
    fails = []
    for label, extra in ((case, ()), (case + "-side", ("-D", "SIDE"))):
        fails += _cachejumps_once(label, extra, odh, Probe, ProbeError, server_log, scene_port)
    return fails


def _cachejumps_once(label, extra, odh, Probe, ProbeError, server_log, scene_port):
    p = Probe("odprobe", timeout=20)
    odh("scene", "keptsort", 352, 352, "--od-only", "--wait", 0, *extra, "--cvar", p.cvar)
    fails = []

    def verb(cmd, mark):
        start = _log_size(server_log)
        p.command(cmd)
        if not _wait_log(server_log, start, mark):
            fails.append(f"{label}: no '{mark}' in the server log after {cmd}")

    def settled():
        p.framewatch(10)
        return frame_dump(p)

    def same(what, ref):
        deadline, img, n = time.time() + 1.5, None, -1
        while time.time() < deadline:
            p.framewatch(2)
            img = frame_dump(p)
            n = -1 if img is None or img.shape != ref.shape else int((np.abs(img - ref).max(axis=2) > 8).sum())
            if n == 0:
                break
        if n == 0:
            p.framewatch(20)
            img = frame_dump(p)
            n = -1 if img is None or img.shape != ref.shape else int((np.abs(img - ref).max(axis=2) > 8).sum())
            if n == 0:
                return True
            what += " (20 frames later)"
        name = f"{label}_{what.split()[0]}"
        if img is not None:
            Image.fromarray(np.uint8(img)).save(OUT / f"{name}.png")
        Image.fromarray(np.uint8(ref)).save(OUT / f"{name}_want.png")
        fails.append(f"{label}: after {what}: {n} pixels differ from the picture with the caches off "
                     f"(out/{name}.png, {name}_want.png)")
        return False

    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        _caches(p, False)
        refs = {"far": None, "near": None, "home": None, "view7": None}
        verb("eyeto 30 30", "KEPTSORT eye 30,30")
        refs["far"] = settled()
        verb("eyeto 10 8", "KEPTSORT eye 10,8")
        refs["near"] = settled()
        verb("eyeto 6 6", "KEPTSORT eye 6,6")
        refs["home"] = settled()
        verb("setview 7", "KEPTSORT view 7")
        refs["view7"] = settled()
        verb("setview 5", "KEPTSORT view 5")
        if any(r is None for r in refs.values()):
            return fails + [f"{label}: no frame dumped"]
        _caches(p, True)
        p.send("spritecache", "verify", "on")
        p.send("keptsort", "verify", "on")
        p.framewatch(30)  # caches filled at home
        ok = same("start", refs["home"])
        if ok:
            verb("eyeto 30 30", "KEPTSORT eye 30,30")
            ok = same("teleport far", refs["far"])
        if ok:
            verb("eyeto 6 6", "KEPTSORT eye 6,6")
            ok = same("teleport back", refs["home"])
        # A jump of 4 and 2 tiles: most kept lists stay in view and move
        if ok:
            verb("eyeto 10 8", "KEPTSORT eye 10,8")
            ok = same("teleport near", refs["near"])
        if ok:
            verb("eyeto 6 6", "KEPTSORT eye 6,6")
            ok = same("teleport home", refs["home"])
        if ok:
            verb("setview 7", "KEPTSORT view 7")
            ok = same("view 7", refs["view7"])
        if ok:
            verb("setview 5", "KEPTSORT view 5")
            ok = same("view 5 again", refs["home"])
        if ok:
            start = _log_size(server_log)
            p.send("disconnect")
            deadline = time.time() + 15
            while True:
                try:
                    p.send("connect", scene_port())
                    break
                except ProbeError:
                    if time.time() > deadline:
                        raise
                    time.sleep(0.1)
            if not _wait_log(server_log, start, "KEPTSORT login", 15):
                fails.append(f"{label}: no login after the reconnect")
            deadline = time.time() + 10
            while time.time() < deadline and p.send("status").get("runlevel") != "InGame":
                time.sleep(0.1)
            # The window can take another size on the join: the picture with the caches off is taken after it
            time.sleep(1)
            early = frame_dump(p)
            p.framewatch(20)
            late = frame_dump(p)
            _caches(p, False)
            ref = settled()
            _caches(p, True)
            for what, img in (("reconnect", early), ("reconnect (20 frames later)", late)):
                n = -1 if img is None or ref is None or img.shape != ref.shape else \
                    int((np.abs(img - ref).max(axis=2) > 8).sum())
                if n:
                    name = f"{label}_{what.split()[0]}"
                    if img is not None:
                        Image.fromarray(np.uint8(img)).save(OUT / f"{name}.png")
                    if ref is not None:
                        Image.fromarray(np.uint8(ref)).save(OUT / f"{name}_want.png")
                    fails.append(f"{label}: after {what}: {n} pixels differ from the picture with the caches off "
                                 f"(out/{name}.png, {name}_want.png)")
                    break
        v = p.send("spritecache", "verify", "get")
        k = p.send("keptsort", "verify", "get")
        p.send("spritecache", "verify", "off")
        p.send("keptsort", "verify", "off")
        print(f"  {label}: kept lists compared {v['compared']}, differ {v['mismatches']}; kept sorts compared "
              f"{k['compared']}, differ {k['differ']}")
        if v["mismatches"]:
            fails.append(f"{label}: {v['mismatches']} of {v['compared']} kept sprite lists differ (last: {v['last']})")
        if k["differ"]:
            fails.append(f"{label}: {k['differ']} of {k['compared']} kept sorts differ (last: {k['last']})")
        if v["compared"] < 100 or k["compared"] < 50:
            fails.append(f"{label}: too few compared: kept lists {v['compared']}, kept sorts {k['compared']}")
    except ProbeError as e:
        return fails + [f"{label}: probe: {e}"]
    return fails


def turfcache_want(n):
    odd = n % 2 == 1
    return {(2, 4): "red" if odd else "floor", (3, 4): "blue" if odd else "floor",
            (4, 4): "purple" if odd else "yellow", (5, 4): "cyan" if odd else "floor",
            (6, 4): "red" if odd else "white", (7, 4): None if odd else "white",
            (9, 4): "green" if n >= 2 else None, (10, 4): "cyan" if odd else "purple",
            (2, 6): "green" if odd else "floor", (3, 6): "blue" if odd else "red",
            (4, 6): "green" if odd else "red"}


def _turfcache_box(img, x, y):
    """Pixels of a tile of the 11x11 map (352 px, letterboxed into the frame), less a margin"""
    h, w = img.shape[:2]
    s = h / 352
    ox = (w - 352 * s) / 2
    x0, y0, m = ox + (x - 1) * 32 * s, (11 - y) * 32 * s, 4 * s
    return int(x0 + m), int(y0 + m), int(x0 + 32 * s - m), int(y0 + 32 * s - m)


def run_turfcache(case, golden, odh, Probe, ProbeError, server_log):
    """scenes/turfcache (PERF-16 part 5): each turf's sprite list is kept (opendream.turf_cache) and must never show
    an old turf: a replaced turf, an overlay, an underlay, icon_state, colour, alpha, a fixed icon animation, an
    invisible overlay and see_invisible, the turf's area, a decal, overlays replaced, an overlay on another plane.
    Steps 0-3 twice; after each, each tile's colour; kept lists compared with lists made again (verify); turfs must
    come from the cache. Eye at 6,6, view 5 (tiles 1..11), 32 px tiles."""
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 352, 352, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.sprite_cache", "true")
        p.set_cvar("opendream.turf_cache", "true")
        p.send("chunkbake", "off")  # The turf cache is what is tested (DEV-51 images have case turfbake)
        p.send("spritecache", "verify", "on")
        st0 = p.send("status")
        for rnd, n in enumerate((0, 1, 2, 3, 0, 1, 2, 3)):
            if rnd:
                log = server_log()
                start = log.stat().st_size if log.exists() else 0
                p.command(f"tstep {n}")
                deadline = time.time() + 5
                while time.time() < deadline:
                    with open(log, "rb") as f:
                        f.seek(start)
                        if f"TURFCACHE step {n}" in f.read().decode("utf-8", "replace"):
                            break
                    time.sleep(0.05)
            want = turfcache_want(n)
            deadline, img, bad = time.time() + 1.5, None, []
            while time.time() < deadline:
                p.framewatch(3)
                img = frame_dump(p)
                bad = []
                for (x, y), name in want.items():
                    if name is None:
                        continue
                    if img is None:
                        bad.append(f"{x},{y} no frame")
                        continue
                    x0, y0, x1, y1 = _turfcache_box(img, x, y)
                    tile = img[y0:y1, x0:x1, :3]
                    off = np.abs(tile - np.array(SC_COLOURS[name], dtype=np.int16)).max(axis=2)
                    if off.max() > 8:
                        oy, ox = np.unravel_index(int(off.argmax()), off.shape)
                        bad.append(f"{x},{y} want {name} got {tuple(int(v) for v in tile[oy, ox])}")
                if not bad:
                    break
            if bad:
                if img is not None:
                    Image.fromarray(np.uint8(img)).save(OUT / f"{case}_step{rnd}.png")
                fails.append(f"{case}: step {n} (round {rnd}): {'; '.join(bad)} (out/{case}_step{rnd}.png)")
                break
            # The fixed animation (8,4) keeps going from the kept list: red and blue both in 0.5 s of frames
            seen = set()
            t0 = time.time()
            while time.time() - t0 < 1.0 and len(seen) < 2:
                frame = frame_dump(p)
                if frame is None:
                    continue
                x0, y0, x1, y1 = _turfcache_box(frame, 8, 4)
                c = tuple(int(v) for v in frame[(y0 + y1) // 2, (x0 + x1) // 2, :3])
                seen.add("red" if c == (255, 0, 0) else "blue" if c == (0, 0, 255) else str(c))
            if not {"red", "blue"} <= seen:
                fails.append(f"{case}: step {n} (round {rnd}): the animated turf 8,4 showed {sorted(seen)}, want "
                             "red and blue")
                break
        v = p.send("spritecache", "verify", "get")
        st1 = p.send("status")
        hits = st1.get("turf_cache_hits", 0) - st0.get("turf_cache_hits", 0)
        print(f"  {case}: kept lists compared {v['compared']}, differ {v['mismatches']}; turfs from the cache {hits}")
        if v["mismatches"]:
            fails.append(f"{case}: {v['mismatches']} of {v['compared']} kept sprite lists differ from lists made "
                         f"again (last: {v['last']})")
        if hits < 1000:
            fails.append(f"{case}: {hits} turfs from the turf cache, want 1000 or more")
        p.send("chunkbake", "default")
    except ProbeError as e:
        return fails + [f"{case}: probe: {e}"]
    finally:
        odh("stop", "all")
    return fails


def run_tilevis(case, golden, odh, Probe, ProbeError, server_log):
    """scenes/tilevis: the tiles of sight are kept while the eye stays on its tile. After each change (eye step,
    opacity, see_invisible, an opaque atom deleted, moved, a turf made a wall, an opaque atom whose icon comes late)
    the tiles must be worked out again: probe tilevis verify compares the kept tiles' inputs with ones gathered again
    in each frame that uses them (0 differ), and the count of tiles worked out must go up. Env TILEVIS_BREAK=key, seevis
    or state (comma list) turns that part off (to show the case fails without it: "key,state" at the eye step, as a
    sprite state of the moved eye also marks the tiles; "seevis" at see_invisible)."""
    import os
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 352, 352, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.send("tilevis", "verify", "on")
        for part in filter(None, os.environ.get("TILEVIS_BREAK", "").split(",")):
            p.send("tilevis", part, "off")
        # TILEVIS_ON=samelookbreak: every sprite state taken as the same look (no opacity marks)
        for part in filter(None, os.environ.get("TILEVIS_ON", "").split(",")):
            p.send("tilevis", part, "on")
        names = {1: "eye step", 2: "opacity", 3: "see_invisible", 4: "deleted", 5: "moved", 6: "turf wall",
                 7: "late icon", 8: "opaque glide"}
        for n in (0, 1, 2, 3, 4, 5, 6, 7, 8):
            before = p.send("tilevis", "get")
            log = server_log()
            start = log.stat().st_size if log.exists() else 0
            p.command(f"tstep {n}")
            deadline = time.time() + 5
            while time.time() < deadline:
                with open(log, "rb") as f:
                    f.seek(start)
                    if f"TILEVIS step {n}" in f.read().decode("utf-8", "replace"):
                        break
                time.sleep(0.05)
            # Frames until a glide (32 px at 4 px a tick, 20 fps world: 0.4 s) and a run-time icon's load are over
            p.framewatch(30)
            after = p.send("tilevis", "get")
            if n == 0:
                continue
            verified = after["verified"] - before["verified"]
            worked = after["worked_out"] - before["worked_out"]
            print(f"  {case}: step {n} {names[n]}: worked out {worked}, kept frames verified {verified}, "
                  f"differ {after['differ']}")
            if after["differ"]:
                fails.append(f"{case}: step {n} ({names[n]}): {after['differ']} kept frames differ, first: {after['first']}")
                break
            if worked < 1:
                fails.append(f"{case}: step {n} ({names[n]}): the tiles were not worked out again")
            if verified < 10:
                fails.append(f"{case}: step {n} ({names[n]}): only {verified} kept frames verified")
            # PERF-19: each drawn step of a glide marked the tiles (and the light) again: about one a frame
            if n == 8 and worked > 3:
                fails.append(f"{case}: step 8 (opaque glide): tiles worked out {worked} times in 30 frames, want 3 or "
                             f"less (one move of a tile)")
    except ProbeError as e:
        return fails + [f"{case}: probe: {e}"]
    return fails
