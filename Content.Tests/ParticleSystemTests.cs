using System.Linq;
using System.Numerics;
using NUnit.Framework;
using OpenDreamClient.Rendering.Particles;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.Tests;

/// <summary>
/// Particle vars are per BYOND tick (0.1 s): velocity in pixels per tick, grow in scale per tick, spin in degrees per
/// tick. OD moved particles by velocity per second, applied friction every frame and never grew or spun them:
/// TGMC bullet impacts stayed in a small heap where BYOND throws debris and grows smoke.
/// </summary>
[TestFixture]
public sealed class ParticleSystemTests {
    private static ParticleSystem OneParticle(Vector3 velocity, Vector2 grow, float spin, Vector3? friction = null) {
        var args = new ParticleSystemArgs(() => null, new Vector2i(500, 500), 1, 1) {
            Lifespan = () => 1000,
            SpawnVelocity = () => velocity,
            Grow = () => grow,
            Spin = () => spin,
            Friction = friction == null ? null : () => friction.Value
        };

        return new ParticleSystem(args);
    }

    private static void Ticks(ParticleSystem system, int ticks, int framesPerTick = 1) {
        for (var i = 0; i < ticks * framesPerTick; i++)
            system.FrameUpdate(new FrameEventArgs(0.1f / framesPerTick));
    }

    [Test]
    public void MovesGrowsAndSpinsPerTick() {
        var system = OneParticle(new Vector3(4, 0, 0), new Vector2(0.5f, 0.5f), 10);
        Ticks(system, 1); // spawns
        Ticks(system, 5);

        var (position, scale, rotation) = system.ActiveParticleStates().Single();
        Assert.That(position.X, Is.EqualTo(20).Within(0.01), "4 px per tick for 5 ticks");
        Assert.That(scale.X, Is.EqualTo(3.5f).Within(0.01), "1 + 0.5 per tick for 5 ticks");
        Assert.That(rotation, Is.EqualTo(50).Within(0.01), "10 degrees per tick for 5 ticks");
    }

    [Test]
    public void SameMotionAtAnyFrameRate() {
        // At 240 frames per second a tick has 24 frames; the motion must not depend on that
        var slow = OneParticle(new Vector3(4, 0, 0), Vector2.Zero, 0, new Vector3(0.3f, 0.3f, 0.3f));
        var fast = OneParticle(new Vector3(4, 0, 0), Vector2.Zero, 0, new Vector3(0.3f, 0.3f, 0.3f));
        Ticks(slow, 6);
        Ticks(fast, 6, framesPerTick: 24);

        var a = slow.ActiveParticleStates().Single().Position.X;
        var b = fast.ActiveParticleStates().Single().Position.X;
        Assert.That(b, Is.EqualTo(a).Within(0.01));
        Assert.That(a, Is.GreaterThan(4), "friction slows the particle, it does not stop it in a tick");
    }

    /// <summary>
    /// T70 (TGMC King Off-Guard): gradient list(1, "#f00", 2, "#ff0", "loop"), color 1, color_change 0.05. BYOND: red
    /// to orange over the life. OD took the numbers for missing colours and ran the gradient by age: yellow, then clear.
    /// </summary>
    [Test]
    public void GradientIndexAndColorChange() {
        var data = new OpenDreamShared.Rendering.DreamParticlesComponent.ParticleData {
            Gradient = new[] { new Color(1f, 0f, 0f), new Color(1f, 1f, 0f) },
            GradientPositions = new[] { 1f, 2f },
            GradientLoop = true
        };

        Color At(float index) => OpenDreamClient.Rendering.ClientDreamParticlesSystem.GradientAt(data, index);
        Assert.That(At(1f).G, Is.EqualTo(0f).Within(0.01), "index 1: red");
        Assert.That(At(1.5f).G, Is.EqualTo(0.5f).Within(0.01), "index 1.5: orange");
        Assert.That(At(0.3f).G, Is.EqualTo(0f).Within(0.01), "before the first place: the first colour");
        Assert.That(At(3.5f).G, Is.EqualTo(0.5f).Within(0.01), "loop: 3.5 is 1.5");

        var args = new ParticleSystemArgs(() => null, new Vector2i(500, 500), 1, 1) {
            Lifespan = () => 1000,
            Gradient = At,
            ColorIndex = () => 1f,
            ColorChange = () => 0.05f
        };
        var system = new ParticleSystem(args);
        Ticks(system, 1); // spawns
        Ticks(system, 10);
        Assert.That(system.ActiveParticleColors().Single().G, Is.EqualTo(0.5f).Within(0.01), "1 + 0.05 per tick for 10 ticks");
    }

    [Test]
    public void NewParticleHasItsFade() {
        // TGMC shuttle dust: lifespan 8, fade 50. A new particle was drawn for a frame at full alpha.
        var args = new ParticleSystemArgs(() => null, new Vector2i(500, 500), 1, 1) {
            Lifespan = () => 8,
            Fadeout = () => 50
        };
        var system = new ParticleSystem(args);
        system.FrameUpdate(new FrameEventArgs(0.1f)); // spawns, not stepped yet

        var alpha = system.ActiveParticleColors().Single().A;
        Assert.That(alpha, Is.EqualTo(8f / 50f).Within(0.01));
    }
}
