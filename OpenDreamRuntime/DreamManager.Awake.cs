using System.Linq;
using Robust.Shared;
using Robust.Shared.Enums;

namespace OpenDreamRuntime;

public sealed partial class DreamManager {
    private int _keptAwake;

    /// <summary>Keeps an empty world.sleep_offline server ticking until disposed, since sleep() needs ticks to finish</summary>
    private AwakeHold KeepAwake() {
        _keptAwake++;
        StayAwake();
        return new AwakeHold(this);
    }

    /// <summary>Called every loop, as the engine pauses again when the last player leaves</summary>
    public void StayAwake() {
        if (_keptAwake > 0)
            _gameTiming.Paused = false;
    }

    private void EndAwake() {
        if (--_keptAwake > 0 || !_config.GetCVar(CVars.GameAutoPauseEmpty))
            return;

        // Same check as BaseServer
        if (_playerManager.Sessions.All(session => session.Status == SessionStatus.Disconnected))
            _gameTiming.Paused = true;
    }

    private readonly struct AwakeHold(DreamManager manager) : IDisposable {
        public void Dispose() => manager.EndAwake();
    }
}
