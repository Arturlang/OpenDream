using System.Diagnostics;

namespace OpenDreamClient.Rendering;

// PERF-14: map draw time by part, for the test probe ("mapsplit on|get|off"). Off: one bool read a part.
// PERF-16: also the bytes the main thread allocated in each part (garbage of each frame).
internal sealed partial class DreamViewOverlay {
    public static readonly string[] SplitNames = {
        "lookup", "tiles", "turfs", "entities", "screen", "sort", "hold", "targets", "sprites", "planes", "image",
        "mousemap", "light", "lightdraw", "lightscan", "lightfield", "lightpixel", "fill", "bloom"
    };

    /// <summary>Stopwatch ticks in each part since "mapsplit on", the engine's batch submit ticks and the bytes
    /// allocated in it. lightdraw, fill and bloom are inside planes; lightscan, lightfield and lightpixel inside light.</summary>
    public static readonly long[] SplitTicks = new long[SplitCount], SplitSubmit = new long[SplitCount], SplitAlloc = new long[SplitCount];

    private const int SplitLight = 12, SplitLightDraw = 13, SplitLightScan = 14, SplitLightField = 15, SplitLightPixel = 16,
        SplitFill = 17, SplitBloom = 18, SplitCount = 19;

    private static long InnerTicks() => SplitOn ? Stopwatch.GetTimestamp() : 0;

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

    /// <summary>A part inside another part: its own count, the outer part's marks not moved</summary>
    private static long InnerStart() => SplitOn ? LoopStats.ThreadAllocatedBytes : 0;

    private static void InnerMark(int part, long allocAt, long ticksAt) {
        if (!SplitOn)
            return;
        SplitAlloc[part] += LoopStats.ThreadAllocatedBytes - allocAt;
        SplitTicks[part] += Stopwatch.GetTimestamp() - ticksAt;
    }
}
