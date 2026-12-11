using System.Diagnostics;
using LoopStats = Robust.Shared.Timing.LoopStats;

namespace OpenDreamClient.Rendering;

// PERF-14: map draw time by part, for the test probe ("mapsplit on|get|off"). Off: one bool read a part.
// PERF-16: also the bytes the main thread allocated in each part (garbage of each frame).
internal sealed partial class DreamViewOverlay {
    public static readonly string[] SplitNames = {
        "lookup", "tiles", "turfs", "entities", "screen", "sort", "hold", "targets", "sprites", "planes", "image",
        "mousemap"
    };

    /// <summary>Stopwatch ticks in each part since "mapsplit on", the engine's batch submit ticks and the bytes
    /// allocated in it</summary>
    public static readonly long[] SplitTicks = new long[12], SplitSubmit = new long[12], SplitAlloc = new long[12];

    public static bool SplitOn;

    private long _splitAt, _splitSubmitAt, _splitAllocAt;

    public static void SplitReset() {
        for (var i = 0; i < SplitTicks.Length; i++)
            SplitTicks[i] = SplitSubmit[i] = SplitAlloc[i] = 0;
    }

    private void SplitStart() {
        if (!SplitOn)
            return;

        _splitAt = Stopwatch.GetTimestamp();
        _splitSubmitAt = _clyde.GetFrameStats(false).SubmitTicks;
        _splitAllocAt = LoopStats.ThreadAllocatedBytes;
    }

    private void SplitMark(int part) {
        if (!SplitOn)
            return;

        var now = Stopwatch.GetTimestamp();
        var submit = _clyde.GetFrameStats(false).SubmitTicks;
        var alloc = LoopStats.ThreadAllocatedBytes;
        SplitTicks[part] += now - _splitAt;
        SplitSubmit[part] += submit - _splitSubmitAt;
        SplitAlloc[part] += alloc - _splitAllocAt;
        _splitAt = now;
        _splitSubmitAt = submit;
        _splitAllocAt = alloc;
    }
}
