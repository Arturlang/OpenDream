using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime;

/// <summary>
/// For slow ticks (engine server.slow_tick_ms; StallLog): while the game thread has not ended a tick for 1.5 tick
/// periods, another thread looks at the DM procs it runs every 10 ms. Idle otherwise. A GC stops this thread too:
/// samples that did not come are GC or a starved thread.
/// </summary>
public sealed class StallSampler {
    public const int IntervalMs = 10;

    /// <summary>One sample: the game thread's DM frames, innermost first; null when no DM ran</summary>
    public sealed record Samples(List<(DreamProc Proc, int Pc)[]?> Stacks, double SpanMs);

    private Stack<DreamThread>? _gameThreadStack;
    private long _lastTickEnd, _prevTickEnd, _period;
    private readonly List<(long Time, (DreamProc, int)[]? Frames)> _samples = new();
    private readonly List<(DreamProc, int)> _scratch = new();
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

    private static readonly ManualResetEventSlim NotHeld = new(true);

    /// <summary>
    /// The debugger holds the world stopped (true) or lets it go on: a stop is no stall, so no samples, and this
    /// thread waits with no wakeups. It woke each 10 ms through a stop and took a sample each time.
    /// </summary>
    public static void Hold(bool held) {
        if (held)
            NotHeld.Reset();
        else
            NotHeld.Set();
    }

    private void Run() {
        while (true) {
            NotHeld.Wait();
            var last = Volatile.Read(ref _lastTickEnd);
            var now = Stopwatch.GetTimestamp();
            // Ticks on time: sleep till a stall could begin (1.5 periods after the last tick end), not each 10 ms
            var due = last + _period * 3 / 2 - now;
            if (last == 0 || due > 0) {
                var ms = last == 0 ? 100 : (int)(due * 1000 / Stopwatch.Frequency);
                Thread.Sleep(Math.Clamp(ms, 1, 1000));
                continue;
            }

            (DreamProc, int)[]? frames = null;
            try {
                _scratch.Clear();
                if (_gameThreadStack!.TryPeek(out var thread))
                    thread.CopyFramesRacy(_scratch);
                if (_scratch.Count > 0)
                    frames = _scratch.ToArray();
            } catch (Exception) {
                Thread.Sleep(IntervalMs); // The stack changed under us
                continue;
            }

            lock (_samples) {
                if (_samples.Count < 2000)
                    _samples.Add((now, frames));
            }

            Thread.Sleep(IntervalMs);
        }
    }

    /// <summary>The samples of the stall that ended with this tick; forgets all samples. Null if none.</summary>
    public Samples? Take() {
        var stacks = new List<(DreamProc, int)[]?>();
        long first = 0;
        lock (_samples) {
            if (_samples.Count == 0)
                return null;

            foreach (var (time, frames) in _samples) {
                if (time <= _prevTickEnd)
                    continue;
                if (first == 0)
                    first = time;
                stacks.Add(frames);
            }

            _samples.Clear();
        }

        if (stacks.Count == 0)
            return null;
        return new Samples(stacks, (Stopwatch.GetTimestamp() - first) * 1000.0 / Stopwatch.Frequency);
    }

    /// <summary>One line: the frames all samples share, the top self procs and the top procs under them</summary>
    public string Summary(Samples samples) {
        var noDm = 0;
        var self = new Dictionary<DreamProc, int>();
        var inclusive = new Dictionary<DreamProc, int>();
        (DreamProc Proc, int)[]? common = null;
        var commonLength = 0;
        foreach (var frames in samples.Stacks) {
            if (frames == null) {
                noDm++;
                continue;
            }

            self[frames[0].Proc] = self.GetValueOrDefault(frames[0].Proc) + 1;
            // Root first, for the frames all samples share
            if (common == null) {
                common = frames;
                commonLength = frames.Length;
            } else {
                var n = 0;
                while (n < commonLength && n < frames.Length && frames[^(n + 1)].Proc == common[^(n + 1)].Proc)
                    n++;
                commonLength = n;
            }

            var seen = new HashSet<DreamProc>();
            foreach (var (proc, _) in frames) {
                if (seen.Add(proc))
                    inclusive[proc] = inclusive.GetValueOrDefault(proc) + 1;
            }
        }

        var text = new StringBuilder();
        text.Append($"DM samples {samples.Stacks.Count} in {samples.SpanMs:0} ms (every {IntervalMs} ms; fewer = GC or a starved thread), no DM {noDm}");
        if (common != null && commonLength > 0) {
            // The deepest frames all samples share, outer first
            text.Append(", all under ");
            var from = Math.Min(commonLength, 4);
            for (var k = 0; k < from; k++) // depth from the root: commonLength - from + k
                text.Append(k == 0 ? "" : " > ").Append(Name(common[^(commonLength - from + k + 1)].Proc));
        }

        if (self.Count > 0) {
            text.Append("; self ");
            AppendTop(text, self, 3, null);
            var shared = common == null ? null : new HashSet<DreamProc>(common[^commonLength..].Select(f => f.Proc));
            if (inclusive.Keys.Any(p => shared?.Contains(p) != true)) {
                text.Append("; in ");
                AppendTop(text, inclusive, 5, shared);
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// For the stall file: the MC subsystem that ran (the deepest /datum/controller/subsystem/... fire() frame of the
    /// most samples), and each distinct stack (root first, "proc (file:line)"), most samples first, at most maxStacks.
    /// </summary>
    public (string? Subsystem, List<(int Count, string Stack)> Stacks) Full(Samples samples, int maxStacks) {
        var subsystems = new Dictionary<string, int>();
        var stacks = new Dictionary<string, int>();
        var text = new StringBuilder();
        foreach (var frames in samples.Stacks) {
            if (frames == null) {
                stacks["(no DM: engine work or GC)"] = stacks.GetValueOrDefault("(no DM: engine work or GC)") + 1;
                continue;
            }

            text.Clear();
            string? subsystem = null;
            for (var i = frames.Length - 1; i >= 0; i--) {
                var (proc, pc) = frames[i];
                if (proc.Name == "fire" && proc.OwningType.Path.StartsWith("/datum/controller/subsystem/"))
                    subsystem = proc.OwningType.Path;
                text.Append(i == frames.Length - 1 ? "" : " > ").Append(Name(proc));
                if (proc is DMProc dmProc && pc > 0) {
                    var (file, line) = dmProc.GetSourceAtOffset(pc - 1);
                    text.Append(" (").Append(file).Append(':').Append(line).Append(')');
                }
            }

            if (subsystem != null)
                subsystems[subsystem] = subsystems.GetValueOrDefault(subsystem) + 1;
            var key = text.ToString();
            stacks[key] = stacks.GetValueOrDefault(key) + 1;
        }

        var top = subsystems.Count > 0 ? subsystems.MaxBy(kv => kv.Value).Key : null;
        return (top, stacks.OrderByDescending(kv => kv.Value).Take(maxStacks).Select(kv => (kv.Value, kv.Key)).ToList());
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
