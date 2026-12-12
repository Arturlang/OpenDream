using System;
using NUnit.Framework;
using Robust.Server;

namespace Content.Tests;

/// <summary>The health and slow tick lines' memory load is the machine's, also under a GC heap hard limit</summary>
[TestFixture]
public sealed class MachineMemoryTests {
    [Test]
    public void LoadUnderHeapLimitIsTheMachines() {
        const long physical = 32L << 30;
        // Machine at 92 %, heap limit 20 % of it: the GC's ratio was 460 %
        Assert.That(MachineMemory.LoadPercent((long)(physical * 0.92), physical / 5, physical), Is.EqualTo(92).Within(0.01));
        Assert.That(MachineMemory.LoadPercent((long)(physical * 0.5), physical, 0), Is.EqualTo(50).Within(0.01));
    }

    [Test]
    public void PhysicalMemoryIsKnown() {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            Assert.Ignore("Windows and Linux only");

        var info = GC.GetGCMemoryInfo();
        Assert.That(MachineMemory.TotalBytes(), Is.GreaterThanOrEqualTo(info.TotalAvailableMemoryBytes * 0.9));
        Assert.That(MachineMemory.LoadPercent(info), Is.InRange(0, 100));
    }
}
