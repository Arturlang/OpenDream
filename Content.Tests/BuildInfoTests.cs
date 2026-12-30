using NUnit.Framework;
using OpenDreamShared;

namespace Content.Tests;

/// <summary>Version texts and the build check for joining clients</summary>
[TestFixture]
public sealed class BuildInfoTests {
    [Test]
    public void Built() {
        Assert.That(BuildInfo.Version, Does.Match(@"^(\d+\.\d+\.\d+(\+\d+\.g[0-9a-f]+(\.dirty)?|\+dirty)?|unknown)$"));
        Assert.That(BuildInfo.Commit, Does.Match(@"^([0-9a-f]{8}|unknown)\+?$"));
    }

    [TestCase("0.13.0", "3240248b", "0.13.0")]
    [TestCase("0.12.0+112.g3240248b", "3240248b", "0.12.0+112.g3240248b")]
    [TestCase("unknown", "3240248b+", "commit 3240248b+")]
    [TestCase("unknown", "unknown", "unknown version")]
    public void Name(string version, string commit, string name) {
        Assert.That(BuildInfo.NameOf(version, commit), Is.EqualTo(name));
        Assert.That(BuildInfo.HandshakeName(BuildInfo.Handshake(name, "AB12")), Is.EqualTo(name));
    }

    [Test]
    public void RefusesOtherTypes() {
        string? From(string name, string types) => BuildInfo.Refusal("0.13.0", "AA", BuildInfo.Handshake(name, types));

        Assert.That(From("0.13.0", "AA"), Is.Null);
        Assert.That(From("0.12.0", "AA"), Is.Null, "another version that reads the same states");
        Assert.That(From("0.12.0", "BB"), Is.EqualTo(
            "This server runs OpenDream 0.13.0, your client is 0.12.0. You need the same version as the server to join."));
        Assert.That(From("0.13.0", "BB"), Is.EqualTo(
            "This server runs OpenDream 0.13.0, but your client is a different build of it. You need the same build to join."));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("0.12.0")]
    [TestCase("|BB")]
    [TestCase("[color=red]|BB")]
    [TestCase("0.12.0\n[INFO] fake line|BB")]
    public void UnknownHandshakeIsLetIn(string? handshake) {
        Assert.That(BuildInfo.HandshakeName(handshake), Is.Null);
        Assert.That(BuildInfo.Refusal("0.13.0", "AA", handshake), Is.Null);
    }
}
