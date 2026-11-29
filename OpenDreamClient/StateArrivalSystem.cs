using OpenDreamShared;
using Robust.Client.GameStates;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;

namespace OpenDreamClient;

/// <summary>
/// Runs the client's next tick as soon as a game state is here. Robust applies states only on its own ticks, and
/// keeps its tick clock a little behind the states, so a state waited up to a tick (50 ms at TGMC's 20 fps) before
/// it was drawn. BYOND draws an update when it comes. The tick then runs at the start of the next frame.
/// </summary>
internal sealed partial class StateArrivalSystem : EntitySystem {
    [Dependency] private IClientGameStateManager _stateManager = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    private bool _enabled;

    public override void Initialize() {
        Subs.CVar(_cfg, OpenDreamCVars.ApplyStatesOnArrival, value => _enabled = value, true);
    }

    public override void FrameUpdate(float frameTime) {
        if (!_enabled || _stateManager.IsPredictionEnabled || _stateManager.GetApplicableStateCount() == 0)
            return;

        // The game loop runs a tick when a tick period has passed since LastTick
        var due = _timing.RealTime - _timing.CalcAdjustedTickPeriod();
        if (_timing.LastTick > due)
            _timing.LastTick = due;
    }
}
