using NUnit.Framework;
using OpenDreamShared.Rendering;

namespace Content.Tests;

/// <summary>Engine light animation (od_light_anim): the factor on a light's power the client works out each frame</summary>
[TestFixture]
public sealed class LightAnimTests {
    [Test]
    public void KindsByName() {
        Assert.That(LightAnim.KindOf("pulse"), Is.EqualTo(LightAnim.Pulse));
        Assert.That(LightAnim.KindOf("FIRE"), Is.EqualTo(LightAnim.Fire));
        Assert.That(LightAnim.KindOf(null), Is.EqualTo(LightAnim.None));
        Assert.That(LightAnim.KindOf("glow"), Is.EqualTo(LightAnim.None));
    }

    [Test]
    public void PulseGoesFromFullToDepth() {
        Assert.That(LightAnim.Factor(LightAnim.Pulse, 1, 0.8f, 0, 0, 1), Is.EqualTo(1f).Within(1e-5));
        Assert.That(LightAnim.Factor(LightAnim.Pulse, 1, 0.8f, 0, 0.5, 1), Is.EqualTo(0.2f).Within(1e-5));
        Assert.That(LightAnim.Factor(LightAnim.Pulse, 2, 0.8f, 0, 0.25, 1), Is.EqualTo(0.2f).Within(1e-5));
        Assert.That(LightAnim.Factor(LightAnim.Pulse, 1, 0.8f, 0.5f, 0, 1), Is.EqualTo(0.2f).Within(1e-5));
    }

    [Test]
    public void EveryKindStaysInRangeAndChanges() {
        foreach (var kind in new[] { LightAnim.Flicker, LightAnim.Pulse, LightAnim.Failing, LightAnim.Fire }) {
            float lo = 1, hi = 0;
            for (var i = 0; i < 2000; i++) {
                var f = LightAnim.Factor(kind, 1, 0.6f, 0, i / 60.0, 42);
                Assert.That(f, Is.InRange(0.4f - 1e-5f, 1f + 1e-5f), $"kind {kind}");
                lo = System.Math.Min(lo, f);
                hi = System.Math.Max(hi, f);
            }

            Assert.That(hi - lo, Is.GreaterThan(0.2f), $"kind {kind} hardly changes");
        }
    }

    [Test]
    public void NoAnimationOrNoDepthIsSteady() {
        Assert.That(LightAnim.Factor(LightAnim.None, 1, 0.8f, 0, 0.37, 1), Is.EqualTo(1f));
        Assert.That(LightAnim.Factor(LightAnim.Flicker, 1, 0, 0, 0.37, 1), Is.EqualTo(1f));
    }
}
