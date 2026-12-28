"""The background download of the server's files (scenes/rscfill)."""
import hashlib
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

FOLDER = "RscCacheRscfill"


def run_rscfill(case, golden, odh, Probe, ProbeError, scene_state, scene_cvars):
    """scenes/rscfill: 150 icon files of 3 KB, 12 of 560 KB and a sound that nothing in view uses, with an empty cache,
    50 ms lag and the preload at 768 KB/s. All of them must download without being used. A file that's needed must skip
    the queue. After that the client must not request anything from the server, even after a second join. An icon made at
    runtime must be downloaded in the background too."""
    scene = Path(__file__).resolve().parent.parent / "scenes" / "rscfill"
    subprocess.run([sys.executable, "-I", str(scene / "mkfiles.py")], check=True, capture_output=True)
    cache = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / "OpenDream" / FOLDER
    shutil.rmtree(cache, ignore_errors=True)
    p = Probe("odprobe", timeout=20)
    fails = []
    stats = Path(__file__).resolve().parent.parent / "out" / f"rscfill_send_stats_{int(time.time())}.txt"

    def preload():
        return p.send("status").get("preload") or {}

    def wait(what, get, seconds):
        t0 = time.time()
        while time.time() - t0 < seconds:
            got = get()
            if got:
                return time.time() - t0
            time.sleep(0.02)
        fails.append(f"{case}: {what} not after {seconds} s; preload {preload()}")
        return None

    def drawn(name):
        return lambda: any(s.get("name") == name and s.get("w") for s in p.screen()["sprites"])

    def downloads():
        return [r for r in p.send("fetches", 0)["rows"] if r[5] or r[6]]

    def missing():
        files = [f for f in scene.iterdir() if f.suffix in (".dmi", ".wav")]
        return [f.name for f in files
                if not (cache / hashlib.blake2b(f.read_bytes(), digest_size=32).hexdigest().upper()).exists()]

    def files_sent():
        # Written every second
        time.sleep(1.5)
        return next((int(line.split("\t")[1]) for line in stats.read_text("utf-8").splitlines()
                     if line.startswith("MsgResource\t")), 0)

    # Use a separate client with an empty cache folder
    scene_cvars.extend(["--cvar", f"opendream.rsc_cache={FOLDER}"])
    try:
        odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar, "--server-cvar", "net.fakelagmin=0.05",
            "--server-cvar", "opendream.preload_rate=768", "--server-cvar", f"net.send_stats={stats}")
        p.wait_ready()
        p.command("show-big 11")
        took = wait("the big icon asked for in the middle is", drawn("big11"), 6)
        info = preload()
        if took is not None:
            print(f"  {case}: file needed in the middle drawn after {took:.2f} s, {info.get('files_left')} files left then")
            if not info.get("files_left"):
                fails.append(f"{case}: the preload was done before the file needed in the middle came: no check of the order")
        took = wait("the whole download is", lambda: preload().get("files_left") == 0, 20)
        info = preload()
        print(f"  {case}: {info}")
        if missing():
            fails.append(f"{case}: {len(missing())} files are not in the cache: {missing()[:5]}")
        asked = {r[1] for r in downloads()}
        if len(asked) > 1:
            fails.append(f"{case}: {len(asked)} files were asked for, want only the one shown")
        # Disk writes must not happen during a frame, they take 1-10 ms per file
        if info.get("main_ms", 0) > 40:
            fails.append(f"{case}: the download took {info['main_ms']} ms of the main thread")

        before = info.get("files_done", 0)
        p.command("make-hidden")
        wait("the icon made while the game runs is", lambda: preload().get("files_done", 0) > before and
             preload().get("files_left") == 0, 5)

        sent = files_sent()
        if sent < 100:
            fails.append(f"{case}: only {sent} files in the server's send counts")
        p.send("disconnect")
        end = time.time() + 15
        while True:
            try:
                p.send("connect", scene_state().get("scene_od_port"))
                break
            except ProbeError:
                if time.time() > end:
                    raise
                time.sleep(0.1)
        p.wait_ready()
        p.command("show-small 70")
        wait("the small icon after the second join is", drawn("small70"), 5)
        p.command("play-beep")
        wait("the sound after the second join is", lambda: any(r[2] == "ResourceSound" for r in p.send("fetches", 0)["rows"]), 5)
        sent = files_sent() - sent
        info = preload()
        rows = p.send("fetches", 0)["rows"]
        print(f"  {case}: second join {info}; loads that waited {rows}, {sent} files sent")
        if sent:
            fails.append(f"{case}: the server sent {sent} files after the second join")
        if info.get("files_done") or info.get("files_left"):
            fails.append(f"{case}: the second join downloaded files again: {info}")
        if downloads():
            fails.append(f"{case}: files asked of the server after the second join: {downloads()}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        del scene_cvars[-2:]
        odh("stop", "scene")
        shutil.rmtree(cache, ignore_errors=True)
        stats.unlink(missing_ok=True)
    return fails


def run_rscslow(case, golden, odh, Probe, ProbeError, scene_state, scene_cvars):
    """scenes/rscfill with an empty cache, the preload at 2048 KB/s and a server uplink limited to 400 KB/s with a second
    of queue. The preload must slow down so clicks don't wait behind it. A new obj must show at most 400 ms after its verb
    (median of the seconds 5 to 13), while files keep downloading."""
    scene = Path(__file__).resolve().parent.parent / "scenes" / "rscfill"
    subprocess.run([sys.executable, "-I", str(scene / "mkfiles.py")], check=True, capture_output=True)
    cache = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / "OpenDream" / FOLDER
    shutil.rmtree(cache, ignore_errors=True)
    p = Probe("odprobe", timeout=20)
    scene_cvars.extend(["--cvar", f"opendream.rsc_cache={FOLDER}"])
    rows = []
    try:
        odh("scene", "rscfill", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar, "--server-cvar", "net.fakelagmin=0.05",
            "--server-cvar", "net.fakebandwidth=400", "--server-cvar", "net.fakebandwidth_queue=1")
        p.wait_ready()
        start = time.time()
        n = 0
        while time.time() - start < 13:
            n += 1
            t0 = time.time()
            p.command(f"show-near {n}")
            while time.time() - t0 < 5 and not any(s.get("name") == f"near{n}" for s in p.screen()["sprites"]):
                time.sleep(0.01)
            done = p.send("status")["preload"]["bytes_done"]
            rows.append((round(t0 - start, 1), round((time.time() - t0) * 1000), done // 1024))
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    finally:
        del scene_cvars[-2:]
        odh("stop", "scene")
        shutil.rmtree(cache, ignore_errors=True)
    print(f"  {case}: (second, ms until drawn, KB of files here): {rows[::max(1, len(rows) // 14)]}")
    late = [r for r in rows if r[0] >= 5]
    if not late:
        return [f"{case}: nothing measured after 5 s: {rows}"]
    ms = sorted(r[1] for r in late)[len(late) // 2]
    rate = (late[-1][2] - late[0][2]) / max(late[-1][0] - late[0][0], 1)
    print(f"  {case}: median {ms} ms, files at {rate:.0f} KB/s")
    fails = []
    if ms > 400:
        fails.append(f"{case}: a new obj took {ms} ms to show while the files came, want at most 400")
    if rate < 40:
        fails.append(f"{case}: the files came at {rate:.0f} KB/s only")
    return fails
