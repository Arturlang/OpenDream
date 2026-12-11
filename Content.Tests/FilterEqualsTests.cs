using NUnit.Framework;
using OpenDreamShared.Dream;

namespace Content.Tests;

/// <summary>
/// PERF-16: a colour filter compared with another (the filter shader lookup, each frame for each sprite with one)
/// allocated a boxed float for each of the matrix's 20 numbers.
/// </summary>
[TestFixture]
public sealed class FilterEqualsTests {
    private static DreamFilterColor Red() => new() {
        Color = new ColorMatrix(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0)
    };

    [Test]
    public void ColorFilterEqualsNeedsNoGarbage() {
        DreamFilter a = Red(), b = Red();
        Assert.That(a.Equals(b), Is.True);
        Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
        Assert.That(DreamFilter.SameValues(a, b), Is.True);
        DreamFilter other = Red() with { Space = 1 };
        Assert.That(a.Equals(other), Is.False);
        DreamFilter otherMatrix = Red() with { Color = ColorMatrix.Identity };
        Assert.That(a.Equals(otherMatrix), Is.False);

        // Warm up, then 1000 compares: before 1000 x (20 boxed floats + a FieldInfo array)
        a.Equals(b);
        var before = System.GC.GetAllocatedBytesForCurrentThread();
        var same = 0;
        for (var i = 0; i < 1000; i++) {
            if (a.Equals(b))
                same++;
        }

        var bytes = System.GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(same, Is.EqualTo(1000));
        Assert.That(bytes, Is.LessThan(1000), $"{bytes} bytes allocated by 1000 compares");
    }
}
