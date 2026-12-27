"""Films motion on a busy PC. When Windows doesn't give the client any time, its next frame is late and moves further than
normal. Frames around such a gap are ignored, and the case films again until it has enough valid frames. Faults from
earlier films still count."""
FRAME_GAP = 100  # ms between two client frames that counts as a gap. Server hitches don't cause these
SETTLE = 200     # ms to ignore after a gap
LATE = 150       # ms without a new server tick that counts as a late server
FILMS = 6        # max number of films
ENOUGH = 0.75    # fraction of a film's length that has to be valid


def judged(times, ticks=None):
    """Whether each frame is valid. Invalid from the last frame before a gap until SETTLE after it. If the last server tick
    of each frame is passed, late ticks count as gaps too."""
    ok, until = [True] * len(times), None
    if ticks:
        new = 0
        for i in range(1, len(times)):
            if ticks[i] != ticks[i - 1]:
                if times[i] - times[new] > LATE:
                    ok[new:i] = [t < times[new] + FRAME_GAP / 2 for t in times[new:i]]
                    until = times[i] + SETTLE
                new = i
            if until is not None and times[i] < until:
                ok[i] = False
        until = None
    for i in range(1, len(times)):
        if times[i] - times[i - 1] > FRAME_GAP:
            ok[i - 1] = False
            until = times[i] + SETTLE
        if until is not None and times[i] < until:
            ok[i] = False
    return ok


def gaps(times):
    return sum(b - a > FRAME_GAP for a, b in zip(times, times[1:]))


def too_busy(count):
    """The end of the message when there weren't enough valid frames"""
    return f" (the PC was too busy to measure it: {count} client frames took over {FRAME_GAP} ms)" if count else ""


def films(take, ms):
    """Calls take(n), which films, checks and returns the frame times, until ENOUGH of ms is valid.
    Returns None, or why there weren't enough valid frames."""
    got = count = 0
    for n in range(FILMS):
        times = take(n)
        ok = judged(times)
        got += sum(b - a for a, b, x, y in zip(times, times[1:], ok, ok[1:]) if x and y)
        count += gaps(times)
        if got >= ENOUGH * ms:
            return None
    return f"only {got / 1000:.1f} s of {FILMS} films count, {ENOUGH * ms / 1000:.1f} needed{too_busy(count)}"
