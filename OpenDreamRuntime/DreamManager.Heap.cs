using System.Diagnostics;
using System.Runtime;
using OpenDreamShared;

namespace OpenDreamRuntime;

/// <summary>Memory the world doesn't use goes back to the system here, at times when nobody notices</summary>
public sealed partial class DreamManager {
    private const double Mb = 1024 * 1024;

    private readonly long _startTicks = Environment.TickCount64;
    private bool _compactHeapDone;
    private long _emptySince;
    private int _passesAtTrim;
    private long _committedAfterTrim;

    /// <summary>Not in full ticks, and less in ticks more than half full</summary>
    private void PackMemory() {
        var time = _config.GetCVar(OpenDreamCVars.MemoryPackTime);
        if (time <= 0 || WorldInstance.TickUsage > 90)
            return;

        if (WorldInstance.TickUsage > 50)
            time /= 4;
        else if (_connections.Count == 0)
            time *= 10;
        MemoryPacker.Work(TimeSpan.FromMicroseconds(time));
    }

    /// <summary>
    /// The runtime keeps most of what the heap grew to while the world was set up. While nobody is on, a stop of a few
    /// seconds hurts no one, so hand it back then: after start, and after the last player has left.
    /// </summary>
    private void TrimHeap() {
        if (_connections.Count > 0) {
            _emptySince = 0;
            return;
        }

        var now = Environment.TickCount64;
        if (_emptySince == 0)
            _emptySince = now;

        // After a pass of the packer, when there's something to give back
        if (now - _emptySince < 10_000 || MemoryPacker.Passes == _passesAtTrim || MemoryPacker.Working ||
            WorldInstance.TickUsage > 50 || !_config.GetCVar(OpenDreamCVars.TrimHeap))
            return;

        _passesAtTrim = MemoryPacker.Passes;
        if (GC.GetGCMemoryInfo(GCKind.Any).TotalCommittedBytes > _committedAfterTrim * 1.15)
            CompactHeap();
    }

    /// <summary>One such collection at a set time, players or not (opendream.compact_heap_after)</summary>
    private void MaybeCompactHeap() {
        if (_compactHeapDone)
            return;

        // Not latched off at zero: command line cvars aren't always there in the first tick
        var after = _config.GetCVar(OpenDreamCVars.CompactHeapAfter);
        if (after <= 0 || Environment.TickCount64 - _startTicks < after * 1000L)
            return;

        _compactHeapDone = true;
        CompactHeap();
    }

    /// <summary>Stops everything for as long as it takes</summary>
    private void CompactHeap() {
        _refManager.TrimTables();
        var before = Memory.ProcessMemory.Read();
        var committed = GC.GetGCMemoryInfo(GCKind.Any).TotalCommittedBytes;
        var watch = Stopwatch.StartNew();
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        watch.Stop();

        var info = GC.GetGCMemoryInfo(GCKind.Any);
        _committedAfterTrim = info.TotalCommittedBytes;
        var after = Memory.ProcessMemory.Read();
        _sawmill.Info(
            $"Gave unused memory back in {watch.Elapsed.TotalSeconds:0.0} s: heap {committed / Mb:0} -> {info.TotalCommittedBytes / Mb:0} MB " +
            $"({info.HeapSizeBytes / Mb:0} MB in use), process {before.Private / Mb:0} -> {after.Private / Mb:0} MB");
    }
}
