"""Talk to the OD client test probe (OpenDreamClient/Interface/TestProbeHook.cs). Start the client with
`--cvar opendream.test_probe_dir=<name>`; Probe(<name>) then sends commands with no real mouse and no focus.

    p = Probe("odprobe")
    s = p.screen()                    # {"width", "height", "sprites": [{name, icon_state, x, y, w, h, screen, ...}]}
    p.pick(x, y) / p.hover(x, y)      # {"atom", "name", "icon_x", "icon_y", "screen"} in render-target pixels
"""
import itertools, json, os, sys, time
from pathlib import Path

USER_DATA = Path(os.environ["APPDATA"]) / "Space Station 14" / "data"


def slot_name(name):
    """The client data folder name for this harness slot (ODH_SLOT, see odh.py): each slot has its own"""
    slot = os.environ.get("ODH_SLOT", "0")
    # A name that has the suffix already (odh.py reads it back from a client's cvars) stays as it is
    return name if slot == "0" or name.endswith(f"_{slot}") else f"{name}_{slot}"


HARNESS = Path(__file__).resolve().parent


def state_file(path):
    """A harness state file (path under the harness folder) for this slot: slot 0 the name as it is, slot N
    <stem>.slotN<suffix>, so a stop on one slot never sees the PIDs of another. ODH_STATE_DIR moves the harness
    folder part (tests)."""
    path = Path(path)
    slot = int(os.environ.get("ODH_SLOT") or 0)
    if slot:
        path = path.with_name(f"{path.stem}.slot{slot}{path.suffix}")
    d = os.environ.get("ODH_STATE_DIR")
    return Path(d) / path.relative_to(HARNESS) if d else path


def read_state(path):
    """A json state file as a dict. Missing: {}. Empty or bad (a run killed mid-write, HARNESS-9): {} and a
    warning, no exception, so a stop still runs."""
    path = Path(path)
    try:
        text = path.read_text("utf-8", "replace")
    except FileNotFoundError:
        return {}
    try:
        s = json.loads(text)
        if isinstance(s, dict):
            return s
    except ValueError:
        pass
    print(f"warning: state file {path} is empty or bad ({len(text)} chars); taken as empty", file=sys.stderr)
    return {}


def write_state(path, s, indent=2):
    """Write a json state file atomically (a temp file, then replace): a reader sees the old or the new file."""
    path = Path(path)
    tmp = path.with_name(f"{path.name}.{os.getpid()}.tmp")
    try:
        tmp.write_text(json.dumps(s, indent=indent), "utf-8")
    except BaseException:
        tmp.unlink(missing_ok=True)
        raise
    for i in range(50):  # Windows: replace fails while another process reads the file
        try:
            os.replace(tmp, path)
            return
        except PermissionError:
            if i == 49:
                tmp.unlink(missing_ok=True)
                raise
            time.sleep(0.02)


class ProbeError(Exception):
    pass


# A loaded PC can hold a client up for seconds. While the client's process runs, a reply is waited for this long; past
# the probe's own timeout a line says so
PATIENCE_S = 45.0
# Commands that only read: asked again when a reply does not come (one can be lost in a join)
READS = {"screen", "mapscreen", "status", "winget", "getcvar", "focus", "tiles", "menus", "popups", "jsreplies"}


def _retry(fn, *args):
    """A file operation the client can block for a moment by its own open file"""
    for i in range(100):
        try:
            return fn(*args)
        except PermissionError:
            if i == 99:
                raise
            time.sleep(0.02)


class Probe:
    _ids = itertools.count(1)

    def __init__(self, name="odprobe", timeout=5.0):
        name = slot_name(name)
        self.dir = USER_DATA / name
        self.timeout = timeout
        self.dir.mkdir(parents=True, exist_ok=True)
        # No leading slash: Git Bash turns "/x" arguments into Windows paths. The hook roots the path itself.
        self.cvar = f"opendream.test_probe_dir={name}"
        self.reset()

    def reset(self):
        for f in ("probe_cmd.txt", "probe_out.txt"):
            _retry((self.dir / f).unlink, True)

    def client_runs(self):
        """True while a client this harness slot started with this probe folder runs; None: none is known"""
        s, known = read_state(state_file(HARNESS / "state.json")), None
        for key in ("scene_od_client", "od_client", "od_client2"):
            if self.cvar in s.get(f"{key}_cvars", []) and s.get(key):
                import roundlock
                if roundlock.started(s[key]):
                    return True
                known = False
        return known

    def _wait_more(self, t0, limit):
        """Called past the timeout: whether to wait on"""
        return time.time() - t0 < max(limit, self.timeout) and self.client_runs()

    def send(self, command, *args):
        cid = f"{os.getpid()}-{next(self._ids)}"
        line = "\t".join([cid, command, *map(str, args)]) + "\n"
        t0 = time.time()
        cids = {cid}
        self._put(line, t0)
        late = t0 + self.timeout
        while True:
            if time.time() > late:
                if not self._wait_more(t0, PATIENCE_S):
                    break
                if command in READS and not (self.dir / "probe_cmd.txt").exists():
                    cid = f"{os.getpid()}-{next(self._ids)}"
                    cids.add(cid)
                    self._put("\t".join([cid, command, *map(str, args)]) + "\n", t0)
                late = time.time() + min(5.0, self.timeout)
            out = self.dir / "probe_out.txt"
            try:
                text = out.read_text("utf-8", "replace") if out.exists() else ""
            except PermissionError:  # the client is writing it
                text = ""
            if text:
                for ln in text.splitlines():
                    try:
                        msg = json.loads(ln)
                    except ValueError:
                        continue
                    if msg.get("id") in cids:
                        if time.time() - t0 > max(5.0, self.timeout):
                            print(f"  probe: slow reply to {command}: {time.time() - t0:.1f} s", flush=True)
                        res = msg["result"]
                        if isinstance(res, dict) and res.get("error"):
                            raise ProbeError(res["error"])
                        return res
            time.sleep(0.02)
        raise ProbeError(f"no reply to {command} in {time.time() - t0:.1f}s"
                         + ("" if self.client_runs() is not False else " (the client's process has ended)"))

    def _put(self, line, t0):
        tmp = self.dir / "probe_cmd.tmp"
        _retry(tmp.write_text, line, "utf-8")
        while (self.dir / "probe_cmd.txt").exists():  # the hook has not taken the previous command yet
            if time.time() - t0 > self.timeout and not self._wait_more(t0, PATIENCE_S):
                raise ProbeError("client did not take the probe command (is opendream.test_probe_dir set?)")
            time.sleep(0.02)
        _retry(tmp.replace, self.dir / "probe_cmd.txt")

    def wait_ready(self, timeout=60):
        """Wait until the client draws a frame with sprites."""
        deadline = time.time() + timeout
        while time.time() < deadline:
            try:
                s = self.screen()
                if s["sprites"]:
                    return s
            except ProbeError:
                pass
            time.sleep(0.5)
        raise ProbeError("client drew no sprites")

    def screen(self):
        return self.send("screen")

    def mapscreen(self, control):
        """As screen(), for a secondary map control (only while it is shown)"""
        return self.send("mapscreen", control)

    def pick(self, x, y):
        return self.send("pick", x, y)

    def pickgrid(self, left, top, right, bottom, step):
        """The name (None: nothing) under each point of a grid, rows top to bottom, in one command"""
        return self.send("pickgrid", left, top, right, bottom, step).get("names") or []

    def contextgrid(self, left, top, right, bottom, step):
        """The right-click menu's entries at each point of a grid, rows top to bottom"""
        return self.send("contextgrid", left, top, right, bottom, step).get("menus") or []

    def hover(self, x, y):
        return self.send("hover", x, y)

    def context(self, x, y):
        """Right click at the point: {open, items: [names], x, y, w, h} of the menu it opens"""
        return self.send("context", x, y)

    def context_item(self, index):
        """Point at entry N of the open right-click menu: {verbs: [names]} of its submenu"""
        return self.send("context_item", index)

    def command(self, text):
        """Run a client command as if typed, e.g. '.winset map.right-click=false'"""
        return self.send("command", text)

    def set_cvar(self, name, value):
        """Set a client cvar, e.g. set_cvar("opendream.debug_plane", -206) shows only that plane"""
        return self.send("cvar", name, value)

    def get_cvar(self, name):
        """A client cvar's value as text ("True"/"False" for a bool)"""
        return self.send("getcvar", name).get("value")

    def focus(self):
        """{focus: "window.control"} that has keyboard focus (a UI type name if not a skin control, or None)"""
        return self.send("focus")

    def tiles(self):
        """{rows}: tile visibility around the eye, north row first. @ eye, . seen, # seen opaque, % hidden opaque,
        space hidden, ? no tile"""
        return self.send("tiles")

    def context_close(self):
        return self.send("context_close")

    def mouse(self, x, y, button="left"):
        """A button press and release at the point, through the input manager as an OS mouse button: an open
        right-click menu sees it first (the "context" and "press" commands go to the map directly)"""
        return self.send("mouse", x, y, button)

    def menus(self):
        """The open right-click menus, top menu first: [{items, hilite}]"""
        return self.send("menus").get("menus", [])

    def mousemap(self):
        """Toggle: the window shows the mouse map (one flat colour per clickable sprite) in place of the map"""
        return self.send("mousemap")

    def framedump(self, frames, max_kept=150, command=None):
        """The window's pixels of the next frames, as the GPU drew them, into <probe dir>/framedump/<frame>_<ms>.png;
        a frame the same as the one before is not kept (index.txt lists every frame). {frames, kept, ms}.
        command: a client command run as the dump's clock starts (key to pixel times)."""
        old, self.timeout = self.timeout, max(self.timeout, frames / 20 + max_kept * 0.15)
        try:
            if command:
                return self.send("framedump", frames, max_kept, command)
            return self.send("framedump", frames, max_kept)
        finally:
            self.timeout = old

    def framewatch(self, frames):
        """Record the next frames: {frames, not_drawn, no_plane_master, runs, lost}. Waits for all of them."""
        old, self.timeout = self.timeout, max(self.timeout, frames / 20)
        try:
            return self.send("framewatch", frames)
        finally:
            self.timeout = old

    def press(self, x, y):
        """Left button down at the point: MouseDown(), and the start of a Click() or a drag"""
        return self.send("press", x, y)

    def movetime(self, icon_state, command):
        """Run a client command; ms to the first frame the map entity with that icon_state moved (timed inside
        the client). {ms, moved}"""
        return self.send("movetime", icon_state, command)

    def popups(self):
        """The open browse() popups: [{name, title, close_w, close_h, mark_w, mark_h}]"""
        return self.send("popups").get("popups", [])

    def keys(self, text):
        """Keys to the focused control, SendKeys syntax ({ESC}, ^{ENTER}, letters)"""
        return self.send("keys", text)

    def js_eval(self, control, expr, timeout=5.0):
        """The value of a JS expression (as text) in a browser control or browse() popup page"""
        tag = f"{os.getpid()}-{next(self._ids)}"
        script = ("(function(){var v;try{v=String(" + expr + ")}catch(e){v='ERROR '+e}"
                  "(new Image()).src='byond://odlog?text='+encodeURIComponent('probe:" + tag + " '+v)})()")
        self.send("js", control, script)
        t0 = time.time()
        while time.time() - t0 < timeout or self._wait_more(t0, 20.0):
            for r in self.send("jsreplies")["replies"]:
                ctl, _, rest = r.partition(" ")
                rtag, _, value = rest.partition(" ")
                if rtag == tag:
                    if time.time() - t0 > max(5.0, timeout):
                        print(f"  probe: slow answer from the page of {control}: {time.time() - t0:.1f} s", flush=True)
                    return value
            time.sleep(0.05)
        raise ProbeError(f"no answer from the page of {control} in {time.time() - t0:.1f}s")

    def zoom(self, control, level=None):
        """A browser's page zoom level (CEF scale: 0 is 100%, a step is 1.2x); level sets it first"""
        args = (control,) if level is None else (control, level)
        return self.send("zoom", *args)["level"]

    def zoom_wheel(self, control, notches):
        """Ctrl + wheel turn (+ up) in the middle of a browser's page, as a player zooms it:
        {level: zoom level just after, under: the control the wheel went to}"""
        return self.send("zoom", control, "wheel", notches)

    def winget(self, control, prop):
        """The client's winget value, as text"""
        return self.send("winget", control, prop).get("value")

    def wheel(self, x, y, notches, *mods):
        """Wheel turn at the point (+ up), with modifier keys 'shift', 'ctrl', 'alt' held: MouseWheel()"""
        return self.send("wheel", x, y, notches, *mods)

    def release(self, x, y):
        """Left button up at the point: MouseUp(), then Click() or MouseDrop()"""
        return self.send("release", x, y)

    def find(self, screen, **match):
        return [s for s in screen["sprites"] if all(s.get(k) == v for k, v in match.items())]
