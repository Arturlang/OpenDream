namespace OpenDreamClient.StockEngine;

/// <summary>The fork's frame dip recorder (Robust.Shared.Timing.LoopStats): off here, nothing is recorded</summary>
public static class LoopStats {
    public static bool DipOn => false;

    public static long ThreadAllocatedBytes => 0;

    public static void DipAdd(string name, long value) { }

    public static void DipAddTicks(string name, long ticks) { }
}
