"""Sounds a game sends at join (scenes/soundpreload)."""
import time

AMBIENCE = {"amb1.wav", "amb2.wav", "amb3.wav"}


def run_soundpreload(case, golden, odh, Probe, ProbeError, scene_dir):
    """scenes/soundpreload sends three ambience files with load_resource() and the lobby music with sound() at join, like
    RW does. Only the music should play, and the ambience files should be loaded. On BYOND, SoundQuery() is empty after
    load_resource()."""
    p = Probe("odprobe")
    fails = []
    sizes = {f.name: f.stat().st_size for f in (scene_dir / case / "ambience").iterdir()}
    try:
        odh("scene", case, 320, 320, "--od-only", "--wait", 0, "--cvar", p.cvar)
        p.wait_ready()

        def plays():
            return [s for s in p.send("sounds")["sounds"] if s["kind"] == "play"]

        def named(rows, *names):
            return [s for s in rows if s["file"].replace("\\", "/").split("/")[-1] in names]

        def wait(test, seconds):
            end = time.time() + seconds
            while not test() and time.time() < end:
                time.sleep(0.1)

        def loaded():
            return {name for name, size in sizes.items()
                    if any(r[2] == "ResourceSound" and r[3] == size for r in p.send("fetches", 0)["rows"])}

        wait(lambda: named(plays(), "lobby.wav") and loaded() == AMBIENCE, 5)
        rows = plays()
        heard = sorted(s["file"] for s in named(rows, *AMBIENCE))
        if heard:
            fails.append(f"{case}: load_resource() played {len(heard)} sounds at join: {heard}")
        if len(named(rows, "lobby.wav")) != 1:
            fails.append(f"{case}: the lobby music played {len(named(rows, 'lobby.wav'))} times (want 1)")
        if loaded() != AMBIENCE:
            fails.append(f"{case}: the client loaded {sorted(loaded())} (want {sorted(AMBIENCE)})")

        before = len(named(rows, "amb1.wav"))
        p.command("ambience")
        wait(lambda: len(named(plays(), "amb1.wav")) > before, 3)
        if len(named(plays(), "amb1.wav")) != before + 1:
            fails.append(f"{case}: a loaded file sent as a sound did not play")
        print(f"  {case}: {len(heard)} ambience sounds at join, {len(loaded())} files loaded")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
