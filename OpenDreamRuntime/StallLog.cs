using System.Diagnostics;
using System.IO;
using System.Text;
using OpenDreamShared;
using Robust.Server;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Network;

namespace OpenDreamRuntime;

/// <summary>
/// Server diagnostics from each engine tick (IBaseServer.TickTimes), PERF-12:
/// every slow tick into a stall file of its own (opendream.stall_log), and a health line in the server log each
/// minute (opendream.health_log_secs). A normal tick only stores two numbers.
/// </summary>
public sealed class StallLog {
    private readonly IConfigurationManager _config;
    private readonly IPlayerManager _players;
    private readonly IEntityManager _entities;
    private readonly IServerNetManager _net;
    private readonly StallSampler _sampler;
    private readonly Func<string> _dmParts;
    private readonly Func<int> _appearances;
    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.health");

    // Health: this interval's ticks
    private readonly List<float> _work = new(2048), _loops = new(2048);
    private int _slow, _gc0, _gc1, _gc2;
    private double _pause;
    private long _intervalStart = Stopwatch.GetTimestamp(), _sentAtStart = -1;

    // Stall file
    private StreamWriter? _file;
    private bool _fileFailed;
    private string? _summary;

    /// <summary>The last big events (join, map size, GC), for the stall file. Any thread.</summary>
    private readonly Queue<(DateTime Time, string Text)> _events = new();

    public StallLog(IConfigurationManager config, IPlayerManager players, IEntityManager entities, IServerNetManager net,
        StallSampler sampler, Func<string> dmParts, Func<int> appearances) {
        _config = config;
        _players = players;
        _entities = entities;
        _net = net;
        _sampler = sampler;
        _dmParts = dmParts;
        _appearances = appearances;
    }

    /// <summary>The stall file, once written; null before the first slow tick</summary>
    public string? FilePath { get; private set; }

    public void Event(string text) {
        lock (_events) {
            _events.Enqueue((DateTime.Now, text));
            while (_events.Count > 20)
                _events.Dequeue();
        }
    }

    /// <summary>The engine's slow tick line asks for content's part: the summary made for this tick</summary>
    public string? TakeSummary() {
        var summary = _summary;
        _summary = null;
        return summary;
    }

    public void OnTick(ServerTickTimes times) {
        var start = Stopwatch.GetTimestamp();
        if (Map.GridProbe.On) {
            Map.GridProbe.Tick(times.Tick, times.WorkMs, times.InputMs, times.EngineMs, times.ContentMs, times.StateMs,
                times.FlushMs, _net.Statistics.SentBytes);
        }

        _work.Add((float)times.WorkMs);
        _loops.Add((float)times.SinceLastMs);
        _gc0 += times.Gc0;
        _gc1 += times.Gc1;
        _gc2 += times.Gc2;
        _pause += times.GcPauseMs;
        if (times.Slow) {
            _slow++;
            OnSlowTick(times);
        }

        var seconds = _config.GetCVar(OpenDreamCVars.HealthLogSeconds);
        var now = Stopwatch.GetTimestamp();
        var elapsed = (now - _intervalStart) / (double)Stopwatch.Frequency;
        if (_sentAtStart < 0) {
            _sentAtStart = _net.Statistics.SentBytes;
        } else if (seconds > 0 && elapsed >= seconds) {
            WriteHealth(elapsed);
            return;
        } else if (seconds <= 0 && _work.Count > 4096) {
            ResetInterval();
            return;
        }

        // What this costs a normal tick, for the health line
        if (!times.Slow) {
            _ownTicks += now - start;
            _ownCount++;
        }
    }

    private long _ownTicks;
    private int _ownCount;

    private void OnSlowTick(ServerTickTimes times) {
        var samples = _sampler.Take();
        _summary = $"DM tick {_dmParts()}" + (samples != null ? "; " + _sampler.Summary(samples) : "");
        if (!_config.GetCVar(OpenDreamCVars.StallLog) || _fileFailed)
            return;

        try {
            var text = new StringBuilder();
            var info = GC.GetGCMemoryInfo(GCKind.Any);
            var load = Robust.Server.MachineMemory.LoadPercent(info);
            text.Append($"=== {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} tick {times.Tick}: {times.SinceLastMs:0} ms since the last tick, " +
                        $"work {times.WorkMs:0} ms (input {times.InputMs:0}, engine {times.EngineMs:0}, content {times.ContentMs:0} " +
                        $"[{_dmParts()}], game state {times.StateMs:0}, flush {times.FlushMs:0}); behind {times.BehindMs:0} ms\n");
            text.Append($"GC since the last tick: +{times.Gc0}/+{times.Gc1}/+{times.Gc2}, pause {times.GcPauseMs:0} ms; " +
                        $"heap {GC.GetTotalMemory(false) / 1048576} MB, committed {info.TotalCommittedBytes / 1048576} MB, " +
                        $"memory load {load:0} % at the last GC\n");
            string? subsystem = null;
            List<(int Count, string Stack)>? stacks = null;
            if (samples != null)
                (subsystem, stacks) = _sampler.Full(samples, 8);
            text.Append($"players {_players.PlayerCount}; subsystem {subsystem ?? "-"}\n");
            text.Append("events in the minute before:");
            var any = false;
            lock (_events) {
                foreach (var (time, what) in _events) {
                    if ((DateTime.Now - time).TotalSeconds > 60)
                        continue;
                    text.Append($" {time:HH:mm:ss} {what};");
                    any = true;
                }
            }

            text.Append(any ? "\n" : " none\n");
            if (samples != null) {
                text.Append(_sampler.Summary(samples)).Append('\n');
                foreach (var (count, stack) in stacks!)
                    text.Append($"  {count,4}x  {stack}\n");
            } else {
                text.Append("no DM samples (the stall was outside DM, or shorter than 1.5 ticks plus 10 ms)\n");
            }

            if (_file == null) {
                var dir = _config.GetCVar(OpenDreamCVars.StallLogDir);
                if (dir.Length == 0) {
                    dir = _config.GetCVar(Robust.Shared.CVars.LogPath);
                    if (!Path.IsPathRooted(dir))
                        dir = Path.Combine(AppContext.BaseDirectory, dir);
                }

                Directory.CreateDirectory(dir);
                FilePath = Path.Combine(dir, $"stalls_{DateTime.Now:yyyy-MM-dd-'T'HH-mm-ss}.txt");
                _file = new StreamWriter(new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.UTF8) { AutoFlush = true };
                Logger.GetSawmill("opendream").Info($"Slow ticks go to {FilePath}");
            }

            _file.Write(text.ToString());
        } catch (Exception e) {
            _fileFailed = true;
            Logger.GetSawmill("opendream").Error($"Stall file failed, off for this run: {e.Message}");
        }
    }

    private void WriteHealth(double elapsed) {
        _work.Sort();
        _loops.Sort();
        float At(List<float> sorted, double q) => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * q))];
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        var load = Robust.Server.MachineMemory.LoadPercent(info);
        var sent = _net.Statistics.SentBytes;
        var icons = Resources.IconResource.Counters;
        _sawmill.Info($"Health {elapsed:0} s: ticks {_work.Count}, work ms median {At(_work, 0.5):0.0} p99 {At(_work, 0.99):0.0} " +
                      $"max {At(_work, 1):0.0}, loop max {At(_loops, 1):0} ms, slow {_slow}; GC +{_gc0}/+{_gc1}/+{_gc2} pause {_pause:0} ms; " +
                      $"heap {GC.GetTotalMemory(false) / 1048576} MB, committed {info.TotalCommittedBytes / 1048576} MB, memory load {load:0} %; " +
                      $"entities {_entities.EntityCount}, appearances {_appearances()}, players {_players.PlayerCount}, " +
                      $"sent {(sent - _sentAtStart) / 1024.0 / elapsed:0} KB/s, entities re-sent {Robust.Server.GameStates.PvsResends.Served}; " +
                      $"icons decoded {icons.Decodes} (again {icons.Again}), held {icons.HeldBytes / 1048576} MB; this log {_ownTicks * 1e6 / Stopwatch.Frequency / Math.Max(_ownCount, 1):0.00} us a tick");
        _sentAtStart = sent;
        ResetInterval();
    }

    private void ResetInterval() {
        _work.Clear();
        _loops.Clear();
        _slow = _gc0 = _gc1 = _gc2 = 0;
        _pause = 0;
        _ownTicks = 0;
        _ownCount = 0;
        _intervalStart = Stopwatch.GetTimestamp();
    }
}
