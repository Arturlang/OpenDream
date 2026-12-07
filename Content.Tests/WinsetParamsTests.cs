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

    /// <summary>TGMC's Tab macro: "input.focus=true?map.focus=true:input.focus=true" (T69)</summary>
    [Test]
    public void TernaryWinset() {
        var parser = new DMFParser(new DMFLexer("input.focus=true?map.focus=true:input.focus=true"), IoCManager.Resolve<ISerializationManager>());
        var winSets = parser.GlobalWinSet();
        Assert.That(parser.Errors, Is.Empty);
        Assert.That(winSets, Has.Count.EqualTo(1));
        var w = winSets[0];
        Assert.Multiple(() => {
            Assert.That((w.Element, w.Attribute, w.Value), Is.EqualTo(("input", "focus", "true")));
            Assert.That(w.TrueStatements, Has.Count.EqualTo(1));
            Assert.That((w.TrueStatements![0].Element, w.TrueStatements[0].Attribute, w.TrueStatements[0].Value), Is.EqualTo(("map", "focus", "true")));
            Assert.That(w.FalseStatements, Has.Count.EqualTo(1));
            Assert.That((w.FalseStatements![0].Element, w.FalseStatements[0].Attribute, w.FalseStatements[0].Value), Is.EqualTo(("input", "focus", "true")));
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
