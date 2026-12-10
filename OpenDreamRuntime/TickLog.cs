using System.Diagnostics;
using System.IO;
using System.Text;

namespace OpenDreamRuntime;

/// <summary>A line a tick for measurements (opendream.tick_log): times of the tick's parts, GC and allocation</summary>
public sealed class TickLog {
    private StreamWriter? _writer;
    private string _path = string.Empty;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _lastEnd, _start, _mark;
    private int _gc0, _gc1, _gc2;
    private TimeSpan _pause;
    private long _alloc;
    private double _lastFlush;
    private readonly StringBuilder _parts = new();

    public bool On => _writer != null;

    public void Open(string path) {
        if (path == _path)
            return;

        _writer?.Dispose();
        _writer = null;
        _path = path;
        if (path.Length == 0)
            return;

        _writer = new StreamWriter(path, false, Encoding.UTF8);
        _writer.WriteLine("t_s\tgap_ms\ttick_ms\tparts\tgc0\tgc1\tgc2\tpause_ms\talloc_kb");
        _gc0 = GC.CollectionCount(0);
        _gc1 = GC.CollectionCount(1);
        _gc2 = GC.CollectionCount(2);
        _pause = GC.GetTotalPauseDuration();
        _alloc = GC.GetTotalAllocatedBytes();
        _lastEnd = _clock.ElapsedTicks;
    }

    public void Begin() {
        _start = _mark = _clock.ElapsedTicks;
        _parts.Clear();
        _partCount = 0;
    }

    // The parts of the last tick, kept with the log off too (slow tick line: LastParts)
    private readonly string[] _partNames = new string[8];
    private readonly double[] _partMs = new double[8];
    private int _partCount;

    /// <summary>Time since the last mark goes to this part</summary>
    public void Part(string name) {
        var now = _clock.ElapsedTicks;
        var ms = Ms(now - _mark);
        if (_partCount < _partNames.Length) {
            _partNames[_partCount] = name;
            _partMs[_partCount++] = ms;
        }

        if (_writer != null)
            _parts.Append(name).Append('=').Append(ms.ToString("0.00")).Append(' ');
        _mark = now;
    }

    /// <summary>The parts of the last tick, as "name ms" text</summary>
    public string LastParts() {
        var text = new StringBuilder();
        for (var i = 0; i < _partCount; i++)
            text.Append(i == 0 ? "" : ", ").Append(_partNames[i]).Append(' ').Append(_partMs[i].ToString("0"));
        return text.ToString();
    }

    public void Note(string name, long value) {
        if (_writer != null)
            _parts.Append(name).Append('=').Append(value).Append(' ');
    }

    public void End() {
        if (_writer == null)
            return;

        var now = _clock.ElapsedTicks;
        int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
        var pause = GC.GetTotalPauseDuration();
        var alloc = GC.GetTotalAllocatedBytes();
        _writer.Write(_clock.Elapsed.TotalSeconds.ToString("0.000"));
        _writer.Write('\t');
        _writer.Write(Ms(_start - _lastEnd).ToString("0.00"));
        _writer.Write('\t');
        _writer.Write(Ms(now - _start).ToString("0.00"));
        _writer.Write('\t');
        _writer.Write(_parts.ToString().TrimEnd());
        _writer.Write('\t');
        _writer.Write(gc0 - _gc0);
        _writer.Write('\t');
        _writer.Write(gc1 - _gc1);
        _writer.Write('\t');
        _writer.Write(gc2 - _gc2);
        _writer.Write('\t');
        _writer.Write((pause - _pause).TotalMilliseconds.ToString("0.00"));
        _writer.Write('\t');
        _writer.WriteLine((alloc - _alloc) / 1024);
        (_gc0, _gc1, _gc2, _pause, _alloc, _lastEnd) = (gc0, gc1, gc2, pause, alloc, now);
        if (_clock.Elapsed.TotalSeconds - _lastFlush > 1) {
            _lastFlush = _clock.Elapsed.TotalSeconds;
            _writer.Flush();
        }
    }

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
}
