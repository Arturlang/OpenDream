using System.Collections.Generic;
using NUnit.Framework;
using OpenDreamRuntime;

namespace Content.Tests;

public sealed partial class DMTests {
    /// <summary>world.Reboot(reason): /world/Reboot gets the reason, and ..() hands it to the reboot (null is 0)</summary>
    [Test]
    public void WorldRebootReason() {
        var reasons = new List<int>();
        ServerRebooter.TestReboot = reasons.Add;
        try {
            TestFiles(System.IO.Path.Join("Builtins", "world_reboot_reason.dm"), DMTestFlags.NoError, -1);
        } finally {
            ServerRebooter.TestReboot = null;
        }

        Assert.That(reasons, Is.EqualTo(new[] { 0, 1, 2, 3 }));
    }
}
