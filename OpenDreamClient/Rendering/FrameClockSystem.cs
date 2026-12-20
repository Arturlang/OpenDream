namespace OpenDreamClient.Rendering;

/// <summary>
/// The real time a frame's update started, read once before the glide systems. Drifts are drawn for it and the test
/// probe stamps its film rows with it: the live clock read later in a slow frame (the previous frame's render ran
/// long, systems before took long) is off by that delay, and a smooth move looked like a stop and a jump.
/// </summary>
public sealed partial class FrameClockSystem : EntitySystem {
    [Dependency] private Robust.Shared.Timing.IGameTiming _gameTiming = default!;

    public static TimeSpan FrameStart { get; private set; }

    public override void Initialize() {
        UpdatesBefore.Add(typeof(AtomGlideSystem));
        UpdatesBefore.Add(typeof(GridGlideSystem));
        UpdatesBefore.Add(typeof(DriftGlideSystem));
    }

    public override void FrameUpdate(float frameTime) {
        FrameStart = _gameTiming.RealTime;
    }
}
