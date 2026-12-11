namespace OpenDreamRuntime.Map;

/// <summary>
/// Whether a flying ship moves, for sight: its pose changed in the tick, or within <see cref="Hold"/> seconds before.
/// While it moves, its walls hide nothing in BYOND's sight mode and an eye on it sees its whole range.
/// </summary>
public struct SightMotion {
    /// <summary>
    /// Seconds a ship counts as moving after its last pose change. A ship that stops for a tick (a bump, a turn of the
    /// thrust, a late tick) must not flash its walls' shadows on and off; a quarter second is a few ticks, and short
    /// enough that a ship that really stopped blocks sight again at once to the eye.
    /// </summary>
    public const float Hold = 0.25f;

    private float _x, _y, _angle;
    private bool _known;
    private float _sinceChange;

    public bool Moving { get; private set; }

    /// <summary>One tick of a flying ship at this pose, dt seconds after the last. Gives <see cref="Moving"/>.</summary>
    public bool Update(float x, float y, float angle, float dt) {
        if (!_known) {
            _known = true;
            _x = x;
            _y = y;
            _angle = angle;
            _sinceChange = Hold;
            Moving = false;
            return Moving;
        }

        if (x != _x || y != _y || angle != _angle) {
            _x = x;
            _y = y;
            _angle = angle;
            _sinceChange = 0;
        } else {
            _sinceChange += dt;
        }

        Moving = _sinceChange < Hold;
        return Moving;
    }

    /// <summary>Not flying (docked, released): still, and the next flight starts from its first pose</summary>
    public void Reset() {
        _known = false;
        Moving = false;
    }
}
