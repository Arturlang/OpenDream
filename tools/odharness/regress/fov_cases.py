"""Client case fovglide (MISC-59): the SS14 vision picture, scenes/lightship verb column (host wall column at x 12,
y 24 to 36, open gap at 12,29; viewer at 14,30). No lamps: the light plane is clear, so the frame is the grey floor
where a tile is drawn, black where it is not, and darker where the vision shading covers it.

- off: SS14 vision off, the frame equals regress/golden/fovglide_off.png (BYOND's tile rule, recorded on 78464dc3
  before the change; FOVGLIDE_RECORD=1 records it again).
- tiles: SS14 vision on, still, eye at 14,30, 13,30 (beside the column) and 16,32 (the gap at a slant). West of the
  column only the wedge past the gap is seen. A tile part of which the shading lights (lines from the eye or its 3 x 3
  sample square, as the shader) shows that part (before: the whole tile black when its centre and 4 points at +-0.3
  were not reached from the eye tile's centre); a tile no such line reaches stays black.
- glide: one step south, glide 2 px a tick (0.8 s): in each frame the upper edge of the wedge past the gap gives the
  eye's y the shading was cast from (the edge goes through the gap's corner 12.5,29.5). Over the frames of the step
  it takes several places between 29 and 30 (before: one, the new tile, for the whole step). No frame without the
  wedge.
"""
import os
import time
from pathlib import Path

import numpy as np
from PIL import Image

OUT = Path(__file__).resolve().parent.parent / "out" / "fovglide"
GOLDEN = Path(__file__).resolve().parent / "golden" / "fovglide_off.png"
EYE = (14, 30)
WALLS = {(12, y) for y in range(24, 37) if y != 29}
VIEW = 11
LIT = 100           # of 255: a pixel counts as lit
SUB = 8             # sample points a tile side for the reached share
GLIDE_MIN_PLACES = 3


def blocked(ax, ay, bx, by, own):
    """The segment a -> b passes through the inside of a wall square (not the end's own tile)"""
    for wx, wy in WALLS:
        if (wx, wy) == own:
            continue
        lox, hix, loy, hiy = wx - 0.5, wx + 0.5, wy - 0.5, wy + 0.5
        t0, t1 = 0.0, 1.0
        ok = True
        for d, p, lo, hi in ((bx - ax, ax, lox, hix), (by - ay, ay, loy, hiy)):
            if abs(d) < 1e-12:
                if p <= lo or p >= hi:
                    ok = False
                    break
                continue
            ta, tb = (lo - p) / d, (hi - p) / d
            t0, t1 = max(t0, min(ta, tb)), min(t1, max(ta, tb))
        if ok and t1 - t0 > 1e-6:
            return True
    return False


def reached_share(x, y, eyes, eye_tile):
    """Share of SUB x SUB points of tile (x, y) a line from one of the eye points reaches"""
    n = 0
    for i in range(SUB):
        for j in range(SUB):
            qx, qy = x - 0.5 + (i + 0.5) / SUB, y - 0.5 + (j + 0.5) / SUB
            if (x, y) == eye_tile or any(not blocked(ex, ey, qx, qy, (x, y)) for ex, ey in eyes):
                n += 1
    return n / (SUB * SUB)


def tile_box(img, x, y, eye=EYE, inset=2):
    h, w = img.shape[:2]
    t = min(w, h) / VIEW
    x0 = w / 2 + (x - eye[0] - 0.5) * t
    y0 = h / 2 - (y - eye[1] + 0.5) * t
    return img[int(y0 + inset):int(y0 + t - inset), int(x0 + inset):int(x0 + t - inset)]


def lit_share(img, x, y):
    box = tile_box(img, x, y).max(axis=2)
    return float((box > LIT).mean()), float(box.mean())


def settled(p, timeout=6.0):
    dump_dir = p.dir / "framedump"
    last, deadline = None, time.time() + timeout
    while time.time() < deadline:
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
        frames = sorted(dump_dir.glob("*.png"))
        if frames:
            img = np.asarray(Image.open(frames[-1]).convert("RGB")).astype(np.int16)
            if last is not None and last.shape == img.shape and np.array_equal(last, img):
                return img
            last = img
        time.sleep(0.2)
    return last


def upper_edge_eye_y(img):
    """The eye y implied by the wedge's upper edge between host x 9 and 11, the frame's own scroll left out: the
    slope of the edge through corner 12.5,29.5 is (eye y - 29.5) / (14 - 12.5). None when no wedge."""
    h, w = img.shape[:2]
    t = min(w, h) / VIEW
    g = img.max(axis=2)
    tops = []
    for x in (9.0, 11.0):
        col = int(round(w / 2 + (x - EYE[0]) * t))
        rows = np.nonzero(g[:, col] > LIT)[0]
        if not len(rows):
            return None
        tops.append(rows[0])
    slope = (tops[0] - tops[1]) / (2 * t)
    return 29.5 + 1.5 * slope


def run_fovglide(case, golden, odh, Probe, ProbeError):
    OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "lightship", 420, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, lines = [], []

    def note(line):
        lines.append(line)
        print(f"  {case}: {line}")

    try:
        p.wait_ready()
        # The tile rule against the sharp shading: feathering blurs thin lit slivers (fovfeather tests it)
        p.set_cvar("opendream.sight_feather", 0)
        # Visibility checks: hidden tiles black, not the dim map (SIGHT-25)
        p.set_cvar("opendream.sight_hidden_on", "false")
        p.command("lamps 0 0 0")
        p.command("column 1")
        p.command("rays 0")
        time.sleep(0.3)
        off = settled(p)
        if off is None:
            fails.append(f"{case}: off: no frame")
        else:
            Image.fromarray(off.astype(np.uint8)).save(OUT / "off.png")
            if os.environ.get("FOVGLIDE_RECORD") or not GOLDEN.exists():
                Image.fromarray(off.astype(np.uint8)).save(GOLDEN)
                note(f"off: golden recorded {GOLDEN.name}")
            else:
                ref = np.asarray(Image.open(GOLDEN).convert("RGB")).astype(np.int16)
                diff = int((np.abs(ref - off).max(axis=2) > 0).sum()) if ref.shape == off.shape else -1
                note(f"off: pixels differing from the golden {diff}")
                if diff != 0:
                    fails.append(f"{case}: SS14 vision off: {diff} px differ from the old picture")

        p.command("rays 1")
        parts = hidden = 0
        # (13, 30): beside the column, the wedge comes only from the shader's eye square; (16, 32): the gap at a
        # slant, a thin wedge over parts of tiles
        for eye in ((14, 30), (13, 30), (16, 32)):
            p.command(f"goto_xy {eye[0]} {eye[1]}")
            time.sleep(0.3)
            on = settled(p)
            if on is None:
                fails.append(f"{case}: tiles {eye}: no frame")
                continue
            Image.fromarray(on.astype(np.uint8)).save(OUT / f"rays_still_{eye[0]}_{eye[1]}.png")
            eyes = [(eye[0] + dx, eye[1] + dy) for dx in (-0.3, 0, 0.3) for dy in (-0.3, 0, 0.3)]
            # SIGHT-25: beside a wall's corner the eye also looks from 0.55 tile into the diagonal tile (lean)
            lean = [(eye[0] + 0.55 * sx, eye[1] + 0.55 * sy) for sx in (-1, 1) for sy in (-1, 1)
                    if (eye[0] + sx, eye[1] + sy) not in WALLS
                    and ((eye[0] + sx, eye[1]) in WALLS) != ((eye[0], eye[1] + sy) in WALLS)]
            for x in range(eye[0] - 5, 12):
                for y in range(eye[1] - 5, eye[1] + 6):
                    # Walls, and the tiles BYOND's rule may show next to the viewer (SIGHT-25: not shaded)
                    if (x, y) in WALLS or max(abs(x - eye[0]), abs(y - eye[1])) <= 2:
                        continue
                    share = max(reached_share(x, y, [eye], eye), reached_share(x, y, lean, eye) if lean else 0)
                    soft = reached_share(x, y, eyes + lean, eye)
                    box = tile_box(on, x, y, eye).max(axis=2)
                    got, mean, top = float((box > LIT).mean()), float(box.mean()), int(box.max())
                    if soft == 0:
                        hidden += 1
                        if mean > 2:
                            fails.append(f"{case}: eye {eye}: tile {x},{y} no line reaches is not dark: mean {mean:.1f}")
                    elif share < 0.02:
                        # Only the soft edge reaches it (lines from the eye's sample square, as the shader's)
                        if soft >= 0.05:
                            parts += 1
                            note(f"eye {eye}: tile {x},{y} soft edge only {soft:.2f}, brightest {top}")
                            if top < 15:
                                fails.append(f"{case}: eye {eye}: tile {x},{y} in the soft edge ({soft:.0%}) is all "
                                             f"black, brightest {top} (the whole tile hidden)")
                    elif share < 1:
                        parts += 1
                        note(f"eye {eye}: tile {x},{y} reached {share:.2f}, lit {got:.2f}, brightest {top}")
                        if top < 15 or (share >= 0.15 and got < 0.5 * share):
                            fails.append(f"{case}: eye {eye}: tile {x},{y} is {share:.0%} reached but {got:.0%} lit, "
                                         f"brightest {top} (the whole tile hidden)")
                        if got > share + 0.35:
                            fails.append(f"{case}: eye {eye}: tile {x},{y} is {share:.0%} reached but {got:.0%} lit (no shading)")
        note(f"tiles: {parts} partly reached tiles checked, {hidden} unreached tiles dark")
        if not parts or not hidden:
            fails.append(f"{case}: tiles: the check found {parts} partly reached and {hidden} unreached tiles")

        p.command("goto_xy 14 30")
        time.sleep(0.2)
        settled(p)
        dump_dir = p.dir / "framedump"
        for f in dump_dir.glob("*.png"):
            f.unlink()
        # South: the gap stays open to the eye all the step (north closes the wedge at 14,31)
        on_rays = p.send("mapsplit", "on")
        p.framedump(70, 70, "stepglide 2 2")
        split_rays = p.send("mapsplit", "get")
        files = sorted(dump_dir.glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
        ys, empty = [], 0
        for f in files:
            img = np.asarray(Image.open(f).convert("RGB")).astype(np.int16)
            y = upper_edge_eye_y(img)
            if y is None:
                empty += 1
            else:
                ys.append(y)
        if files:
            for f in (files[0], files[len(files) // 2], files[-1]):
                (OUT / f"glide_{f.name}").write_bytes(f.read_bytes())
        inner = sorted({round(y, 1) for y in ys if 29.25 < y < 29.85})
        note(f"glide: {len(files)} frames kept, {empty} without the wedge; eye y from the edge "
             f"{[round(y, 2) for y in ys[:: max(1, len(ys) // 12)]]}; places between tiles {len(inner)}")
        if empty:
            fails.append(f"{case}: glide: {empty} frames without the wedge past the gap")
        if len(inner) < GLIDE_MIN_PLACES:
            fails.append(f"{case}: glide: the shadow edge took {len(inner)} places between the tiles in one step, "
                         f"want {GLIDE_MIN_PLACES} or more (cast from the eye's tile, not the drawn eye)")
        # Cost: map draw parts in the same step with SS14 vision off (the scene's ship grid makes both work the tiles
        # out each frame)
        p.command("rays 0")
        p.command("goto_xy 14 30")
        settled(p)
        on_off = p.send("mapsplit", "on")
        p.framedump(70, 1, "stepglide 2 2")
        split_off = p.send("mapsplit", "get")
        p.send("mapsplit", "off")
        for label, s, s0 in (("SS14 vision", split_rays, on_rays), ("BYOND rule", split_off, on_off)):
            n = max(1, s.get("frames_rendered", 0) - s0.get("frames_rendered", 0))
            ms = s["ms"]
            note(f"cost, {label}: tiles {ms['tiles'] / n * 1000:.0f} us a frame, light {ms['light'] / n * 1000:.0f} us, "
                 f"lightdraw {ms['lightdraw'] / n * 1000:.0f} us, all parts {sum(ms.values()) / n * 1000:.0f} us; tiles "
                 f"alloc {s['alloc_bytes']['tiles'] / n:.0f} B a frame")
        p.command("goto_xy 14 30")
        p.command("column 0")
        p.set_cvar("opendream.sight_feather", 1)
        p.set_cvar("opendream.sight_hidden_on", "true")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    (OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


WU_OUT = Path(__file__).resolve().parent.parent / "out" / "fovworldup"
WU_DIFF = 40        # of 255: a pixel differs
WU_MAX_SHARE = 0.03  # of the compared square


def turned_diff(ship_up, world_up):
    """Share of pixels that differ between the World up frame and the Ship up frame turned 90 degrees
    counterclockwise about the screen centre (the eye), best of a few pixel shifts (the host's pixel snap)"""
    h, w = ship_up.shape[:2]
    half = int(min(w, h) * 0.35)
    cy, cx = h // 2, w // 2
    a = np.rot90(ship_up[cy - half - 4:cy + half + 4, cx - half - 4:cx + half + 4], 1)
    b = world_up[cy - half:cy + half, cx - half:cx + half]
    best = 1.0
    for dy in range(9):
        for dx in range(9):
            part = a[dy:dy + 2 * half, dx:dx + 2 * half]
            if part.shape != b.shape:
                continue
            best = min(best, float((np.abs(part - b).max(axis=2) > WU_DIFF).mean()))
    return best


def run_fovworldup(case, golden, odh, Probe, ProbeError):
    """MISC-60 items 3/4: aboard the lightship ship turned 90 degrees, the viewer just inside its hole, lamps and a
    moving light on. World up must show the Ship up picture turned 90 degrees about the eye: the Line of sight
    shading, the engine light, moving lights and the Cast shadows light turn with the map (before: drawn unturned)."""
    WU_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "lightship", 440, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "true")
        p.command("lamps 1 1 1")
        p.command("dyn 1")
        p.command("pose 90")
        p.command("eye 1")
        for label, rays, look in (("shading", 1, 0), ("light", 0, 0), ("cast shadows", 0, 1)):
            p.command(f"rays {rays}")
            p.set_cvar("opendream.light_look", look)
            frames = []
            for cam in (0, 1):
                p.set_cvar("opendream.shuttle_camera", cam)
                img = settled(p)
                if img is None:
                    break
                Image.fromarray(img.astype(np.uint8)).save(WU_OUT / f"{label.replace(' ', '_')}_cam{cam}.png")
                frames.append(img)
            if len(frames) < 2:
                fails.append(f"{case}: {label}: no frame")
                continue
            share = turned_diff(frames[0], frames[1])
            print(f"  {case}: {label}: World up differs from Ship up turned in {share:.1%} of the square")
            if share > WU_MAX_SHARE:
                fails.append(f"{case}: {label}: World up is not the Ship up picture turned ({share:.1%} of pixels "
                             f"differ, limit {WU_MAX_SHARE:.0%})")
        p.set_cvar("opendream.shuttle_camera", 0)
        p.set_cvar("opendream.light_look", 0)
        p.set_cvar("opendream.engine_lighting", "false")
        p.command("rays 0")
        p.command("dyn 0")
        p.command("pose 0")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


LV_OUT = Path(__file__).resolve().parent.parent / "out" / "fovlevels"


def run_fovlevels(case, golden, odh, Probe, ProbeError):
    """MISC-60 item 1: scenes/fovlevels, two same levels, each with its own light plane (as /tg/'s plane offsets).
    Line of sight on: the frame on level 2 equals the frame on level 1 (before: the shading was drawn on the first
    light plane only, hidden on level 2, so level 2 had no shading)."""
    LV_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "fovlevels", 440, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        frames = {}
        for name, cmds in (("plain", ("rays 0", "level 1")), ("level1", ("rays 1",)), ("level2", ("level 2",))):
            for c in cmds:
                p.command(c)
            time.sleep(0.3)  # The verb's change reaches the client; the frame then settles
            img = settled(p)
            if img is None:
                fails.append(f"{case}: {name}: no frame")
                return fails
            Image.fromarray(img.astype(np.uint8)).save(LV_OUT / f"{name}.png")
            frames[name] = img
        shaded = float((np.abs(frames["level1"] - frames["plain"]).max(axis=2) > WU_DIFF).mean())
        differ = float((np.abs(frames["level2"] - frames["level1"]).max(axis=2) > WU_DIFF).mean())
        print(f"  {case}: shading changes {shaded:.1%} of level 1's frame; level 2 differs from level 1 in {differ:.1%}")
        if shaded < 0.02:
            fails.append(f"{case}: level 1: the shading changes only {shaded:.1%} of the frame (scene broken?)")
        if differ > 0.005:
            fails.append(f"{case}: level 2 differs from level 1 in {differ:.1%} of the frame (shading not on the "
                         f"level's own light plane)")
        p.command("level 1")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_zlight(case, golden, odh, Probe, ProbeError):
    """MISC-60 item 1: scenes/zholes -D LIGHT, engine light on both levels (each on its own plane, as tg's plane
    offsets), the viewer on the upper level beside the hole. The level below must have its light layer in every frame,
    also while the turf sprite lists are kept (before: only in frames that made the hole's list again, so on /tg/ the
    level below went dark or black through open space)."""
    p = Probe("odprobe", timeout=10)
    odh("scene", "zholes", 400, 400, "--od-only", "--wait", 0, "-D", "LIGHT", "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "true")
        settled(p)
        counts = []
        for _ in range(25):
            counts.append(p.send("status").get("light_layers"))
            time.sleep(0.04)
        short = sum(1 for c in counts if c != 2)
        print(f"  {case}: light layers per sample {counts}")
        if short:
            fails.append(f"{case}: {short} of {len(counts)} samples without the level below's light layer "
                         f"(layers {sorted(set(counts))}, want 2)")
        p.set_cvar("opendream.engine_lighting", "false")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


FE_OUT = Path(__file__).resolve().parent.parent / "out" / "fovfeather"
FE_SAVE = Path(r"E:/ToolData/AI-tools/opendream/enginelight/frames-1215/los_feather")
FE_DARK = 3          # of 255: a pixel counts as hidden
FE_MAX_STEP_SHARE = 0.65  # the steepest step with feathering, against the step with none


def grow(mask, r):
    """mask grown by r pixels (a square)"""
    out = mask.copy()
    for axis in (0, 1):
        acc = out.copy()
        for s in range(1, r + 1):
            acc |= np.roll(out, s, axis) | np.roll(out, -s, axis)
        out = acc
    return out


def steepest(img, x0, x1):
    """The steepest step between neighbour pixels in columns x0..x1 (99th percentile of the largest step of each
    column and row there)"""
    g = img.max(axis=2)[2:-2, x0:x1].astype(np.int16)
    dy = np.abs(np.diff(g, axis=0)).max(axis=0)
    dx = np.abs(np.diff(g, axis=1)).max(axis=1)
    return float(np.percentile(np.concatenate([dy, dx]), 99))


def run_fovfeather(case, golden, odh, Probe, ProbeError):
    """MISC-60 feathering: scenes/lightship, the host wall column with its gap (verb column), the viewer at 13,30
    beside it, a white plate under the light plane (verb lightonly), so the frame is the Line of sight shading alone.
    West of the column only the wedge past the gap is seen. With opendream.sight_feather (default) the steepest step
    between neighbour pixels there must be at most FE_MAX_STEP_SHARE of the step with no feathering (0); pixels hidden
    with no feathering and a tile or more from any seen pixel must stay as dark."""
    FE_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "lightship", 420, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.command("lamps 0 0 0")
        p.command("column 1")
        p.command("rays 1")
        p.command("lightonly 1")
        p.command("goto_xy 13 30")
        p.set_cvar("opendream.sight_hidden_on", "false")  # Hidden pixels black (SIGHT-25 dim off)
        default = None
        try:
            default = p.get_cvar("opendream.sight_feather")
        except ProbeError:
            pass
        frames = {}
        for name, value in (("sharp", "0"), ("full", "1"), ("feather", default)):
            if value is not None:
                try:
                    p.set_cvar("opendream.sight_feather", value)
                except ProbeError:
                    pass
            time.sleep(0.3)  # The cvar reaches the next frame; then it settles
            img = settled(p)
            if img is None:
                fails.append(f"{case}: {name}: no frame")
                return fails
            frames[name] = img
            Image.fromarray(img.astype(np.uint8)).save(FE_OUT / f"{name}.png")
        h, w = frames["sharp"].shape[:2]
        t = min(w, h) / VIEW
        # Host x up to 11.5 (west of the column at 12): the wedge and the dark round it
        x1 = int(w / 2 + (11.5 - 13 - 0.5) * t)
        a, b = steepest(frames["sharp"], 2, x1), steepest(frames["feather"], 2, x1)
        seen = frames["sharp"].max(axis=2) > FE_DARK
        far = ~grow(seen, int(round(t)))
        far[:, x1:] = False
        before_dark = int(frames["sharp"].max(axis=2)[far].max()) if far.any() else -1
        after_dark = int(frames["feather"].max(axis=2)[far].max()) if far.any() else -1
        print(f"  {case}: feather {default}: steepest step {a:.0f} -> {b:.0f} (of 255); hidden a tile past the edge: "
              f"{int(far.sum())} px, brightest {before_dark} -> {after_dark}")
        if not (b <= FE_MAX_STEP_SHARE * a):
            fails.append(f"{case}: steepest step {b:.0f} with feathering, {a:.0f} without (want at most "
                         f"{FE_MAX_STEP_SHARE:.0%})")
        if far.sum() < 1000 or after_dark > max(before_dark, FE_DARK):
            fails.append(f"{case}: hidden a tile past the edge: {int(far.sum())} px, brightest {after_dark} "
                         f"(before {before_dark})")
        # The menu's Feathering pick (opendream.light_feather_on) turns the sight feather off too
        p.set_cvar("opendream.light_feather_on", "false")
        time.sleep(0.3)
        off = settled(p)
        p.set_cvar("opendream.light_feather_on", "true")
        c = steepest(off, 2, x1) if off is not None else -1
        print(f"  {case}: Feathering pick off: steepest step {c:.0f}")
        if c < 0.9 * a:
            fails.append(f"{case}: Feathering pick off: steepest step {c:.0f}, want the sharp one ({a:.0f})")
        if os.environ.get("FOVFEATHER_SAVE"):
            FE_SAVE.mkdir(parents=True, exist_ok=True)
            tag = os.environ["FOVFEATHER_SAVE"]
            for name, img in frames.items():
                Image.fromarray(img.astype(np.uint8)).save(FE_SAVE / f"{tag}_{name}.png")
        # Cost (printed): map CPU ms and GPU ms a frame with feathering off and on while the view moves (every frame
        # drawn: the viewer walks one tile at a time). GPU from loopstats, unreliable on a busy PC.
        if default is not None:
            p.set_cvar("opendream.perf_display", "2")
            for name, value in (("off", "0"), ("on", default)):
                p.set_cvar("opendream.sight_feather", value)
                s0, l0 = p.send("mapsplit", "on"), p.send("loopstats")
                for d in (4, 8, 4, 8):
                    p.command(f"stepglide {d} 4")
                    time.sleep(0.35)  # A step of 8 ticks at glide 4 px
                s, l1 = p.send("mapsplit", "get"), p.send("loopstats")
                p.send("mapsplit", "off")
                n = max(1, s.get("frames_rendered", 0) - s0.get("frames_rendered", 0))
                inner = {"lightdraw", "bloom", "lightscan", "lightfield", "lightpixel"}
                total = sum(v for k, v in s.get("ms", {}).items() if k not in inner) / n
                gf = (l1.get("gpu_frames") or 0) - (l0.get("gpu_frames") or 0)
                gpu = ((l1.get("gpu_ms") or 0) - (l0.get("gpu_ms") or 0)) / max(1, gf)
                print(f"  {case}: cost feather {name}: {n} frames, map CPU {total:.3f} ms, GPU {gpu:.2f} ms a frame ({gf} timed)")
            p.set_cvar("opendream.perf_display", "0")
        p.command("lightonly 0")
        p.set_cvar("opendream.sight_hidden_on", "true")
        p.command("column 0")
        p.command("rays 0")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


SL_OUT = Path(__file__).resolve().parent.parent / "out" / "sightlean"


def tile_means(img, rows, t):
    """Per tile of probe "tiles" rows (eye '@'): (dx, dy, char, mean brightness of the tile's middle) on the frame"""
    h, w = img.shape[:2]
    g = img.max(axis=2)
    er = next(i for i, r in enumerate(rows) if "@" in r)
    ec = rows[er].index("@")
    out = []
    for r, row in enumerate(rows):
        for c, ch in enumerate(row):
            dx, dy = c - ec, er - r
            x, y = w / 2 + dx * t, h / 2 - dy * t
            if x - t / 4 < 2 or y - t / 4 < 2 or x + t / 4 > w - 2 or y + t / 4 > h - 2:
                continue
            out.append((dx, dy, ch, float(g[int(y - t / 4):int(y + t / 4), int(x - t / 4):int(x + t / 4)].mean())))
    return out


def run_sightlean(case, golden, odh, Probe, ProbeError):
    """SIGHT-25 fault 1: scenes/sightwalls (/tg/ NebulaStation's engine corridor), the viewer at 13,13 with a wall
    west of it, beside the mouth of a passage. A white plate under the light plane, no light: the frame is the Line of
    sight shading alone. Floor tiles BYOND's rule shows (rays 0 tile rows) within 2 tiles of the viewer must be lit
    (before: the shading hid the tiles past the corner of the wall beside the viewer); clear tiles BYOND hides must stay
    dark."""
    SL_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "sightwalls", 600, 600, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "false")
        p.set_cvar("opendream.sight_feather", "0")
        # Visibility checks: hidden tiles black, not the dim map (SIGHT-25)
        p.set_cvar("opendream.sight_hidden_on", "false")
        p.command("lamps_on 0")
        p.command("lightonly 1")
        for spot in ((13, 13), (13, 12), (13, 11), (16, 12)):
            p.command(f"goto_xy {spot[0]} {spot[1]}")
            p.command("rays 0")
            time.sleep(0.3)  # The verb's change reaches the client; then the tiles settle
            settled(p)
            byond = p.tiles()["rows"]
            p.command("rays 1")
            time.sleep(0.3)
            img = settled(p)
            if img is None:
                fails.append(f"{case}: {spot}: no frame")
                continue
            Image.fromarray(img.astype(np.uint8)).save(SL_OUT / f"rays_{spot[0]}_{spot[1]}.png")
            t = img.shape[0] / 15
            tiles = tile_means(img, byond, t)
            near_dark = [(dx, dy) for dx, dy, ch, m in tiles if ch == "." and max(abs(dx), abs(dy)) <= 2 and m < 128]
            hidden_lit = [(dx, dy) for dx, dy, ch, m in tiles if ch == " " and m > 20]
            print(f"  {case}: eye {spot}: BYOND-seen floor within 2 tiles dark: {near_dark}; BYOND-hidden floor lit: "
                  f"{hidden_lit}")
            if near_dark:
                fails.append(f"{case}: eye {spot}: {len(near_dark)} floor tiles BYOND shows near the viewer are dark "
                             f"{near_dark}")
            if hidden_lit:
                fails.append(f"{case}: eye {spot}: {len(hidden_lit)} floor tiles BYOND hides are lit {hidden_lit}")
        p.command("lightonly 0")
        p.set_cvar("opendream.sight_feather", "1")
        p.set_cvar("opendream.sight_hidden_on", "true")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


SD_OUT = Path(__file__).resolve().parent.parent / "out" / "sightdim"


def run_sightdim(case, golden, odh, Probe, ProbeError):
    """SIGHT-25 hidden map dim: scenes/sightwalls, the viewer at 13,12, no light (the light plane carries only the
    shading), no feather. Hidden floor tiles at least 2 tiles from any seen tile: black with opendream.sight_hidden_on
    off and with sight_hidden_show 0; with the default (0.15) about 15 % of a seen floor tile. A green mob on such a
    tile is never drawn."""
    SD_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "sightwalls", 600, 600, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "false")
        p.set_cvar("opendream.sight_feather", "0")
        p.command("lamps_on 0")
        p.command("lightonly 0")
        p.command("rays 1")
        p.command("goto_xy 13 12")
        time.sleep(0.3)  # The verbs' changes reach the client; then the frame settles
        settled(p)
        rows = p.tiles()["rows"]
        er = next(i for i, r in enumerate(rows) if "@" in r)
        ec = rows[er].index("@")
        seen = {(c - ec, er - r) for r, row in enumerate(rows) for c, ch in enumerate(row) if ch not in " %?_"}
        far = [(c - ec, er - r) for r, row in enumerate(rows) for c, ch in enumerate(row)
               if ch == " " and all(max(abs(c - ec - sx), abs(er - r - sy)) >= 2 for sx, sy in seen)]
        far = [d for d in far if max(abs(d[0]), abs(d[1])) <= 6]
        if not far:
            fails.append(f"{case}: no hidden floor tile 2 tiles from what is seen")
            return fails
        mark = far[0]
        p.command(f"marker {13 + mark[0]} {12 + mark[1]}")
        frames = {}
        for name, on, show in (("off", "false", None), ("zero", "true", "0"), ("dim", "true", "0.15")):
            try:  # Not there before SIGHT-25's dim (the failing-first run)
                p.set_cvar("opendream.sight_hidden_on", on)
                if show is not None:
                    p.set_cvar("opendream.sight_hidden_show", show)
            except ProbeError:
                pass
            time.sleep(0.3)
            img = settled(p)
            if img is None:
                fails.append(f"{case}: {name}: no frame")
                return fails
            Image.fromarray(img.astype(np.uint8)).save(SD_OUT / f"{name}.png")
            frames[name] = img
        t = frames["dim"].shape[0] / 15

        def tile(img, d):
            h, w = img.shape[:2]
            x, y = w / 2 + d[0] * t, h / 2 - d[1] * t
            return img[int(y - t / 4):int(y + t / 4), int(x - t / 4):int(x + t / 4)].astype(float)

        floor = float(np.mean([tile(frames["dim"], (0, 0)).max(axis=2).mean()]))
        for name, img in frames.items():
            means = [tile(img, d).max(axis=2).mean() for d in far]
            green = float((tile(img, mark)[:, :, 1] - tile(img, mark)[:, :, 0]).max())
            print(f"  {case}: {name}: {len(far)} far hidden floor tiles, mean {np.mean(means):.1f} (seen floor {floor:.0f}); "
                  f"marker tile green over red {green:.0f}")
            if green > 10:
                fails.append(f"{case}: {name}: the mob on a hidden tile is drawn (green {green:.0f})")
            if name in ("off", "zero") and max(means) > 3:
                fails.append(f"{case}: {name}: hidden floor not black ({max(means):.1f})")
            if name == "dim" and not (0.08 * floor < np.mean(means) < 0.25 * floor):
                fails.append(f"{case}: dim: hidden floor {np.mean(means):.1f}, want about 15 % of {floor:.0f}")
        p.set_cvar("opendream.sight_feather", "1")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


SS_OUT = Path(__file__).resolve().parent.parent / "out" / "shipsmooth"
SS_STEP = 100     # of 255: a hard step across a tile edge
SS_RUN = 0.8      # share of the edge's length with that step: the edge is a whole-tile cut


def tile_kinds(img, t, r):
    """dx, dy -> "wall" (brown) or "floor" (grey) of each tile within r of the eye on a frame with every tile drawn"""
    h, w = img.shape[:2]
    kinds = {}
    for dx in range(-r, r + 1):
        for dy in range(-r, r + 1):
            x, y = w / 2 + dx * t, h / 2 - dy * t
            c = img[int(y - t / 4):int(y + t / 4), int(x - t / 4):int(x + t / 4)].reshape(-1, 3).mean(axis=0)
            kinds[(dx, dy)] = "wall" if c[0] - c[2] > 25 else "floor"
    return kinds


def whole_tile_cuts(img, t, kinds, r):
    """Edges between two floor tiles within r of the eye where the shading steps hard along most of the edge"""
    h, w = img.shape[:2]
    g = img.max(axis=2).astype(float)
    cuts = []
    for (dx, dy), kind in kinds.items():
        for ex, ey in ((1, 0), (0, 1)):
            other = (dx + ex, dy + ey)
            if kind != "floor" or kinds.get(other) != "floor" or max(abs(other[0]), abs(other[1])) > r:
                continue
            cx, cy = w / 2 + (dx + ex / 2) * t, h / 2 - (dy + ey / 2) * t
            n = int(t * 0.8)
            steps = []
            for k in range(-n // 2, n // 2):
                if ex:
                    x, y = int(cx), int(cy + k)
                    if 2 <= x < w - 2 and 0 <= y < h:
                        steps.append(abs(g[y, x + 2] - g[y, x - 2]))
                else:
                    x, y = int(cx + k), int(cy)
                    if 0 <= x < w and 2 <= y < h - 2:
                        steps.append(abs(g[y - 2, x] - g[y + 2, x]))
            if steps and np.mean(np.array(steps) > SS_STEP) >= SS_RUN:
                cuts.append(((dx, dy), other))
    return cuts


def run_shipsmooth(case, golden, odh, Probe, ProbeError):
    """Line of sight on and by ships is not blocky: scenes/lightship, the ship held at a dock and flying, at 0 and
    33 degrees, the viewer on the host by the hole (eye 0) and on board inside it (eye 1). No light, no feather,
    hidden map black: the frame under the white plate is the shading alone. Tiles told apart on a frame with x-ray.
    Fails on any edge between two floor tiles within 3 of the eye that the shading cuts as a whole-tile step."""
    SS_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "lightship", 420, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "false")
        p.set_cvar("opendream.sight_feather", "0")
        p.set_cvar("opendream.sight_hidden_on", "false")
        p.command("lamps 0 0 0")
        p.command("rays 1")
        p.command("held 1")
        for pose, eye, dock in ((0, 0, 0), (0, 1, 0), (0, 0, 1), (0, 1, 1), (33, 0, 0), (33, 1, 0)):
            label = f"pose {pose} eye {eye}" + (" held" if dock else " flying")
            p.command(f"pose {pose}")
            p.command(f"eye {eye}")
            if dock:
                p.command("docked 1")
            p.command("xray 1")
            p.command("lightonly 0")
            time.sleep(0.8)
            drawn = settled(p)
            p.command("xray 0")
            p.command("lightonly 1")
            time.sleep(0.8)
            shade = settled(p)
            if dock:
                p.command("docked 0")
            if drawn is None or shade is None:
                fails.append(f"{case}: {label}: no frame")
                continue
            name = label.replace(" ", "_")
            Image.fromarray(shade.astype(np.uint8)).save(SS_OUT / f"{name}.png")
            t = min(shade.shape[:2]) / VIEW
            kinds = tile_kinds(drawn, t, 4)
            cuts = whole_tile_cuts(shade, t, kinds, 3)
            print(f"  {case}: {label}: {len(cuts)} whole-tile cuts {cuts}")
            if cuts:
                fails.append(f"{case}: {label}: {len(cuts)} edges between floor tiles cut whole {cuts}")
        p.set_cvar("opendream.sight_feather", "1")
        p.set_cvar("opendream.sight_hidden_on", "true")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


WG_OUT = Path(__file__).resolve().parent.parent / "out" / "windowgap"
WG_SPREAD = 40    # of 255: the most a gap tile's light may vary inside it (5th to 95th percentile)


def run_windowgap(case, golden, odh, Probe, ProbeError):
    """1-tile windows and doors in a wall (scenes/sightwalls: window 8,9, glass doors 8,13 and 8,15): in the Cast
    shadows look the gap tile is lit flat, as the wall faces beside it (no corner shadow cutting it in two). The light
    alone (white plate), Line of sight off and on, the viewer at 8,11 and 7,11. Frames in out/windowgap."""
    WG_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "sightwalls", 600, 600, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_look", "1")
        p.command("lamps_on 1")
        p.command("lightonly 1")
        for rays in (0, 1):
            p.command(f"rays {rays}")
            for ex, ey in ((8, 11), (7, 11)):
                p.command(f"goto_xy {ex} {ey}")
                time.sleep(0.5)
                img = settled(p)
                if img is None:
                    fails.append(f"{case}: rays {rays} eye {ex},{ey}: no frame")
                    continue
                Image.fromarray(img.astype(np.uint8)).save(WG_OUT / f"r{rays}_{ex}_{ey}.png")
                h, w = img.shape[:2]
                t = h / 15
                g = img.max(axis=2).astype(float)
                # With Line of sight the far door is in part hidden (its shading, not its light)
                gaps = ((8, 9), (8, 13), (8, 15)) if rays == 0 else ((8, 9), (8, 13))
                for gx, gy in gaps:
                    dx, dy = gx - ex, gy - ey
                    x, y = w / 2 + dx * t, h / 2 - dy * t
                    part = g[int(y - 0.3 * t):int(y + 0.3 * t), int(x - 0.3 * t):int(x + 0.3 * t)]
                    lo, hi = np.percentile(part, 5), np.percentile(part, 95)
                    print(f"  {case}: rays {rays} eye {ex},{ey}: gap {gx},{gy} light {lo:.0f}..{hi:.0f}")
                    if hi - lo > WG_SPREAD:
                        fails.append(f"{case}: rays {rays} eye {ex},{ey}: gap {gx},{gy} light varies {lo:.0f}..{hi:.0f}")
        p.command("lightonly 0")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


SX_OUT = Path(__file__).resolve().parent.parent / "out" / "sightxray"
SEE_MOBS, SEE_OBJS, SEE_TURFS = 4, 8, 16


def run_sightxray(case, golden, odh, Probe, ProbeError):
    """Ghosts and x-ray: scenes/sightwalls, the viewer at 13,12, no light, no feather, hidden map black. With SEE_TURFS
    in the mob's sight (ghosts, x-ray, mesons) there is no Line of sight shading: hidden floor as bright as seen floor.
    With SEE_MOBS alone (thermals) or no flags the shading stays: hidden floor black."""
    SX_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "sightwalls", 600, 600, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "false")
        p.set_cvar("opendream.sight_feather", "0")
        p.set_cvar("opendream.sight_hidden_on", "false")
        p.command("lamps_on 0")
        p.command("lightonly 0")
        p.command("rays 1")
        p.command("goto_xy 13 12")
        time.sleep(0.3)  # The verbs' changes reach the client; then the frame settles
        settled(p)
        rows = p.tiles()["rows"]
        er = next(i for i, r in enumerate(rows) if "@" in r)
        ec = rows[er].index("@")
        hidden = [(c - ec, er - r) for r, row in enumerate(rows) for c, ch in enumerate(row)
                  if ch == " " and max(abs(c - ec), abs(er - r)) <= 6]
        seen = [(c - ec, er - r) for r, row in enumerate(rows) for c, ch in enumerate(row)
                if ch == "." and max(abs(c - ec), abs(er - r)) <= 6]
        if len(hidden) < 5:
            fails.append(f"{case}: only {len(hidden)} hidden floor tiles at sight 0")
            return fails
        for name, flags, want_bright in (("none", 0, False), ("thermal", SEE_MOBS, False), ("meson", SEE_TURFS, True),
                                         ("xray", SEE_TURFS | SEE_MOBS | SEE_OBJS, True)):
            p.command(f"sightflags {flags}")
            time.sleep(0.3)
            img = settled(p)
            if img is None:
                fails.append(f"{case}: {name}: no frame")
                continue
            Image.fromarray(img.astype(np.uint8)).save(SX_OUT / f"{name}.png")
            t = img.shape[0] / 15
            h, w = img.shape[:2]

            def tile(d):
                x, y = w / 2 + d[0] * t, h / 2 - d[1] * t
                return float(img[int(y - t / 4):int(y + t / 4), int(x - t / 4):int(x + t / 4)].max(axis=2).mean())

            floor = float(np.mean([tile(d) for d in seen]))
            dark = float(np.mean([tile(d) for d in hidden]))
            drawn = p.send("status").get("fov_drawn")
            print(f"  {case}: {name} (sight {flags}): hidden floor {dark:.1f}, seen floor {floor:.1f}, shading {drawn}")
            if want_bright and (dark < 0.8 * floor or drawn):
                fails.append(f"{case}: {name}: hidden floor {dark:.1f} of {floor:.1f}, shading drawn {drawn}")
            if not want_bright and (dark > 3 or not drawn):
                fails.append(f"{case}: {name}: hidden floor {dark:.1f} (want black), shading drawn {drawn}")
        p.command("sightflags 0")
        p.set_cvar("opendream.sight_feather", "1")
        p.set_cvar("opendream.sight_hidden_on", "true")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
