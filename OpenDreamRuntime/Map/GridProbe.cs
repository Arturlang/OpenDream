using System.Diagnostics;
using System.Globalization;

namespace OpenDreamRuntime.Map;

/// <summary>
/// Test proc __od_grid_stats (measure only): the time of each part of a ship's dock, undock and flight, and the
/// engine's parts of each tick (work, content, game state, flush, bytes sent). Off: one bool read a part.
/// </summary>
public static class GridProbe {
    public static bool On;

    private static readonly Dictionary<string, (double Ms, long Count, double Max)> Parts = new();
    private static readonly List<string> TickLines = new();
    private static long _lastSent = -1;

    public static long Start() => On ? Stopwatch.GetTimestamp() : 0;

    public static void Add(string part, long start) {
        if (!On || start == 0)
            return;

        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Parts.TryGetValue(part, out var p);
        Parts[part] = (p.Ms + ms, p.Count + 1, Math.Max(p.Max, ms));
    }

    /// <summary>Stopwatch ticks summed by the caller, n items</summary>
    public static void AddTicks(string part, long ticks, long n) {
        if (!On)
            return;
        var ms = ticks * 1000.0 / Stopwatch.Frequency;
        Parts.TryGetValue(part, out var p);
        Parts[part] = (p.Ms + ms, p.Count + n, Math.Max(p.Max, ms));
    }

    public static void Count(string part, long n) {
        if (!On)
            return;
        Parts.TryGetValue(part, out var p);
        Parts[part] = (p.Ms, p.Count + n, p.Max);
    }

    public static void Tick(uint tick, double work, double input, double engine, double content, double state,
        double flush, long sentBytes) {
        if (!On) {
            _lastSent = -1;
            return;
        }

        var sent = _lastSent < 0 ? 0 : sentBytes - _lastSent;
        _lastSent = sentBytes;
        if (TickLines.Count >= 20000)
            return;
        TickLines.Add(string.Create(CultureInfo.InvariantCulture,
            $"{tick} {work:0.###} {input:0.###} {engine:0.###} {content:0.###} {state:0.###} {flush:0.###} {sent}"));
    }

    public static void Reset() {
        Parts.Clear();
        TickLines.Clear();
        _lastSent = -1;
    }

    /// <summary>"name ms count max" lines of the parts</summary>
    public static List<string> PartLines() {
        var lines = new List<string>(Parts.Count);
        foreach (var (name, p) in Parts)
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"{name} {p.Ms:0.####} {p.Count} {p.Max:0.####}"));
        return lines;
    }

    /// <summary>"tick work input engine content state flush sent_bytes" lines since the last reset</summary>
    public static List<string> Ticks() => new(TickLines);
}
