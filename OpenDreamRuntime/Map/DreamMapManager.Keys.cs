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

    /// <summary>A straight dir that is one half of a diagonal dir</summary>
    private static bool IsHalf(int dir, int diagonal) =>
        (dir == 1 || dir == 2 || dir == 4 || dir == 8) && diagonal != dir && (diagonal & dir) == dir;

    private int _engineMoves;

    /// <summary>
    /// A proc of a move the engine makes (a drift's step): the get_step()s in it are not keys. /tg/'s Move() splits a
    /// diagonal drift step into two step()s; they took the place of the held key and ended its latch.
    /// </summary>
    private DreamValue EngineMoveProc(DreamObjectMovable movable, string proc, params DreamValue[] arguments) {
        _engineMoves++;
        try {
            return movable.SpawnProc(proc, null, arguments);
        } finally {
            _engineMoves--;
        }
    }

    /// <summary>get_step(movable, dir): the dir it steps in now (the latch). use: this is the step (records it)</summary>
    public int KeyStepDir(DreamObjectMovable movable, int dir, bool use) {
        if (_engineMoves > 0)
            return dir;
        var now = _gameTiming.CurTick.Value;
        // A game's Move() makes a diagonal move two straight steps (/tg/: step() each way). In the tick of the key's
        // get_step, a half of the diagonal it stepped in belongs to that key: it neither ends nor makes a latch
        if (movable.StepKeyTick == now && IsHalf(dir, movable.StepKeyResult)) {
            if (use && movable.KeyLatch != 0)
                movable.KeyLatchTick = now;
            // The other half crossed onto another level: the step ends there (this half, turned into the new frame,
            // could step straight back over the hull edge). get_step(src, 0) is its own turf.
            return movable.KeyStepCrossed ? 0 : dir;
        }

        var result = dir;
        if (movable.KeyLatch != 0) {
            var turned = FrameDir(movable.KeyLatch, movable.KeyLatchFromZ, movable.Z);
            if (movable.KeyTurnedTick == now) {
                // The game turned the key itself: its dir is this level's already
                if (use) {
                    movable.KeyLatch = now - movable.KeyLatchTick > KeyLatchGap ? 0 : FrameDir(dir, movable.Z, movable.KeyLatchFromZ);
                    movable.KeyLatchTick = now;
                }
            } else if (now - movable.KeyLatchTick > KeyLatchGap || (dir != movable.KeyLatch && dir != turned)) {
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
            movable.StepKeyResult = result;
            movable.KeyStepCrossed = false;
        }

        return result;
    }

    /// <summary>
    /// A half of the key's diagonal step (in the tick of its get_step) may not go back onto the level the key was
    /// pressed in. The turned dir is a diagonal of 8 and the game tries its halves one after the other: at an odd angle
    /// one half went straight back over the hull edge (in, out, in at each step).
    /// </summary>
    public bool KeyStepAllowed(DreamObjectMovable movable, int dir, DreamObjectTurf? to) {
        return to == null || movable.KeyLatch == 0 || to.Z != movable.KeyLatchFromZ || movable.Z == movable.KeyLatchFromZ ||
               movable.StepKeyTick != _gameTiming.CurTick.Value || !IsHalf(dir, movable.StepKeyResult);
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
            } else if (movable.StepKey != 0 && now - movable.StepKeyTick <= 1) {
                // Also a move by the engine in the tick after the key's get_step (a drift that lands on a deck runs
                // before the game's input): the key is still held
                movable.KeyLatch = movable.StepKey;
                movable.KeyLatchFromZ = fromZ;
                movable.KeyLatchTick = now;
            }

            if (movable.StepKeyTick == now)
                movable.KeyStepCrossed = true;
            TurnDir(movable, d => FrameDir(d, fromZ, toZ));
            return;
        }

        // A latched step on one level: it faces the way it went, not the key's way in this frame
        if (movable.KeyLatchTick == now && movable.KeyTurnedTick != now)
            TurnDir(movable, d => d == movable.KeyLatch ? FrameDir(d, movable.KeyLatchFromZ, toZ) : d);
    }

    /// <summary>od_key_turned(): the dirs this movable steps in this tick are of the level it is on</summary>
    public void KeyTurned(DreamObjectMovable movable) => movable.KeyTurnedTick = _gameTiming.CurTick.Value;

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
