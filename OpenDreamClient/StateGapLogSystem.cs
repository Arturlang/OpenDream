using OpenDreamShared;
using Robust.Client.GameStates;
using Robust.Shared.Configuration;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace OpenDreamClient;

/// <summary>
/// A client log line when no game state came for opendream.state_gap_log_ms (250 by default): how long, the ping,
/// states a second before it, and the longest frame of this client in the gap. A long frame means this client was
/// busy; short frames mean the server or the link stalled (PERF-12: a hosted round, sprites late on every client).
/// </summary>
internal sealed partial class StateGapLogSystem : EntitySystem {
    [Dependency] private IClientGameStateManager _stateManager = default!;
    [Dependency] private IClientNetManager _net = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.net");
    private readonly Queue<TimeSpan> _recent = new();
    private TimeSpan _lastState;
    private double _longestFrameMs;
    private int _thresholdMs;

    public override void Initialize() {
        Subs.CVar(_cfg, OpenDreamCVars.StateGapLogMs, value => _thresholdMs = value, true);
        _stateManager.GameStateApplied += OnStateApplied;
    }

    public override void Shutdown() {
        _stateManager.GameStateApplied -= OnStateApplied;
    }

    private void OnStateApplied(GameStateAppliedArgs args) {
        var now = _timing.RealTime;
        if (_thresholdMs > 0 && _lastState != TimeSpan.Zero) {
            var gapMs = (now - _lastState).TotalMilliseconds;
            if (gapMs >= _thresholdMs) {
                var before = _recent.Count;
                var who = _longestFrameMs >= gapMs / 2 ? "this client was busy" : "the server or the link stalled";
                _sawmill.Warning($"No game state for {gapMs:0} ms: ping {_net.ServerChannel?.Ping ?? -1} ms, " +
                                 $"{before} states in the second before, longest client frame in the gap {_longestFrameMs:0} ms " +
                                 $"({who}), {_stateManager.GetApplicableStateCount()} states waiting now");
            }
        }

        _lastState = now;
        _longestFrameMs = 0;
        _recent.Enqueue(now);
        while (_recent.Count > 0 && (now - _recent.Peek()).TotalSeconds > 1)
            _recent.Dequeue();
    }

    public override void FrameUpdate(float frameTime) {
        if (!_net.IsConnected) {
            _lastState = TimeSpan.Zero;
            return;
        }

        var ms = frameTime * 1000.0;
        if (ms > _longestFrameMs)
            _longestFrameMs = ms;
    }
}
