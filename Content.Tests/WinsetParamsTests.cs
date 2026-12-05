using System.Collections.Generic;
using NUnit.Framework;
using OpenDreamShared.Interface.DMF;
using Robust.Shared.IoC;
using Robust.Shared.Serialization.Manager;

namespace Content.Tests;

/// <summary>winset() params text, as the client reads it</summary>
[TestFixture]
public sealed class WinsetParamsTests : ContentUnitTest {
    [OneTimeSetUp]
    public void InitializeSerialization() {
        IoCManager.Resolve<ISerializationManager>().Initialize();
    }

    private static Dictionary<string, string> Read(string text) {
        var parser = new DMFParser(new DMFLexer(text, urlDecode: true), IoCManager.Resolve<ISerializationManager>());
        var attributes = parser.AttributesValues();
        Assert.That(parser.Errors, Is.Empty);
        return attributes;
    }

    /// <summary>
    /// winset() with a list gives list2params() text: "&" between params, as /tg/'s lobby_menu
    /// (winset(client, "lobby_menu", list("parent" = ..., "type" = "BROWSER", ...))).
    /// </summary>
    [Test]
    public void ListParamsSplitAtAmpersand() {
        var attributes = Read("parent=lobby_screen&type=BROWSER&pos=0%2c0&size=640x480&background-color=none");

        Assert.Multiple(() => {
            Assert.That(attributes["parent"], Is.EqualTo("lobby_screen"));
            Assert.That(attributes["type"], Is.EqualTo("BROWSER"));
            Assert.That(attributes["pos"], Is.EqualTo("0,0"));
            Assert.That(attributes["size"], Is.EqualTo("640x480"));
            Assert.That(attributes["background-color"], Is.EqualTo("none"));
        });
    }

    /// <summary>An encoded "&" (%26) and an "&" in quotes stay in the value.</summary>
    [Test]
    public void AmpersandInValueStays() {
        var attributes = Read("text=a%26b;title=\"c&d\"");

        Assert.Multiple(() => {
            Assert.That(attributes["text"], Is.EqualTo("a&b"));
            Assert.That(attributes["title"], Is.EqualTo("c&d"));
        });
    }
}
