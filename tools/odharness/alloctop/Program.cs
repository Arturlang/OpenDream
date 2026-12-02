// Ranks allocations in a dotnet-trace capture (gc-verbose profile) by type and by allocating
// stack, from GC AllocationTick events (one per ~100 KB allocated, so counts are samples).
//   alloctop <trace.nettrace> [topN] [frames]
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

var path = args[0];
var top = args.Length > 1 ? int.Parse(args[1]) : 25;
var depth = args.Length > 2 ? int.Parse(args[2]) : 6;

var etlx = TraceLog.CreateFromEventPipeDataFile(path);
using var log = TraceLog.OpenOrConvert(etlx);

// The real cost of collection: how long the runtime was stopped (suspend start to restart end), by generation.
// A sampling CPU profile cannot tell this: its own samples stop the runtime the same way.
{
    double first = double.MaxValue, last = 0, suspendAt = -1;
    var pauses = new List<(double Ms, int Gen)>();
    var gen = -1;
    foreach (var ev in log.Events) {
        first = Math.Min(first, ev.TimeStampRelativeMSec);
        last = Math.Max(last, ev.TimeStampRelativeMSec);
        switch (ev) {
            case GCSuspendEETraceData:
                suspendAt = ev.TimeStampRelativeMSec;
                gen = -1;
                break;
            case GCStartTraceData start:
                gen = Math.Max(gen, start.Depth);
                break;
            case GCNoUserDataTraceData when ev.EventName == "GC/RestartEEStop" && suspendAt >= 0:
                pauses.Add((ev.TimeStampRelativeMSec - suspendAt, gen));
                suspendAt = -1;
                break;
        }
    }

    var span = Math.Max(last - first, 1);
    Console.WriteLine($"capture {span / 1000:N1} s; runtime stopped for collection {pauses.Sum(p => p.Ms):N0} ms " +
                      $"({100 * pauses.Sum(p => p.Ms) / span:N1}% of the time) in {pauses.Count} pauses, longest {pauses.Select(p => p.Ms).DefaultIfEmpty().Max():N1} ms");
    foreach (var g in pauses.GroupBy(p => p.Gen).OrderBy(g => g.Key))
        Console.WriteLine($"  gen {g.Key}: {g.Count()} pauses, {g.Sum(p => p.Ms):N0} ms, mean {g.Average(p => p.Ms):N2} ms, longest {g.Max(p => p.Ms):N1} ms");
    Console.WriteLine();
}
var byType = new Dictionary<string, long>();
var byStack = new Dictionary<string, long>();
long total = 0;

foreach (var ev in log.Events) {
    if (ev is not GCAllocationTickTraceData tick)
        continue;

    long bytes = tick.AllocationAmount64;
    total += bytes;
    var type = tick.TypeName ?? "?";
    byType[type] = byType.GetValueOrDefault(type) + bytes;

    var frames = new List<string>();
    for (var cs = ev.CallStack(); cs != null && frames.Count < depth; cs = cs.Caller) {
        var m = cs.CodeAddress.FullMethodName;
        if (string.IsNullOrEmpty(m) || m.StartsWith("System.") && frames.Count == 0)
            continue;
        frames.Add(m.Length > 90 ? m[..90] : m);
    }

    var key = type + "  <=  " + string.Join("  <  ", frames);
    byStack[key] = byStack.GetValueOrDefault(key) + bytes;
}

Console.WriteLine($"sampled allocation: {total / 1048576.0:N1} MiB\n\n== by type");
foreach (var (k, v) in byType.OrderByDescending(kv => kv.Value).Take(top))
    Console.WriteLine($"{100.0 * v / total,6:N1}%  {k}");
Console.WriteLine("\n== by type and stack");
foreach (var (k, v) in byStack.OrderByDescending(kv => kv.Value).Take(top))
    Console.WriteLine($"{100.0 * v / total,6:N1}%  {k}");
