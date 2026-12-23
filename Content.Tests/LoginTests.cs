using System;
using System.IO;
using System.Net;
using NUnit.Framework;
using OpenDreamRuntime;
using OpenDreamRuntime.Login;
using Robust.Shared.Network;

namespace Content.Tests;

/// <summary>Tests for password logins (auth.mode 3), see docs/password-login.md</summary>
[TestFixture]
public sealed class LoginTests {
    [Test]
    public void ProofIsForOneServerAndUser() {
        var server = LoginKey.Create().Public;
        var proof = NetLogin.DeriveProof("Bob Smith", "päss wörd", server);
        Assert.That(proof, Has.Length.EqualTo(NetLogin.ProofBytes));
        Assert.That(NetLogin.DeriveProof("bobsmith", "päss wörd", server), Is.EqualTo(proof), "ckey() takes both as one user");
        Assert.That(NetLogin.DeriveProof("Bob Smith", "pass word", server), Is.Not.EqualTo(proof));
        Assert.That(NetLogin.DeriveProof("Rob Smith", "päss wörd", server), Is.Not.EqualTo(proof));
        Assert.That(NetLogin.DeriveProof("Bob Smith", "päss wörd", LoginKey.Create().Public), Is.Not.EqualTo(proof));
    }

    [Test]
    public void HashChecks() {
        var proof = new byte[32];
        proof[5] = 7;
        var hash = LoginHash.Make(proof);
        Assert.That(hash, Does.StartWith("$argon2id$v=19$m=65536,t=3,p=1$"));
        Assert.That(LoginHash.Make(proof), Is.Not.EqualTo(hash), "each hash has its own salt");
        Assert.That(LoginHash.Verify(hash, proof));
        Assert.That(LoginHash.IsOld(hash), Is.False);
        Assert.That(LoginHash.Verify(hash, new byte[32]), Is.False);
        foreach (var bad in new[] { null, "", "secret", "$argon2id$", "$argon2id$v=19$m=65536,t=3,p=1$AAAA$AAAA" })
            Assert.That(LoginHash.Verify(bad, proof), Is.False, bad);
    }

    /// <summary>Proofs can contain null bytes, make sure they don't get cut off like a C string</summary>
    [Test]
    public void HashTakesAllBytes() {
        var a = new byte[32];
        var b = new byte[32];
        b[31] = 1;
        Assert.That(LoginHash.Verify(LoginHash.Make(a), b), Is.False);
    }

    [Test]
    public void KeyFileStays() {
        var path = Path.Combine(Path.GetTempPath(), $"od_login_{Guid.NewGuid():N}", "key.txt");
        try {
            var key = LoginKey.LoadOrCreate(path);
            Assert.That(LoginKey.LoadOrCreate(path).Public, Is.EqualTo(key.Public));
            var lines = File.ReadAllLines(path);
            (lines[1], lines[2]) = (lines[2], lines[1]);
            File.WriteAllLines(path, lines);
            Assert.That(() => LoginKey.LoadOrCreate(path), Throws.Exception, "a bad file is no reason for a new key");
            Assert.That(File.ReadAllLines(path), Is.EqualTo(lines));
        } finally {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Test]
    public void LimitCountsFailures() {
        var limiter = new LoginLimiter();
        var window = TimeSpan.FromSeconds(100);
        TimeSpan At(int s) => TimeSpan.FromSeconds(s);
        Assert.That(limiter.TryAdd("a", At(0), 2, window));
        Assert.That(limiter.TryAdd("a", At(1), 2, window));
        limiter.Forgive("a", At(1)); // Only forgives its own attempt, not the earlier failure
        Assert.That(limiter.TryAdd("a", At(2), 2, window));
        Assert.That(limiter.TryAdd("a", At(3), 2, window), Is.False);
        Assert.That(limiter.TryAdd("b", At(3), 2, window));
        Assert.That(limiter.TryAdd("a", At(101), 2, window), "the first one is old now");
    }

    [Test]
    public void SourceOfAddress() {
        Assert.That(LoginLimiter.Source(IPAddress.Parse("::ffff:10.0.0.7")), Is.EqualTo("10.0.0.7"));
        Assert.That(LoginLimiter.Source(IPAddress.Parse("2001:db8:1:2:3:4:5:6")), Is.EqualTo("2001:db8:1:2::/64"));
    }

    [Test]
    public void UserIdIsStable() {
        Assert.That(DreamManager.UserIdOfKey("alice"), Is.EqualTo(new NetUserId(Guid.Parse("3f042845-2bf2-8bba-ab28-14f677218f27"))));
        Assert.That(DreamManager.UserIdOfKey("alice"), Is.Not.EqualTo(DreamManager.UserIdOfKey("bob")));
    }

    [Test]
    public void UserNames() {
        foreach (var good in new[] { "Bob", "Bob Smith", "bob@example.org", "Zoë" })
            Assert.That(NetLogin.IsUserValid(good), good);
        foreach (var bad in new[] { "", "  ", "...", "Bob\nSmith", new string('a', NetLogin.MaxUserLength + 1) })
            Assert.That(NetLogin.IsUserValid(bad), Is.False, bad);
    }
}
