"""Ports of a harness slot (ODH_SLOT, 40 per slot). Windows reserves port ranges (Hyper-V, WSL) that change on each start,
and a server on one of those dies with socket error 10013. A slot that hits one moves all its ports."""
import os, re, subprocess, sys

STEP = 40
GAME = (25999, 26010, 26020, *range(26400, 26440))  # three for BYOND, the rest for OD
METRICS = (44880, 44881)
# How far down to move a group's ports, in the order to try. Slots up to 160 can't collide with each other
MOVES = {GAME: (0, -14000, -7000), METRICS: (0, -11000, -39500)}


def reserved(proto):
    """The (first, last) port ranges Windows reserves, empty if netsh is missing"""
    try:
        text = subprocess.run(["netsh", "int", "ipv4", "show", "excludedportrange", f"protocol={proto}"],
                              capture_output=True, text=True, errors="replace", timeout=20).stdout
    except (OSError, subprocess.SubprocessError):
        return []
    return [(int(a), int(b)) for a, b in re.findall(r"^\s*(\d+)\s+(\d+)\b", text, re.M)]


def hit(ports, ranges):
    """The first range that contains one of the ports, or None"""
    return next((r for r in ranges if any(r[0] <= p <= r[1] for p in ports)), None)


def pick(slot, ranges):
    """({group: port offset}, [messages]) for a slot. Groups without free ports are missing from the offsets"""
    moves, told = {}, []
    for group, tries in MOVES.items():
        first = hit([p + STEP * slot for p in group], ranges)
        move = next((m for m in tries if not hit([p + m + STEP * slot for p in group], ranges)), None)
        name = "metrics" if group is METRICS else "game"
        if move is not None:
            moves[group] = move
        if move:
            told.append(f"ports: Windows reserves {first[0]}-{first[1]}, so slot {slot}'s {name} ports are {-move} lower")
        elif move is None:
            told.append(f"ports: no free {name} ports for slot {slot}: Windows reserves {first[0]}-{first[1]} and the places "
                        "it could move to. Use another ODH_SLOT")
    return moves, told


SLOT = int(os.environ.get("ODH_SLOT") or 0)
_moves = None


def _load():
    """Picks the ports once per run and passes them to child processes through the environment"""
    global _moves
    told = os.environ.get("ODH_PORT_MOVES", "").split(":")
    if len(told) == 3 and told[0] == str(SLOT):
        _moves = {g: int(m) for g, m in zip(MOVES, told[1:]) if m}
        return
    _moves, lines = pick(SLOT, reserved("tcp") + reserved("udp"))
    for line in lines:
        print(line, file=sys.stderr, flush=True)
    os.environ["ODH_PORT_MOVES"] = ":".join([str(SLOT), *(str(_moves.get(g, "")) for g in MOVES)])


def port(base):
    """Converts a slot 0 port to this slot's port"""
    if _moves is None:
        _load()
    group = METRICS if base in METRICS else GAME
    assert base in group, f"port {base} is not in ports.py"
    return base + STEP * SLOT + _moves.get(group, 0)


def problem():
    """Why this slot can't start a server, or None"""
    port(GAME[0])
    if len(_moves) == len(MOVES):
        return None
    return f"slot {SLOT} has no free ports (Windows reserves them). Use another ODH_SLOT"
