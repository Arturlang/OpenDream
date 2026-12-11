"""Client case beamdupes (scenes/beamdupes, TG-16: /tg/ beams with both ends moving left extra copies of their
segments drawn). tg's Draw() makes new segments at each move of an end and qdels the old ones (nullspace). The
client hears of a nullspace move only by the PVS leave message, and applied at most 75 leaves a tick
(net.pvs_exit_budget): behind a big batch (tg: 1642 leaves in one tick at a chunk edge; here verb flood, 1600 objs)
the old segments stayed drawn. Per probe frame after the flood: drawn segments (holders + tips) at most the beam's
own plus its fading tail; at rest after halt, the server's count. Before the fix: up to about 150 drawn."""
import re
import time

MAX_DRAWN = 20  # the beam is at most 13 segments, plus a fading tail of up to 4


def beam_segments(screen):
    return [s for s in screen["sprites"] if s.get("name") == "seg" and s.get("plane") != 3]


def server_count(p, log, before):
    """The BEAMCOUNT line the verb count writes after `before` lines of the server log"""
    p.command("count")
    end = time.time() + 5
    while time.time() < end:
        lines = log().read_text("utf-8", "replace").splitlines()[before:]
        hit = [ln for ln in lines if "BEAMCOUNT" in ln]
        if hit:
            return {k: int(v) for k, v in re.findall(r"(\w+)=(\d+)", hit[-1])}
        time.sleep(0.05)
    return None


def run_beamdupes(case, golden, odh, Probe, ProbeError, server_log):
    p = Probe("odprobe")
    odh("scene", case, 448, 448, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        end = time.time() + 10
        while time.time() < end and p.send("status")["leaves_pending"]:  # the scene's start
            time.sleep(0.05)
        received = p.send("status")["leaves_received"]
        p.command("flood")
        drawn, pending = [], 0
        end = time.time() + 5
        while time.time() < end:  # the flood's leaves came and the beam moved on 1 s
            st = p.send("status")
            pending = max(pending, st["leaves_pending"])
            if st["leaves_received"] >= received + 1600:
                break
            time.sleep(0.02)
        end = time.time() + 1.0
        while time.time() < end:
            drawn.append(len(beam_segments(p.screen())))
        p.command("halt")
        time.sleep(0.3)  # the last glide and fade (0.1 s) end
        n0 = len(server_log().read_text("utf-8", "replace").splitlines())
        srv = server_count(p, server_log, n0)
        rest = beam_segments(p.screen())
        pending = max(pending, p.send("status")["leaves_pending"])
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    print(f"  {case}: segments drawn per frame after the flood: {drawn}; most leaves waiting {pending}")
    print(f"  {case}: at rest drawn {len(rest)}, server {srv}")
    fails = []
    if not drawn or max(drawn) > MAX_DRAWN:
        fails.append(f"{case}: TG-16 up to {max(drawn, default=0)} beam segments drawn after the flood (want at most "
                     f"{MAX_DRAWN}): qdel'd segments wait behind PVS leaves")
    if srv is None:
        fails.append(f"{case}: no BEAMCOUNT from the server")
    elif len(rest) != srv["elements"]:
        fails.append(f"{case}: at rest {len(rest)} segments drawn, server beam {srv['elements']}")
    return fails
