using OpenDreamRuntime.Objects.Types;
using Robust.Shared.Timing;

namespace OpenDreamRuntime.Map;

// SHUTTLE-12: a step key held through a frame change keeps its world direction. Outside a ship a key is a host
// direction, on board a ship direction: at 180 degrees "up" walked in and at once back out. A movable that changes
// level on a get_step(src, dir) step latches dir: while get_step asks the same dir each tick (the key stays down), the
// step goes that way in the world, turned into the frame it is in now (nearest of 8 dirs). Another dir, or no such
// get_step for KeyLatchGap ticks (the key let go), ends it. dir turns with the frame at each level change.
public sealed partial class DreamMapManager {
    [Dependency] private IGameTiming _gameTiming = default!;

    /// <summary>Ticks without the latched get_step after which the key counts as let go</summary>
    private const uint KeyLatchGap = 3;

    private static readonly int[] Dirs8 = { 4, 5, 1, 9, 8, 10, 2, 6 }; // E, NE, N, NW, W, SW, S, SE

    /// <summary>The angle of level z's frame in the world, degrees counterclockwise</summary>
    private float FrameAngle(int z) => MovingGridOfShipZ(z) is { } ship ? ship.State.Angle : 0f;

    /// <summary>dir of level fromZ's frame as the nearest dir of level toZ's frame</summary>
    public int FrameDir(int dir, int fromZ, int toZ) {
        if (fromZ == toZ || _grids.Count == 0)
            return dir;
        int dx = ((dir & 4) != 0 ? 1 : 0) - ((dir & 8) != 0 ? 1 : 0);
        int dy = ((dir & 1) != 0 ? 1 : 0) - ((dir & 2) != 0 ? 1 : 0);
        var turn = FrameAngle(fromZ) - FrameAngle(toZ);
        if ((dx == 0 && dy == 0) || MathF.Abs(MathF.IEEERemainder(turn, 360f)) < 1e-3f)
            return dir;
        var a = MathF.Atan2(dy, dx) * 180f / MathF.PI + turn;
        var i = (int)MathF.Round(a / 45f) % 8;
        return Dirs8[i < 0 ? i + 8 : i] | (dir & ~15);
    }

    /// <summary>get_step(movable, dir): the dir it steps in now (the latch). use: this is the step (records it)</summary>
    public int KeyStepDir(DreamObjectMovable movable, int dir, bool use) {
        var now = _gameTiming.CurTick.Value;
        var result = dir;
        if (movable.KeyLatch != 0) {
            var turned = FrameDir(movable.KeyLatch, movable.KeyLatchFromZ, movable.Z);
            if (now - movable.KeyLatchTick > KeyLatchGap || (dir != movable.KeyLatch && dir != turned)) {
                if (use)
                    movable.KeyLatch = 0;
            } else {
                if (dir == movable.KeyLatch)
                    result = turned;
                if (use)
                    movable.KeyLatchTick = now;
            }
        }

        if (use) {
            movable.StepKey = dir;
            movable.StepKeyTick = now;
        }

        return result;
    }

    /// <summary>A movable went from a turf of fromZ to a turf of toZ (SetLoc)</summary>
    public void AfterTurfMove(DreamObjectMovable movable, int fromZ, int toZ) {
        var now = _gameTiming.CurTick.Value;
        if (fromZ != toZ) {
            if (_grids.Count == 0 || !TryMapPoint(fromZ, Vector2.Zero, toZ, out _))
                return;

            if (movable.KeyLatch != 0 && movable.KeyLatchTick == now) {
                if (toZ == movable.KeyLatchFromZ)
                    movable.KeyLatch = 0; // Back in the frame the key was pressed in
            } else if (movable.StepKeyTick == now && movable.StepKey != 0) {
                movable.KeyLatch = movable.StepKey;
                movable.KeyLatchFromZ = fromZ;
                movable.KeyLatchTick = now;
            }

            TurnDir(movable, d => FrameDir(d, fromZ, toZ));
            return;
        }

        // A latched step on one level: it faces the way it went, not the key's way in this frame
        if (movable.KeyLatchTick == now)
            TurnDir(movable, d => d == movable.KeyLatch ? FrameDir(d, movable.KeyLatchFromZ, toZ) : d);
    }

    private static void TurnDir(DreamObjectMovable movable, Func<int, int> turn) {
        if (!movable.TryGetVariable("dir", out var value))
            return;
        using (value) {
            if (!value.TryGetValueAsInteger(out var dir) || dir == 0)
                return;
            var to = turn(dir);
            if (to != dir)
                movable.SetVariable("dir", new DreamValue(to));
        }
    }
}
