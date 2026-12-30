"""autoscreenshot: `.screenshot auto` (scenes/bugreport) saves the map as a PNG without a dialog and tells the player where
it is. Two in the same second must make two files. A folder that can't be created must show an error."""
import shutil, time


def run_autoscreenshot(case, golden, odh, Probe, log, slot_name):
    from PIL import Image
    from probe import USER_DATA
    p = Probe("odprobe")
    folder = USER_DATA / slot_name("odscreenshots")
    shutil.rmtree(folder, ignore_errors=True)
    odh("scene", "bugreport", 640, 480, "--od-only", "--wait", 0)
    fails = []

    def wait_for(get, what, timeout=5):
        end = time.time() + timeout
        while time.time() < end:
            if got := get():
                return got
            time.sleep(0.05)
        fails.append(f"{case}: {what}")
        return None

    def messages():
        return [x.split("Screenshot saved to ", 1)[1].strip()
                for x in log.read_text("utf-8", "replace").splitlines() if "Screenshot saved to " in x]

    try:
        p.wait_ready()
        p.set_cvar("opendream.screenshot_dir", folder.name)
        p.command(".screenshot auto")
        p.command(".screenshot auto")
        saved = wait_for(lambda: len(messages()) == 2 and messages(), "no message with the path")
        files = sorted(str(f) for f in folder.glob("*.png"))
        print(f"  {case}: {saved}")
        if saved:
            if sorted(str(USER_DATA / x) for x in saved) != files:
                fails.append(f"{case}: files {files}, messages {saved}")
            for f in files:
                with Image.open(f) as im:
                    colours = len(im.convert("RGB").getcolors(1 << 20) or [])
                    if im.format != "PNG" or im.width < 100 or im.height < 100 or colours < 2:
                        fails.append(f"{case}: {im.format} {im.size} with {colours} colours")
                if not f.startswith(str(folder)) or "Bug Report Scene_ caf\u00e9 & #1 20" not in f:
                    fails.append(f"{case}: name {f}")

        (folder / "file").write_bytes(b"")
        p.set_cvar("opendream.screenshot_dir", f"{folder.name}/file")
        p.command(".screenshot auto")
        wait_for(lambda: "The screenshot couldn't be saved." in log.read_text("utf-8", "replace"), "no message for a failed save")
    finally:
        shutil.rmtree(folder, ignore_errors=True)
        odh("stop")
    return fails
