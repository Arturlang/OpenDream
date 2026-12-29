"""fileprompt: input() as file, icon and sound, and verb arguments of those types (scenes/fileprompt). The probe's
`uploadpick FILE` picks the files, so no OS dialog opens. The server must receive the file's exact bytes and name.
Cancelling, a file over opendream.upload_max_mb and AllowUpload() returning false must give null without blocking the proc.
FILEPROMPT_BREAK=1 cancels every prompt, which has to fail the case."""
import hashlib, json, os, struct, time, zlib
from pathlib import Path

HERE = Path(__file__).resolve().parent


def png(w, h, rgba):
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    rows = b"".join(b"\0" + bytes(rgba) * w for _ in range(h))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)) +
            chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))


def run_fileprompt(case, golden, odh, Probe, ProbeError, scene_cvars):
    scene = HERE.parent / "scenes" / "fileprompt"
    events = scene / "events_od.txt"
    events.unlink(missing_ok=True)
    p = Probe("odprobe", timeout=20)
    prompt_dir = p.dir.parent / next(c.split("=", 1)[1] for c in scene_cvars if c.startswith("opendream.test_prompt_dir="))
    files = {
        "note.txt": b"line one\r\nline two \xc3\xa9\n\0tail",
        "big.dat": bytes((i * i >> 7) & 255 for i in range(900 * 1024 + 13)),
        "toobig.dat": b"x" * (1024 * 1024 + 1),
        "red.png": png(32, 32, (230, 20, 30, 255)),
        "broken.png": png(32, 32, (230, 20, 30, 255))[:-30],
        "TONE.WAV": (HERE.parent / "scenes" / "soundcheck" / "tone22k.wav").read_bytes(),
        "empty.txt": b"",
        "victim_od.txt": b"not the server's",
    }
    folder = p.dir / "uploads"
    folder.mkdir(parents=True, exist_ok=True)
    for name, data in files.items():
        (folder / name).write_bytes(data)

    broken = os.environ.get("FILEPROMPT_BREAK") == "1"
    odh("scene", "fileprompt", 480, 480, "--od-only", "--wait", 0, *scene_cvars,
        "--server-cvar", "opendream.upload_max_mb=1")
    fails = []

    def lines():
        return events.read_text("utf-8", "replace").splitlines() if events.exists() else []

    def ask(verb, pick, want, extra=(), what=None, allowed=None, args=""):
        """Runs a verb and answers its prompts with these files. Its line must be `want`, or None if it must not run"""
        p.send("uploadpick", "cancel" if broken or pick is None else
               ";".join(f"{p.dir.name}/uploads/{f}" for f in pick.split(";")), *extra)
        start = len(lines())
        p.command(verb + args)
        end = time.time() + (6 if want is not None else 0.4)
        got = None
        while time.time() < end and got is None:
            got = next((x.split("=", 1)[1] for x in lines()[start:] if x.startswith(verb + "=")), None)
            time.sleep(0.03)
        print(f"  {case}: {what or verb}: {got}")
        if got != want:
            fails.append(f"{case}: {what or verb} ({pick}) gave {got!r}, want {want!r}")
        asked = [x for x in lines()[start:] if x.startswith("allow ")]
        if allowed is not None and bool(asked) != allowed:
            fails.append(f"{case}: {what or verb}: AllowUpload() calls {asked}, want {'one' if allowed else 'none'}")

    def told(name, icon=0):
        data = files[name]
        return f"{name} {len(data)} {hashlib.md5(data).hexdigest()} icon={icon} same=1"

    def prompts():
        try:
            return json.loads((prompt_dir / "prompts.json").read_text("utf-8")).get("prompts", [])
        except (OSError, ValueError):
            return []

    def prompt(title):
        end = time.time() + 4
        while time.time() < end:
            found = next((q for q in prompts() if q.get("title") == title), None)
            if found:
                return found
            time.sleep(0.03)
        fails.append(f"{case}: no prompt {title!r}, only {[q.get('title') for q in prompts()]}")
        return None

    def answer(q, action, arg=""):
        path = prompt_dir / "answer.txt"
        path.write_text(f"{q['id']}\t{action}\t{arg}\n", "utf-8")
        end = time.time() + 3
        while path.exists() and time.time() < end:
            time.sleep(0.03)

    def toolarge():
        q = prompt("Upload")
        if q:
            if q.get("message") != "That file is too large. The limit is 1 MB.":
                fails.append(f"{case}: the message says {q.get('message')!r}")
            answer(q, "press", "Ok")

    try:
        p.wait_ready()
        ask("askfile", "note.txt", told("note.txt"), allowed=True)
        ask("askfile", "big.dat", told("big.dat"), what="a file in many parts")
        ask("askfile", "empty.txt", told("empty.txt"), what="an empty file")
        ask("askfile", None, "null", what="cancel", allowed=False)
        ask("askfilenonull", None, "null", what="cancel with no null type")

        ask("askfile", "toobig.dat", "null", what="too large, client", allowed=False)
        if not broken:
            toolarge()
        ask("askfile", "toobig.dat", "null", extra=["nolimit"], what="too large, server", allowed=False)
        if not broken:
            toolarge()

        for allow, what in ((0, "AllowUpload() says no"), (2, "AllowUpload() has a runtime")):
            p.command(f"setallow {allow}")
            ask("askfile", "note.txt", "null", what=what, allowed=True)
        p.command("setallow 1")

        ask("askicon", "red.png", told("red.png", 1))
        shot = red_share(p)
        print(f"  {case}: red pixels {shot}")
        if shot < 300:
            fails.append(f"{case}: the picked icon isn't drawn ({shot} red pixels, want 300 or more)")
        ask("askicon", "broken.png", told("broken.png", 0), what="a broken icon")

        p.send("sounds", "clear")
        ask("asksound", "TONE.WAV", told("TONE.WAV"))
        end, plays = time.time() + 4, []
        while time.time() < end and not plays:
            plays = [s for s in p.send("sounds")["sounds"] if s["kind"] == "play" and s["channel"] == 77]
            time.sleep(0.05)
        if not plays:
            fails.append(f"{case}: the picked sound didn't play")

        ask("argfile", "note.txt", None, what="a verb with a number to ask too", allowed=False)
        q = prompt("argfile")
        if q:
            answer(q, "text", "4")
            answer(q, "submit")
            end = time.time() + 5
            want = f"argfile={told('note.txt')} n=4"
            while want not in lines() and time.time() < end:
                time.sleep(0.03)
            if want not in lines():
                fails.append(f"{case}: argfile gave {lines()[-1]!r}, want {want!r}")
        ask("argfile", "note.txt", told("note.txt") + " n=7", what="a verb with a path typed", args=' "C:/x/y.txt" 7')
        ask("argfile", None, None, what="a verb, cancelled", args=' "C:/x/y.txt" 7')
        ask("argicon", "red.png", told("red.png", 1))
        ask("argicon", None, "null", what="a verb with a null type, cancelled")

        ask("asknamed", "victim_od.txt", "victim_od.txt del=refused exists=null victim=1")

        ask("askmixed", "note.txt", None, what="text or file")
        q = prompt("Mixed")
        if q:
            if q.get("buttons") != ["OK", "Cancel", "Browse..."]:
                fails.append(f"{case}: the text or file prompt has buttons {q.get('buttons')}")
            answer(q, "press", "Browse...")
            end = time.time() + 5
            want = f"askmixed={told('note.txt')}"
            while want not in lines() and time.time() < end:
                time.sleep(0.03)
            if want not in lines():
                fails.append(f"{case}: Browse... gave {lines()[-1]!r}, want {want!r}")
        ask("askmixed", None, None, what="text or file, typed")
        q = prompt("Mixed")
        if q:
            answer(q, "text", "hello")
            answer(q, "press", "Browse...")  # cancelled, the prompt must stay open
            answer(q, "submit")
            end = time.time() + 5
            while "askmixed=text hello" not in lines() and time.time() < end:
                time.sleep(0.03)
            if "askmixed=text hello" not in lines():
                fails.append(f"{case}: the typed text gave {lines()[-1]!r}")

        filters = p.send("uploadpick", "get")["filters"]
        for want in ("*", "dmi png gif jpg jpeg bmp", "ogg wav mid midi mod xm it s3m"):
            if want not in filters:
                fails.append(f"{case}: no dialog had the filter {want!r}: {sorted(set(filters))}")
    except ProbeError as e:
        return fails + [f"{case}: probe: {e}"]
    finally:
        for name in ("copy_od.bin", "victim_od.txt"):
            (scene / name).unlink(missing_ok=True)
    return fails


def red_share(p):
    """The icon's red pixels in a frame from the client"""
    from PIL import Image
    p.framedump(30, 5)
    shots = sorted((p.dir / "framedump").glob("*.png"), key=lambda f: f.stat().st_mtime)
    best = 0
    for shot in shots:
        with Image.open(shot) as im:
            data = im.convert("RGB").tobytes()
        best = max(best, sum(1 for i in range(0, len(data), 3)
                             if data[i] > 200 and data[i + 1] < 60 and data[i + 2] < 70))
    return best
