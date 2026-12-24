using NUnit.Framework;
using OpenDreamShared.Dream;

namespace Content.Tests;

/// <summary>How a flying grid looks at a height (GridHeight)</summary>
[TestFixture]
public sealed class GridHeightTests {
    [Test]
    public void GrowsToTheTopScale() {
        var height = GridHeight.Ground with { TopScale = 1.5f };
        Assert.That(height.ScaleAt(0), Is.EqualTo(1));
        Assert.That(height.ScaleAt(0.5f), Is.EqualTo(1.25f).Within(1e-6));
        Assert.That(height.ScaleAt(1), Is.EqualTo(1.5f).Within(1e-6));
        Assert.That(height.ScaleAt(3), Is.EqualTo(1.5f).Within(1e-6));
    }

    [Test]
    public void FadesNearTheTopOnly() {
        var height = GridHeight.Ground with { FadeFrom = 0.8f };
        Assert.That(height.AlphaAt(0), Is.EqualTo(1));
        Assert.That(height.AlphaAt(0.8f), Is.EqualTo(1).Within(1e-5));
        Assert.That(height.AlphaAt(0.9f), Is.EqualTo(0.5f).Within(1e-5));
        Assert.That(height.AlphaAt(1), Is.EqualTo(0));
        Assert.That((height with { FadeFrom = 1 }).AlphaAt(1), Is.EqualTo(1));
    }
}
