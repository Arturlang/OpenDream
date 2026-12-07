using NUnit.Framework;
using OpenDreamRuntime;
using Robust.Shared.Maths;

namespace Content.Tests;

/// <summary>browse() options text, as the server reads it</summary>
[TestFixture]
public sealed class BrowseOptionsTests {
    /// <summary>
    /// MISC-22: TGMC multiplies the size by the client's window_scaling ("size=712.5x975"). This threw, so
    /// View Variables and the player panel did not open for players with display scaling.
    /// Fractions are cut off, as winset() sizes are read.
    /// </summary>
    [Test]
    public void FractionalSize() {
        var msg = DreamConnection.ParseBrowseOptions("window=variables123;size=712.5x975.75");
        Assert.That(msg.Window, Is.EqualTo("variables123"));
        Assert.That(msg.Size, Is.EqualTo(new Vector2i(712, 975)));
    }

    [Test]
    public void BadOptionsKeepDefaults() {
        var msg = DreamConnection.ParseBrowseOptions("size=abcx;novalue;window=w");
        Assert.That(msg.Size, Is.EqualTo(new Vector2i(400, 400)));
        Assert.That(msg.Window, Is.EqualTo("w"));
    }
}
