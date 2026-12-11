using NUnit.Framework;
using OpenDreamShared;

namespace Content.Tests;

public sealed partial class DMTests {
    /// <summary>opendream.tick_carry_over (not BYOND): a tick whose time is used ends; waiting procs go on next tick</summary>
    [Test]
    public void TickCarryOver() {
        _configManager.SetCVar(OpenDreamCVars.TickCarryOver, 70);
        try {
            TestFiles(System.IO.Path.Join("Sleeping", "tick_carry_over.dm"), DMTestFlags.NoError, -1);
        } finally {
            _configManager.SetCVar(OpenDreamCVars.TickCarryOver, 0);
        }
    }
}
