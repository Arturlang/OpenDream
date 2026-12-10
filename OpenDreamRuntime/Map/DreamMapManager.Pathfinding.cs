using System.Linq;
using OpenDreamRuntime.Objects.Types;
using System.Diagnostics.CodeAnalysis;
using OpenDreamRuntime.Procs.Native;
using OpenDreamShared.Dream;

namespace OpenDreamRuntime.Map;

public partial class DreamMapManager {
    private sealed class PathFindNode : IDisposable, IEquatable<PathFindNode> {
        private static readonly Stack<PathFindNode> Pool = new();

        public int X, Y;
        public PathFindNode? Parent;
        public int NeededSteps;

        public static PathFindNode GetNode(int x, int y) {
            if (!Pool.TryPop(out var node)) {
                node = new();
            }

            node.Parent = null;
            node.X = x;
            node.Y = y;
            node.NeededSteps = 0;
            return node;
        }

        public void Dispose() {
            Pool.Push(this);
        }

        public bool Equals(PathFindNode? other) {
            if (other is null)
                return false;
            return X == other.X && Y == other.Y;
        }

        [SuppressMessage("ReSharper", "NonReadonlyMemberInGetHashCode")]
        public override int GetHashCode() {
            return HashCode.Combine(X, Y);
        }
    }

    private static readonly (int X, int Y)[] NeighborOffsets = [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];

    private static double AngleBetween(double a, double b) {
        double difference = Math.Abs(a - b) % (2 * Math.PI);
        return difference > Math.PI ? 2 * Math.PI - difference : difference;
    }

    /// <summary>
    /// The steps of a shortest path. With a mover, a tile is blocked only when the mover and the turf or a movable on it
    /// are both dense, as in BYOND. Without one, dense turfs block.
    /// </summary>
    public IEnumerable<AtomDirection> CalculateSteps((int X, int Y, int Z) loc, (int X, int Y, int Z) dest, int targetDistance, int maxSteps, DreamObjectAtom? mover = null) {
        static bool IsDense(DreamObjectAtom atom) {
            if (!atom.TryGetVariable("density", out var density))
                return false;
            using (density)
                return density.IsTruthy();
        }

        bool moverDense = mover != null && IsDense(mover);

        int z = loc.Z;
        if (z != dest.Z && !InFrameOf(loc, ref dest)) // Different Z-levels are unreachable; a flying ship's: in loc's frame
            yield break;

        // While a ship flies, the cells are the turfs at their places in the world (SHUTTLE-10), as get_step() goes
        bool world = HasMovingGrids;

        HashSet<PathFindNode> explored = new();
        Queue<PathFindNode> toExplore = new();

        toExplore.Enqueue(PathFindNode.GetNode(loc.X, loc.Y));

        void Explore(PathFindNode current, int offsetX, int offsetY) {
            var nextX = current.X + offsetX;
            var nextY = current.Y + offsetY;
            if (nextX < 1 || nextX > Size.X || nextY < 1 || nextY > Size.Y)
                return; // This is outside of map bounds
            if (current.NeededSteps >= maxSteps)
                return; // We won't search any further than maxSteps

            var next = PathFindNode.GetNode(nextX, nextY);
            if (explored.Contains(next))
                return;
            IDreamMapManager.Cell? cell;
            if (!world) {
                if (!TryGetCellAt(new(next.X, next.Y), z, out cell))
                    return;
            } else if (WorldTurf(z, new(next.X, next.Y), true) is not { } turf || !TryGetCellAt(new(turf.X, turf.Y), turf.Z, out cell)) {
                return;
            }
            if (mover == null ? cell.Turf.IsDense : moverDense && (cell.Turf.IsDense || cell.Movables.Any(movable => movable != mover && IsDense(movable))))
                return;

            if (!toExplore.Contains(next))
                toExplore.Enqueue(next);
            else if (next.NeededSteps >= current.NeededSteps + 1)
                return;

            next.NeededSteps = current.NeededSteps + 1;
            next.Parent = current;
        }

        // When the destination cannot be reached (walls, a dense target, farther than maxSteps), BYOND gives the path
        // to the closest tile it found; the first found of equal distance wins (PARITY-8)
        PathFindNode? found = null, closest = null;
        long closestDist = long.MaxValue;
        while (toExplore.TryDequeue(out var node)) {
            var distX = node.X - dest.X;
            var distY = node.Y - dest.Y;
            if ((int)Math.Sqrt(distX * distX + distY * distY) <= targetDistance) { // Path to the destination was found
                found = node;
                break;
            }

            long dist = (long)distX * distX + (long)distY * distY;
            if (dist < closestDist) {
                closestDist = dist;
                closest = node;
            }

            explored.Add(node);

            // Steps that point closer to the destination go first, so paths of equal length start towards it, as in BYOND
            double toDest = Math.Atan2(Math.Sign(dest.Y - node.Y), Math.Sign(dest.X - node.X)); // As get_dir() gives it
            foreach (var (offsetX, offsetY) in NeighborOffsets.OrderBy(offset => AngleBetween(Math.Atan2(offset.Y, offset.X), toDest)))
                Explore(node, offsetX, offsetY);
        }

        var end = found ?? closest;
        if (end?.Parent != null) {
            Stack<AtomDirection> path = new(end.NeededSteps);
            for (var node = end; node.Parent != null; node = node.Parent)
                path.Push(DreamProcNativeHelpers.GetDir((node.Parent.X, node.Parent.Y, z), (node.X, node.Y, z)));

            while (path.TryPop(out var step))
                yield return step;
        }

        foreach (var node in explored)
            node.Dispose();
        foreach (var node in toExplore)
            node.Dispose();
    }
}
