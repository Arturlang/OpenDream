"""Client case of the performance display (MISC-51; cvar opendream.perf_display, menu opendream_perf, Ctrl+Shift+F10).

perfdisplay: scenes/perfdisplay (a still map: white tiles left, dark right). The client runs with its own config file
    (ROBUST_CONFIG_FILE). Off: no box (probe), the frame is the baseline. Small (menu pick): a box in the map's top
    left corner, dark over the white tiles, with bright text; every pixel outside it as the baseline; FPS near the
    frames the probe counts. Full (Ctrl+Shift+F10): a larger box with the frame time graph, CPU / GPU / memory /
    network / scene numbers that make sense; frames with no text update allocate nothing. A click under the box
    reaches the map (Click on tile 1,9). After a client restart the level is still full; off draws nothing again.
Pictures: out/perfdisplay/{off,small,full,restart_off}.png.
"""
import os, shutil, time
from pathlib import Path

import numpy as np
from PIL import Image

OUT = Path(__file__).resolve().parent.parent / "out" / "perfdisplay"
SCENES = Path(__file__).resolve().parent.parent / "scenes"
VIEW = 288  # 9 tiles of 32 px


def run_perfdisplay(case, golden, odh, Probe, ProbeError):
    from probe import USER_DATA, slot_name
    p = Probe("odprobe")
    events = SCENES / case / "events_od.txt"
    config = USER_DATA / f"client_config_{slot_name('perfdisplay')}.toml"
    config.unlink(missing_ok=True)
    OUT.mkdir(parents=True, exist_ok=True)
    old_env = os.environ.get("ROBUST_CONFIG_FILE")
    os.environ["ROBUST_CONFIG_FILE"] = config.name
    fails = []

    def wait_for(get, what, timeout=5.0):
        end = time.time() + timeout
        while time.time() < end:
            got = get()
            if got:
                return got
            time.sleep(0.05)
        fails.append(f"{case}: {what}")
        return None

    def start():
        odh("stop", "scene")
        events.unlink(missing_ok=True)
        odh("scene", case, 480, 480, "--od-only", "--wait", 0)
        p.wait_ready()
        wait_for(lambda: events.exists() and "login" in events.read_text("utf-8", "replace"), "no login")

    def dump(name):
        folder = p.dir / "framedump"
        shutil.rmtree(folder, ignore_errors=True)
        p.framedump(3, 3)
        files = sorted(folder.glob("*.png"))
        if not files:
            fails.append(f"{case}: {name}: no frame dumped")
            return None
        shutil.copy(files[-1], OUT / f"{name}.png")
        return np.asarray(Image.open(files[-1]).convert("RGB"), dtype=np.int16)

    def perf(*args):
        return p.send("perf", *args)

    def level_shown(level, frames=8):
        """The display at this level, with an update made after some frames"""
        def ready(r):
            if level == 0:
                return r["level"] == 0
            return r["level"] == level and r["frames_counted"] >= frames and r["updates"] >= 2 and r["box"]
        return wait_for(lambda: (lambda r: r if ready(r) else None)(perf()), f"level {level} not shown", 6)

    def box_of(info):
        x, y, w, h = (int(v) for v in info["box"].split(","))
        return x, y, w, h

    def check_box(name, img, base, info, min_w, min_h):
        if img is None or base is None or not info or not info.get("box"):
            return
        x, y, w, h = box_of(info)
        if w < min_w or h < min_h or x < 0 or y < 0 or x > 40 or y > 40:
            fails.append(f"{case}: {name}: box {info['box']}, want at the top left, at least {min_w}x{min_h}")
        inside = np.zeros(img.shape[:2], bool)
        inside[max(0, y - 1):y + h + 1, max(0, x - 1):x + w + 1] = True
        diff = np.abs(img - base).sum(axis=2) > 0
        outside = int((diff & ~inside).sum())
        if outside:
            ys, xs = np.nonzero(diff & ~inside)
            fails.append(f"{case}: {name}: {outside} pixels changed outside the box (first at {xs[0]},{ys[0]})")
        # Over the white tiles only (map x below 150 px)
        right = min(x + w, int(150 * img.shape[1] / VIEW))
        region, under = img[y:y + h, x:right].mean(axis=2), base[y:y + h, x:right].mean(axis=2)
        dark = float((region < 150).mean())
        bright_text = int((region > 200).sum())
        print(f"  {case}: {name}: box {info['box']}, under it {under.mean():.0f} -> {region.mean():.0f} mean, "
              f"dark {dark:.2f}, text pixels {bright_text}")
        if under.mean() < 200 or dark < 0.5 or bright_text < 40:
            fails.append(f"{case}: {name}: box over white tiles not dark with bright text: mean {under.mean():.0f} -> "
                         f"{region.mean():.0f}, dark {dark:.2f}, text pixels {bright_text}")

    def fps_check(name, info):
        """The display's FPS against the frames the probe counts in the same second"""
        s0, t0 = p.send("status")["frames"], time.time()
        time.sleep(1.0)  # frames over one second: no condition gives a rate
        rate = (p.send("status")["frames"] - s0) / (time.time() - t0)
        info = perf()
        if not (rate / 1.6 <= info["fps"] <= rate * 1.6) or not (0 < info["frame_ms"] < 200):
            fails.append(f"{case}: {name}: display FPS {info['fps']} frame {info['frame_ms']} ms, probe counts {rate:.1f}/s")
        print(f"  {case}: {name}: display {info['fps']} FPS, 1% low {info['fps_1pct_low']}, probe {rate:.1f}/s")
        return info

    try:
        start()
        info = perf()
        if info["level"] != 0 or info["box"]:
            fails.append(f"{case}: off at start: {info}")
        base = dump("off")

        # Small, as a menu pick
        p.send("menupress", "opendream_perf_small")
        small = level_shown(1)
        if small:
            if "FPS" not in small["text"] or "\n" in small["text"]:
                fails.append(f"{case}: small text {small['text']!r}, want one line with FPS")
            check_box("small", dump("small"), base, small, 60, 12)
            perf("resetcost")
            cost = fps_check("small", small)
            print(f"  {case}: small: own cost {cost['self_us_per_frame']} us/frame, {cost['self_bytes_draw_frames']} bytes "
                  f"in {cost['self_frames_draw']} draw frames")
            if cost["self_bytes_draw_frames"] != 0:
                fails.append(f"{case}: small: frames with no update allocated {cost['self_bytes_draw_frames']} bytes")

        # Full, by the key
        reply = p.send("keycombo", "F10", "ctrl", "shift")
        if not reply.get("handled"):
            fails.append(f"{case}: Ctrl+Shift+F10 not handled")
        full = level_shown(2)
        if full:
            for want in ("CPU ms/frame", "GPU", "mem heap", "net ping", "scene in view"):
                if want not in full["text"]:
                    fails.append(f"{case}: full text has no {want!r}: {full['text']!r}")
            full = fps_check("full", full)
            cpu = full["cpu_ms"]
            sane = [cpu["map"] > 0, cpu["ui"] >= 0, full["heap_mb"] > 1, full["process_mb"] > full["heap_mb"],
                    full["in_view"] > 0, full["textures"] > 0, full["gl_draws"] > 0,
                    0 < full["busy_pct"] <= 100, full["server_tick_rate"] == 20, full["cap"] == 60,
                    full["states_per_s"] > 0 or full["in_kb_per_s"] >= 0]
            if not all(sane):
                fails.append(f"{case}: full numbers not sane ({sane}): {full}")
            # No allocation in frames with no text update
            perf("resetcost")
            p.framewatch(30)
            cost = perf()
            print(f"  {case}: own cost {cost['self_us_per_frame']} us/frame, {cost['self_bytes_draw_frames']} bytes in "
                  f"{cost['self_frames_draw']} draw frames, {cost['self_bytes_per_update']} bytes/update; gpu {cost['gpu_ms']} ms")
            if cost["self_frames_draw"] < 10 or cost["self_bytes_draw_frames"] != 0:
                fails.append(f"{case}: frames with no update allocated {cost['self_bytes_draw_frames']} bytes "
                             f"in {cost['self_frames_draw']} frames")
            check_box("full", dump("full"), base, full, 200, 150)

            # A click under the box reaches the map: tile 1,9 is under the top left corner
            x, y, w, h = box_of(full)
            img_w = base.shape[1] if base is not None else 480
            scale = img_w / VIEW
            if not (x < 16 * scale < x + w and y < 16 * scale < y + h):
                fails.append(f"{case}: tile 1,9's centre ({16 * scale:.0f},{16 * scale:.0f}) not under the box {full['box']}")
            p.mouse(16, 16)
            wait_for(lambda: events.exists() and "Click 1,9 mainwindow.map" in events.read_text("utf-8", "replace"),
                     f"a click under the box did not reach the map: {events.read_text('utf-8', 'replace') if events.exists() else ''}")

        # The level is kept after a restart; off draws nothing
        start()
        kept = level_shown(2, frames=2)
        if not kept:
            fails.append(f"{case}: after a restart: {perf()}")
        if not config.exists() or "perf_display = 2" not in config.read_text("utf-8"):
            fails.append(f"{case}: the test config file does not have perf_display = 2")
        p.send("menupress", "opendream_perf_off")
        off = level_shown(0, frames=0)
        img = dump("restart_off")
        if off and off["box"]:
            fails.append(f"{case}: off: box {off['box']}")
        if img is not None and base is not None and img.shape == base.shape:
            changed = int((np.abs(img - base).sum(axis=2) > 0).sum())
            if changed:
                fails.append(f"{case}: off after the restart: {changed} pixels differ from the first frame with it off")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        if old_env is None:
            os.environ.pop("ROBUST_CONFIG_FILE", None)
        else:
            os.environ["ROBUST_CONFIG_FILE"] = old_env
        odh("stop", "scene")  # the next case gets a client with the user's config again
        config.unlink(missing_ok=True)
    return fails


def run_vsyncswap(case, golden, odh, Probe, ProbeError):
    """PERF-17: with vsync on (Windows, windowed) the swap waits on DwmFlush with the driver's swap interval at 0.
    The engine set the interval to 0 and back to 1 round each swap: two driver calls of about 0.45 ms each on
    NVIDIA, about 0.9 ms of main thread a frame. Now set only when it changes. scenes/perfdisplay, vsync on, cap
    100: interval changes over about 100 frames (probe framering), want 1 or less (before: 2 a frame)."""
    p = Probe("odprobe")
    fails = []
    odh("scene", "perfdisplay", 480, 480, "--od-only", "--wait", 0)
    p.wait_ready()
    try:
        p.set_cvar("display.vsync", "true")
        p.send("framering", "cap", 100)
        time.sleep(0.5)
        a = p.send("framering")
        end = time.time() + 5
        b = a
        while time.time() < end and b["frames"] - a["frames"] < 100:
            time.sleep(0.1)
            b = p.send("framering")
        frames, sets = b["frames"] - a["frames"], b["interval_sets"] - a["interval_sets"]
        print(f"  {case}: {frames} frames, {sets} swap interval changes")
        if frames < 50:
            fails.append(f"{case}: {frames} frames drawn in 5 s with vsync on, want 50 or more")
        if sets > 1:
            fails.append(f"{case}: {sets} swap interval changes in {frames} frames, want 1 or less")
    finally:
        p.set_cvar("display.vsync", "false")
    return fails
