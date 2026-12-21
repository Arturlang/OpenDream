"""filepick: a page's file dialogs (scenes/filepick), as tg's chat settings import and export use them. The probe's
`filedialog PATH` makes the dialog pick PATH (no OS dialog opens). A click on Import must give the page the file's
text; a click on Export must write the page's text to the file. FILEPICK_BREAK=1: every dialog cancelled, as before
the fix (shows the case fails).
"""
import os, time
from pathlib import Path

HERE = Path(__file__).resolve().parent


def wait_reply(p, prefix, timeout):
    end = time.time() + timeout
    while time.time() < end:
        for r in p.send("jsreplies")["replies"]:
            text = str(r).removeprefix("pagebrowser ")
            if text.startswith(prefix):
                return text
        time.sleep(0.05)
    return None


def run_filepick(case, golden, odh, Probe, ProbeError):
    out = HERE.parent / "out" / "filepick"
    out.mkdir(parents=True, exist_ok=True)
    src, dst = out / "import.json", out / "export.json"
    src.write_text('{"fontSize":"15px"}', encoding="utf-8")
    if dst.exists():
        dst.unlink()

    p = Probe("odprobe", timeout=20)
    odh("scene", "filepick", 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    broken = os.environ.get("FILEPICK_BREAK") == "1"
    try:
        p.wait_ready()
        if not wait_reply(p, "ready", 15):
            return [f"{case}: the page never loaded"]

        p.send("filedialog", "cancel" if broken else str(src))
        got = None
        for _ in range(2):
            p.send("mouseat", "pagebrowser", 128, 50, "left")
            got = wait_reply(p, "import", 3)
            if got:
                break
        print(f"  {case}: import: {got}")
        if got != 'import {"fontSize":"15px"}':
            fails.append(f"{case}: Import gave the page {got!r}, want the file's text")

        p.send("filedialog", "cancel" if broken else str(dst))
        got = None
        for _ in range(2):
            p.send("mouseat", "pagebrowser", 128, 170, "left")
            got = wait_reply(p, "export", 3)
            if got:
                break
        written = dst.read_text(encoding="utf-8") if dst.exists() else None
        print(f"  {case}: export: {got}, file {written!r}")
        if got != "export done" or written != "exported-ok":
            fails.append(f"{case}: Export gave {got!r}, file {written!r}; want 'export done' and the page's text")

        dialogs = p.send("filedialog", "off").get("dialogs", 0)
        if dialogs < 2:
            fails.append(f"{case}: the page asked for {dialogs} file dialogs, want 2")
    except ProbeError as e:
        return fails + [f"{case}: probe: {e}"]
    return fails
