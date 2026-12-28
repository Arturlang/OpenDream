using NUnit.Framework;

namespace Content.Tests;

public sealed partial class DMTests {
    /// <summary>world.map_cpu is the time spent sending the map, as a percentage of a tick</summary>
    [Test]
    public void MapCpu() {
        TestFiles(System.IO.Path.Join("Sleeping", "New.dm"), DMTestFlags.NoError, -1);
        var world = _dreamMan.WorldInstance;
        for (var i = 0; i < 16; i++)
            world.RecordMapUsage(i % 2 == 0 ? 0 : 10);

        var tickMs = 100 * world.GetVariable("tick_lag").MustGetValueAsFloat();
        Assert.That(world.GetVariable("map_cpu").MustGetValueAsFloat(), Is.EqualTo(5 / tickMs * 100).Within(0.01));
    }
}
