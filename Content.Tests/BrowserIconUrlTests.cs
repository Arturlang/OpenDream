using NUnit.Framework;
using OpenDreamClient.Interface.Controls;
using OpenDreamShared.Interface.DMF;

namespace Content.Tests;

/// <summary>LOG-4: faults found in the client log of a Bubberstation session</summary>
[TestFixture]
public sealed class BrowserIconUrlTests {
    private static readonly string[] States = ["syndbox+l", "syndbox", "two words"];
    private static bool Has(string name) => System.Array.IndexOf(States, name) >= 0;

    /// <summary>TGUI puts the state name in the URL as it is: '+' was read as a space, the image failed</summary>
    [Test]
    public void PlusInStateNameIsKept() {
        Assert.That(BrowserIconUrl.State("?state=syndbox+l&dir=2&movement=false&frame=1", Has), Is.EqualTo("syndbox+l"));
        Assert.That(BrowserIconUrl.State("?state=syndbox%2Bl&dir=2", Has), Is.EqualTo("syndbox+l"));
        Assert.That(BrowserIconUrl.State("?state=two+words", Has), Is.EqualTo("two words"));
        Assert.That(BrowserIconUrl.State("?state=two%20words", Has), Is.EqualTo("two words"));
        Assert.That(BrowserIconUrl.State("?state=none+here", Has), Is.EqualTo("none here"), "not found: as decoded");
        Assert.That(BrowserIconUrl.State("?dir=2", Has), Is.Null);
    }

    /// <summary>
    /// BYOND writes an anchor of none as -1,-1 (/tg/'s tooltip). After tg's winset anchor1=0,0 the anchor2 -1,-1 was
    /// taken as an anchor less than anchor1: a warning on each layout.
    /// </summary>
    [Test]
    public void AnchorMinusOneIsNone() {
        Assert.That(ControlWindow.AnchorOrNone(new DMFPropertyPos(-1, -1)), Is.Null);
        Assert.That(ControlWindow.AnchorOrNone(null), Is.Null);
        Assert.That(ControlWindow.AnchorOrNone(new DMFPropertyPos(0, 0)), Is.EqualTo(new DMFPropertyPos(0, 0)));
        Assert.That(ControlWindow.AnchorOrNone(new DMFPropertyPos(100, 50)), Is.EqualTo(new DMFPropertyPos(100, 50)));
    }
}
