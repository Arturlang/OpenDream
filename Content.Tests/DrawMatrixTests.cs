using System;
using System.Numerics;
using NUnit.Framework;
using OpenDreamClient.Rendering;
using Robust.Shared.Maths;

namespace Content.Tests;

[TestFixture]
public sealed class DrawMatrixTests {
    private static readonly Matrix3x2 Flip = Matrix3x2.Identity with { M22 = -1 };

    private static Matrix3x2 InFull(Matrix3x2 linear, Vector2 place, Vector2 centre, Vector2i target) =>
        Matrix3x2.CreateTranslation(-centre) * linear * Matrix3x2.CreateTranslation(centre) *
        (Flip * Matrix3x2.CreateTranslation(place.X, target.Y - place.Y));

    // The shortcut for untransformed sprites has to give the exact same floats
    [Test]
    public void UprightIsTheProductInFull() {
        var random = new Random(1);
        for (var i = 0; i < 20000; i++) {
            var place = new Vector2(random.NextSingle() * 4000 - 2000, random.NextSingle() * 4000 - 2000);
            var size = new Vector2i(random.Next(1, 300), random.Next(1, 300));
            var target = new Vector2i(random.Next(1, 4000), random.Next(1, 4000));
            Vector2? pivot = random.Next(2) == 0 ? null : new Vector2(random.NextSingle() * 90, random.NextSingle() * 90);
            var move = new Vector2(random.Next(-64, 64), random.NextSingle() * 64);
            var transform = Matrix3x2.CreateTranslation(move);
            Assert.That(DrawMatrix.Calculate(transform, place, size, target, pivot),
                Is.EqualTo(InFull(Matrix3x2.Identity, place + move, pivot ?? size / 2, target)));
        }
    }

    [Test]
    public void EncodedMouseColorsAreExact() {
        for (var i = 1; i < 300000; i++) {
            var color = MouseMapColor.Of(i);
            Assert.That(MouseMapColor.Encode(color), Is.EqualTo(Color.ToSrgb(color)));
        }
    }
}
