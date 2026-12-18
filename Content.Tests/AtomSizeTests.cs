using System;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenDreamRuntime.Objects.Types;

namespace Content.Tests;

/// <summary>
/// PERF-48: a /tg/ map holds 845k turfs and 227k movables. Underlays, filters, vis_locs, vis holders and the engine
/// light are on few of them: they wait in a holder made on first use, not on each atom.
/// </summary>
[TestFixture]
public sealed class AtomSizeTests {
    private static long InstanceBytes(Type type) {
        RuntimeHelpers.GetUninitializedObject(type);
        var before = GC.GetAllocatedBytesForCurrentThread();
        RuntimeHelpers.GetUninitializedObject(type);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Test]
    public void TurfIsSmall() {
        var bytes = InstanceBytes(typeof(DreamObjectTurf));
        TestContext.Out.WriteLine($"turf: {bytes} bytes");
        // 176 with the rare fields on the atom (Tools build)
        Assert.That(bytes, Is.LessThanOrEqualTo(128));
    }

    [Test]
    public void MovableIsSmall() {
        var bytes = InstanceBytes(typeof(DreamObjectMovable));
        TestContext.Out.WriteLine($"movable: {bytes} bytes");
        // 368 with the rare fields on the atom (Tools build)
        Assert.That(bytes, Is.LessThanOrEqualTo(320));
    }
}
