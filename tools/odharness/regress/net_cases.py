"""NET-33: the server's socket send buffer at a join (scenes/bigjoin)."""
import os
import re
import time


def run_sendbuf(case, golden, odh, Probe, ProbeError, server_log):
    """Two clients join scenes/bigjoin (90,000 appearances) at once, through a server whose socket drains at 1 MB/s
    (net.fakesocketrate: a home uplink of 8 Mbit; a loopback socket never refuses a send) and clients whose acks are
    60 ms late. The server logs each second with a heartbeat of 16 KB or more or a full send buffer
    (net.send_burst_log). A packet the socket refuses (would block: its send buffer is full) must not be lost.
    Before (Lidgren dropped it; net.held_send_bytes=0 does that again): ~57,000 drops, the user's warning
    "Socket threw exception; would block - send buffer full?" for each, joins ready at 38 s and 42 s; after (held
    and sent at the next heartbeat): none lost, 13 s and 17 s. SENDBUF_CVARS="a=1,b=2": more server cvars."""
    p1, p2 = Probe("odprobe"), Probe("odprobeB")
    extra = sum((["--server-cvar", c] for c in filter(None, os.environ.get("SENDBUF_CVARS", "").split(","))), [])
    lag = ["--cvar", "net.fakelagmin=0.06"]
    t0 = time.time()
    odh("scene", "bigjoin", 400, 400, "--od-only", "--wait", 0, "--cvar", p1.cvar, *lag,
        "--server-cvar", "net.send_burst_log=true", "--server-cvar", "net.fakesocketrate=1000", *extra)
    # After the scene: the server log has two places, and before it the path is the previous scene's
    log_path = server_log()
    fails = []
    try:
        odh("od-client", ".", "--scene", "--second", "--username", "Player2", "--no-wait", "--cvar", p2.cvar, *lag)
        p1.wait_ready()
        t1 = time.time() - t0
        p2.wait_ready()
        t2 = time.time() - t0
        time.sleep(2.5)  # the burst log is written each second
        log = log_path.read_text("utf-8", "replace")
        buffers = re.findall(r"Socket buffers: send (\d+) \(asked (\d+)\), receive (\d+)", log)
        bursts = re.findall(r"Send burst: most in one heartbeat (\d+) KB, held up to (\d+) KB, would-block \+(\d+), "
                            r"held \+(\d+), dropped \+(\d+); queued this second:(.*)", log)
        for b in bursts:
            print(f"  {case}: heartbeat {b[0]} KB, held up to {b[1]} KB, would-block {b[2]}, held {b[3]}, "
                  f"dropped {b[4]};{b[5][:160]}")
        would = sum(int(b[2]) for b in bursts)
        held = sum(int(b[3]) for b in bursts)
        lost = sum(int(b[4]) for b in bursts)
        warnings = log.count("would block - send buffer full")
        print(f"  {case}: buffers {buffers[:1]}; joins ready at {t1:.1f} s and {t2:.1f} s; would-block {would}, "
              f"held {held}, lost {lost}, warnings {warnings}")
        if lost:
            fails.append(f"{case}: {lost} packets lost to a full socket send buffer (would-block {would})")
    except (ProbeError, OSError) as e:
        fails.append(f"{case}: {e}")
    finally:
        try:
            odh("stop", "od-client2")
        except RuntimeError:
            pass
    return fails
