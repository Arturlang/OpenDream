using NUnit.Framework;
using OpenDreamRuntime.Map;

namespace Content.Tests;

/// <summary>When a flying ship counts as moving for sight: a pose change in the tick, held a short time</summary>
[TestFixture]
public sealed class SightMotionTests {
    private const float Tick = 0.05f;

    [Test]
    public void FirstPoseIsStill() {
        var m = new SightMotion();
        Assert.That(m.Update(10, 10, 0, Tick), Is.False);
        Assert.That(m.Update(10, 10, 0, Tick), Is.False);
    }

    [Test]
    public void StartsInTheTickOfTheFirstChange() {
        var m = new SightMotion();
        m.Update(10, 10, 0, Tick);
        Assert.That(m.Update(10.001f, 10, 0, Tick), Is.True);
        var turn = new SightMotion();
        turn.Update(10, 10, 0, Tick);
        Assert.That(turn.Update(10, 10, 0.5f, Tick), Is.True);
    }

    [Test]
    public void HoldsThroughShortPausesThenStops() {
        var m = new SightMotion();
        m.Update(10, 10, 0, Tick);
        m.Update(11, 10, 0, Tick);
        // A one-tick pause, then on again: moving all along
        Assert.That(m.Update(11, 10, 0, Tick), Is.True);
        Assert.That(m.Update(12, 10, 0, Tick), Is.True);
        // Stopped: moving for the hold, then still
        var ticks = 0;
        while (m.Update(12, 10, 0, Tick))
            ticks++;
        Assert.That(ticks * Tick, Is.EqualTo(SightMotion.Hold).Within(Tick + 0.001f));
        Assert.That(m.Moving, Is.False);
        Assert.That(m.Update(12, 10, 0, Tick), Is.False);
    }

    [Test]
    public void ResetForgetsThePose() {
        var m = new SightMotion();
        m.Update(10, 10, 0, Tick);
        m.Update(11, 10, 0, Tick);
        m.Reset();
        Assert.That(m.Moving, Is.False);
        // Flying again somewhere else: its first pose is still
        Assert.That(m.Update(30, 30, 90, Tick), Is.False);
    }
}
