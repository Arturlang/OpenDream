using System.Diagnostics.Tracing;
using OpenDreamShared;
using Robust.Shared.Configuration;

namespace OpenDreamRuntime;

/// <summary>
/// One server log line for each gen2 GC, and for each GC that is induced, from Windows' low-memory signal, or that
/// paused 100 ms or more (opendream.gc_log): kind, reason, pause, heap before and after. The worst stalls of a hosted
/// /tg/ round were blocking gen2s from the low-memory signal (PERF-12). Reads the runtime's own GC events in-process
/// (a few events a GC, on the event thread); nothing on the game thread.
/// </summary>
public sealed class GcEventLog : EventListener {
    private const int GcKeyword = 0x1;
    private static GcEventLog? _instance;

    private static readonly string[] Reasons = [
        "small allocation", "induced", "low memory", "empty", "large allocation", "out of space (small)",
        "out of space (large)", "induced, not forced", "internal tuning", "induced by low memory", "induced, compacting",
        "low memory (host)", "PM full GC", "low memory (host, blocking)", "internal tuning (small)", "internal tuning (large)",
        "stress", "induced, giving memory back"
    ];

    private static readonly string[] Types = ["blocking", "background", "blocking during background"];

    private IConfigurationManager? _config;
    private StallLog? _stallLog;
    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.gc");

    // The GCs that started and not yet ended, by count
    private readonly Dictionary<long, Gc> _running = new();
    private readonly List<Gc> _ended = new();
    private DateTime _suspendStart;

    private sealed class Gc {
        public long Count;
        public int Depth, Reason, Type;
        public double PauseMs;
        public double HeapAfterMb = -1;
        public bool InPause;
    }

    public static void Start(IConfigurationManager config, StallLog stallLog) {
        if (_instance != null || !config.GetCVar(OpenDreamCVars.GcLog))
            return;

        _instance = new GcEventLog { _config = config, _stallLog = stallLog };
    }

    protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source) {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
            EnableEvents(source, EventLevel.Informational, (EventKeywords)GcKeyword);
    }

    protected override void OnEventWritten(EventWrittenEventArgs e) {
        if (_config == null)
            return;

        try {
            lock (_running) {
                Handle(e);
            }
        } catch (Exception ex) {
            _sawmill.Error($"GC event: {ex.Message}");
        }
    }

    private object? Payload(EventWrittenEventArgs e, string name) {
        var i = e.PayloadNames?.IndexOf(name) ?? -1;
        return i >= 0 ? e.Payload![i] : null;
    }

    private void Handle(EventWrittenEventArgs e) {
        switch (e.EventName) {
            case "GCSuspendEEBegin_V1":
                _suspendStart = e.TimeStamp;
                foreach (var gc in _running.Values)
                    gc.InPause = false;
                break;
            case "GCStart_V2": {
                var gc = new Gc {
                    Count = Convert.ToInt64(Payload(e, "Count")), Depth = Convert.ToInt32(Payload(e, "Depth")),
                    Reason = Convert.ToInt32(Payload(e, "Reason")), Type = Convert.ToInt32(Payload(e, "Type")), InPause = true
                };
                _running[gc.Count] = gc;
                break;
            }
            case "GCEnd_V1": {
                var count = Convert.ToInt64(Payload(e, "Count"));
                if (_running.Remove(count, out var gc)) {
                    gc.InPause = true;
                    _ended.Add(gc);
                }

                break;
            }
            case "GCHeapStats_V2": {
                double total = 0;
                foreach (var name in new[] { "GenerationSize0", "GenerationSize1", "GenerationSize2", "GenerationSize3", "GenerationSize4" })
                    total += Convert.ToDouble(Payload(e, name) ?? 0.0);
                if (_ended.Count > 0)
                    _ended[^1].HeapAfterMb = total / 1048576;
                break;
            }
            case "GCRestartEEEnd_V1": {
                var pause = (e.TimeStamp - _suspendStart).TotalMilliseconds;
                // A pause counts for the GCs that started or ended in it (a background GC has two)
                foreach (var gc in _running.Values) {
                    if (gc.InPause)
                        gc.PauseMs += pause;
                }

                foreach (var gc in _ended) {
                    if (gc.InPause)
                        gc.PauseMs += pause;
                    Report(gc);
                }

                _ended.Clear();
                break;
            }
        }
    }

    private void Report(Gc gc) {
        var induced = gc.Reason is 1 or 2 or 7 or 9 or 10 or 11 or 13;
        if (gc.Depth < 2 && !induced && gc.PauseMs < 100)
            return;

        // GetGCMemoryInfo of the last GC of that kind: the heap before it
        var kind = gc.Type == 1 ? GCKind.Background : gc.Depth < 2 ? GCKind.Ephemeral : GCKind.FullBlocking;
        var info = GC.GetGCMemoryInfo(kind);
        double before = 0;
        if (info.Index == gc.Count || info.Index == gc.Count + 1) {
            foreach (var generation in info.GenerationInfo)
                before += generation.SizeBeforeBytes;
        }

        var load = Robust.Server.MachineMemory.LoadPercent(info);
        var reason = gc.Reason >= 0 && gc.Reason < Reasons.Length ? Reasons[gc.Reason] : $"reason {gc.Reason}";
        var type = gc.Type >= 0 && gc.Type < Types.Length ? Types[gc.Type] : $"type {gc.Type}";
        var text = $"GC #{gc.Count} gen{gc.Depth} {type}, {reason}: pause {gc.PauseMs:0} ms, heap " +
                   (before > 0 ? $"{before / 1048576:0} -> " : $"(index {info.Index}) ") + $"{gc.HeapAfterMb:0} MB, memory load {load:0} %";
        if (gc.Depth == 2 || gc.PauseMs >= 250 || induced)
            _sawmill.Warning(text);
        else
            _sawmill.Info(text);
        _stallLog?.Event(text);
    }
}
