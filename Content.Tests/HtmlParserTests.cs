using NUnit.Framework;
using OpenDreamClient.Interface.Html;
using Robust.Shared.Utility;

namespace Content.Tests;

/// <summary>
/// LOG-4: game markup with tags closed in the wrong order (tg chat: a link closed after the span in it). The parser
/// stopped at the bad closing tag: the rest of the text was lost, and each message logged an error.
/// </summary>
[TestFixture]
public sealed class HtmlParserTests : ContentUnitTest {
    private static FormattedMessage Parse(string html) {
        var msg = new FormattedMessage();
        HtmlParser.Parse(html, msg);
        return msg;
    }

    [Test]
    public void TextAfterMisnestedTagsStays() {
        var msg = Parse("<a href='?x'><span class='name'>Bob</a></span> says, \"hi\"");
        Assert.That(msg.ToString(), Is.EqualTo("Bob says, \"hi\""));
    }

    [Test]
    public void OuterCloseClosesInnerTags() {
        var msg = Parse("<span class='a'><a href='?x'>link</span> after");
        Assert.That(msg.ToString(), Is.EqualTo("link after"));
        Assert.That(msg.ToMarkup(), Does.Not.Contain("after[/"), "after is outside both tags");
    }

    [Test]
    public void StrayAndVoidClosesAreIgnored() {
        Assert.That(Parse("one</font> two</br> three").ToString(), Is.EqualTo("one two three"));
        Assert.That(Parse("<b>x</i>y</b>z").ToString(), Is.EqualTo("xyz"));
    }
}
