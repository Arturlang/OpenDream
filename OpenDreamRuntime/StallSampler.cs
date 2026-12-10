using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime;

/// <summary>
/// For the engine's slow tick line (server.slow_tick_ms): while the game thread has not ended a tick for 1.5 tick
/// periods, another thread looks at the DM procs it runs every 10 ms. Idle otherwise. A GC stops this thread too:
/// samples that did not come are GC or a starved thread.
/// </summary>
public sealed class StallSampler {
    private const int IntervalMs = 10;

    private Stack<DreamThread>? _gameThreadStack;
    private long _lastTickEnd, _prevTickEnd, _period;
    private readonly List<(long Time, DreamProc[]? Procs)> _samples = new();
    private readonly List<DreamProc> _scratch = new();
    private readonly Dictionary<DreamProc, string> _names = new();
    private Thread? _thread;

    /// <summary>Call on the game thread</summary>
    public void Start(TimeSpan tickPeriod) {
        if (_thread != null)
            return;

        _gameThreadStack = DreamThread.ExecutingHere;
        _period = (long)(tickPeriod.TotalSeconds * Stopwatch.Frequency);
        _thread = new Thread(Run) { IsBackground = true, Name = "DM stall sampler", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>The game thread ended its tick (DreamManager.Update)</summary>
    public void TickEnd() {
        _prevTickEnd = _lastTickEnd;
        Volatile.Write(ref _lastTickEnd, Stopwatch.GetTimestamp());
    }

    private void Run() {
        while (true) {
            Thread.Sleep(IntervalMs);
            var last = Volatile.Read(ref _lastTickEnd);
            var now = Stopwatch.GetTimestamp();
            if (last == 0 || now - last < _period * 3 / 2)
                continue;

            DreamProc[]? procs = null;
            try {
                _scratch.Clear();
                if (_gameThreadStack!.TryPeek(out var thread))
                    thread.CopyProcsRacy(_scratch);
                if (_scratch.Count > 0)
                    procs = _scratch.ToArray();
            } catch (Exception) {
                continue; // The stack changed under us
            }

            lock (_samples) {
                if (_samples.Count < 2000)
                    _samples.Add((now, procs));
            }
        }
    }

    /// <summary>The samples of the stall that ended with this tick, as text; then forgets all samples</summary>
    public string? Detail() {
        List<DreamProc[]?> taken;
        long first = 0;
        lock (_samples) {
            taken = new(_samples.Count);
            foreach (var (time, procs) in _samples) {
                if (time <= _prevTickEnd)
                    continue;
                if (first == 0)
                    first = time;
                taken.Add(procs);
            }

            _samples.Clear();
        }

        if (taken.Count == 0)
            return null;

        var spanMs = (Stopwatch.GetTimestamp() - first) * 1000.0 / Stopwatch.Frequency;
        var noDm = 0;
        var self = new Dictionary<DreamProc, int>();
        var inclusive = new Dictionary<DreamProc, int>();
        DreamProc[]? common = null;
        var commonLength = 0;
        foreach (var procs in taken) {
            if (procs == null) {
                noDm++;
                continue;
            }

            self[procs[0]] = self.GetValueOrDefault(procs[0]) + 1;
            // Root first, for the frames all samples share
            if (common == null) {
                common = procs;
                commonLength = procs.Length;
            } else {
                var n = 0;
                while (n < commonLength && n < procs.Length && procs[^(n + 1)] == common[^(n + 1)])
                    n++;
                commonLength = n;
            }

            var seen = new HashSet<DreamProc>();
            foreach (var proc in procs) {
                if (seen.Add(proc))
                    inclusive[proc] = inclusive.GetValueOrDefault(proc) + 1;
            }
        }

        var text = new StringBuilder();
        text.Append($"DM samples {taken.Count} in {spanMs:0} ms (every {IntervalMs} ms; fewer = GC or a starved thread), no DM {noDm}");
        if (common != null && commonLength > 0) {
            // The deepest frames all samples share, outer first
            text.Append(", all under ");
            var from = Math.Min(commonLength, 4);
            for (var k = 0; k < from; k++) // depth from the root: commonLength - from + k
                text.Append(k == 0 ? "" : " > ").Append(Name(common[^(commonLength - from + k + 1)]));
        }
        if (self.Count > 0) {
            text.Append("; self ");
            AppendTop(text, self, 3, null);
            text.Append("; in ");
            var shared = common == null ? null : new HashSet<DreamProc>(common[^commonLength..]);
            AppendTop(text, inclusive, 5, shared);
        }

        return text.ToString();
    }

    private void AppendTop(StringBuilder text, Dictionary<DreamProc, int> counts, int n, HashSet<DreamProc>? skip) {
        var first = true;
        foreach (var (proc, count) in counts.OrderByDescending(kv => kv.Value)) {
            if (skip?.Contains(proc) == true)
                continue;
            if (n-- <= 0)
                break;
            text.Append(first ? "" : ", ").Append(Name(proc)).Append(' ').Append(count);
            first = false;
        }
    }

    private string Name(DreamProc proc) {
        if (!_names.TryGetValue(proc, out var name))
            _names[proc] = name = proc.ToString();
        return name;
    }
}
