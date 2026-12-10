using System.Text;
using NUnit.Framework;
using OpenDreamRuntime.Procs;

namespace Content.Tests;

[TestFixture]
public sealed class NullProcStateTests {
    /// <summary>
    /// TG-26: a stack trace through an empty proc's state threw NotImplementedException inside the error handler.
    /// On /tg/ (init with a client joining) that stopped the game loop's tick each time: the round never started.
    /// </summary>
    [Test]
    public void StackFrameDoesNotThrow() {
        var builder = new StringBuilder();
        Assert.DoesNotThrow(() => new NullProcState().AppendStackFrame(builder));
        Assert.That(builder.ToString(), Is.EqualTo("<empty proc>"));
    }
}
