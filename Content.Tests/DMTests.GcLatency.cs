using System.Runtime;
using NUnit.Framework;
using OpenDreamShared;

namespace Content.Tests;

public sealed partial class DMTests {
    /// <summary>opendream.gc_latency (not BYOND) sets the runtime's GC latency mode once the world runs</summary>
    [Test]
    public void GcLatencyCvarSetsMode() {
        var before = GCSettings.LatencyMode;
        var want = before == GCLatencyMode.Batch ? GCLatencyMode.Interactive : GCLatencyMode.Batch;
        try {
            TestFiles(System.IO.Path.Join("Sleeping", "New.dm"), DMTestFlags.NoError, -1);
            _configManager.SetCVar(OpenDreamCVars.GcLatency, want.ToString());
            Assert.That(GCSettings.LatencyMode, Is.EqualTo(want));
        } finally {
            _configManager.SetCVar(OpenDreamCVars.GcLatency, string.Empty);
            GCSettings.LatencyMode = before;
        }
    }
}
