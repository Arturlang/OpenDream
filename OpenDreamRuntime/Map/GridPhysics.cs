using System.Runtime.InteropServices;

namespace OpenDreamRuntime.Map;

/// <summary>What a ship can hit on its host level. Host tile (x, y) is 1..Size and covers x ± 0.5, y ± 0.5.</summary>
public interface IGridHost {
    Vector2i Size { get; }
    /// <summary>True if the host tile stops this ship (body.CollideObjs: dense anchored objs count)</summary>
    bool IsSolid(int x, int y, GridBody body);
}

public enum GridContactKind : byte { Host, Edge, Ship }

/// <summary>One thing a ship touches: a host tile, a side of the host, or a tile pair with another ship</summary>
public readonly record struct GridContactKey(GridContactKind Kind, GridBody? Other, Vector2i OurTile, Vector2i OtherTile);

/// <summary>A new contact, given to <see cref="IGridImpactHandler.OnImpact"/> before it is solved</summary>
public sealed class GridImpact {
    public GridBody Body = default!;
    public GridContactKind Kind;
    public GridBody? Other;
    /// <summary>The ship tile of <see cref="Body"/> that hit (ship frame)</summary>
    public Vector2i OurTile;
    /// <summary>Host tile, the other ship's tile, or for the edge the side (-1, 0), (1, 0), (0, -1), (0, 1)</summary>
    public Vector2i OtherTile;
    /// <summary>Host point of the contact; the normal points from the other thing to this ship</summary>
    public Vector2 Point, Normal;
    /// <summary>Closing speed along the normal, tiles/s</summary>
    public float Speed;
    /// <summary>0.5 x reduced mass x speed², SS14 units (kg, tiles as metres)</summary>
    public float Energy;
    public float Mass, OtherMass;
    /// <summary>Set by the handler: the thing does not block (it broke). The ship then goes on, slowed.</summary>
    public bool Passable;
    /// <summary>Part of the velocity lost when passable (SS14 lerps to the inelastic velocity)</summary>
    public float Slowdown = 0.5f;
    public Vector2 VelocityBefore;
    public float AngularVelocityBefore;
}

public interface IGridImpactHandler {
    /// <summary>Called inside the step, before the contact is solved. The handler may change the world.</summary>
    void OnImpact(GridImpact impact);
    /// <summary>After <see cref="OnImpact"/>: false if the body must not be stepped any more (ended, docked)</summary>
    bool StillActive(GridBody body);
}

/// <summary>
/// A ship for <see cref="GridPhysics"/>: its occupied tiles (ship frame; tile (x, y) covers x ± 0.5, y ± 0.5), mass
/// from the tile count (SS14: 800 kg a tile), and its flight state. The state's position is the pivot's place on the
/// host; the body turns about the pivot, impulses act through the centre of mass.
/// </summary>
public sealed class GridBody {
    public GridFlightState State;
    public Vector2 Pivot;
    public float Restitution = GridPhysics.DefaultRestitution;
    public float Friction = GridPhysics.DefaultFriction;
    /// <summary>Contacts slower than this (tiles/s) give no impact</summary>
    public float ImpactMinSpeed = 0.1f;
    /// <summary>Dense anchored host objs block it</summary>
    public bool CollideObjs = true;
    /// <summary>Moved by its owner only (a final dock approach): an obstacle of infinite mass for others</summary>
    public bool Static;
    public object? Owner;

    public readonly List<Vector2i> Tiles = new();
    public float Mass, Inertia;
    /// <summary>Centre of mass, ship frame</summary>
    public Vector2 Com;
    /// <summary>Most distance of a tile corner from the pivot</summary>
    public float Radius;
    public Vector2i TileMin, TileMax;

    /// <summary>Touches a side of the host now</summary>
    public bool AtEdge;
    /// <summary>Part of the next tick it can move at its velocity before it touches something (for clients)</summary>
    public float FreeAhead = 1;
    /// <summary>In the last step a contact that closed faster than ImpactMinSpeed took an impulse, or it broke through</summary>
    public bool HadImpact;

    internal readonly HashSet<GridContactKey> Touching = new(), TouchingNow = new(), Reported = new();
    internal readonly Dictionary<GridContactKey, int> Ignore = new();
    internal readonly List<Vector2i> Solids = new();
    internal bool[] TileMask = Array.Empty<bool>();
    internal int MaskWidth;
    internal float InvMass, InvInertia;
    /// <summary>Of the angle, and the centre of mass on the host, at the last <see cref="UpdatePose"/></summary>
    public float Sin, Cos;
    public Vector2 ComWorld;
    internal Vector2 SavedPosition;
    internal float SavedAngle;
    internal bool InStep, Moving, HadContact, Slowed;
    internal float Margin;

    /// <summary>Sets the occupied tiles and the mass, inertia and size from them</summary>
    public void SetTiles(List<Vector2i> tiles) {
        Tiles.Clear();
        Tiles.AddRange(tiles);
        if (tiles.Count == 0) {
            Mass = Inertia = Radius = 0;
            Com = Pivot;
            MaskWidth = 0;
            Outline.Clear();
            return;
        }

        var min = tiles[0];
        var max = tiles[0];
        var sum = Vector2.Zero;
        foreach (var t in tiles) {
            min = Vector2i.ComponentMin(min, t);
            max = Vector2i.ComponentMax(max, t);
            sum += new Vector2(t.X, t.Y);
        }

        TileMin = min;
        TileMax = max;
        Com = sum / tiles.Count;
        Mass = tiles.Count * GridPhysics.TileMass;
        var inertia = 0f;
        var radius = 0f;
        foreach (var t in tiles) {
            var c = new Vector2(t.X, t.Y);
            inertia += GridPhysics.TileMass * (1f / 6f + (c - Com).LengthSquared());
            radius = MathF.Max(radius, (c - Pivot).Length());
        }

        Inertia = inertia;
        Radius = radius + 0.7072f;

        MaskWidth = max.X - min.X + 1;
        var size = MaskWidth * (max.Y - min.Y + 1);
        if (TileMask.Length < size)
            TileMask = new bool[size];
        else
            Array.Clear(TileMask, 0, size);
        foreach (var t in tiles)
            TileMask[(t.Y - min.Y) * MaskWidth + t.X - min.X] = true;

        // Tiles with a place that is not a tile among their 8 neighbours: all that can touch a thing outside
        Outline.Clear();
        foreach (var t in tiles) {
            var inside = true;
            for (var dy = -1; dy <= 1 && inside; dy++) {
                for (var dx = -1; dx <= 1 && inside; dx++)
                    inside = HasTile(t.X + dx, t.Y + dy);
            }

            if (!inside)
                Outline.Add(t);
        }
    }

    /// <summary>The tiles next to a place that is no tile (outer edge, holes, gaps)</summary>
    public readonly List<Vector2i> Outline = new();

    public bool HasTile(int x, int y) {
        if (MaskWidth == 0 || x < TileMin.X || x > TileMax.X || y < TileMin.Y || y > TileMax.Y)
            return false;
        return TileMask[(y - TileMin.Y) * MaskWidth + x - TileMin.X];
    }

    /// <summary>Host point of a ship point at the current pose</summary>
    public Vector2 ToHost(Vector2 ship) {
        var d = ship - Pivot;
        return State.Position + new Vector2(d.X * Cos - d.Y * Sin, d.X * Sin + d.Y * Cos);
    }

    /// <summary>Ship point of a host point at the current pose</summary>
    public Vector2 ToShip(Vector2 host) {
        var d = host - State.Position;
        return Pivot + new Vector2(d.X * Cos + d.Y * Sin, -d.X * Sin + d.Y * Cos);
    }

    /// <summary>Velocity of a host point fixed to the ship</summary>
    public Vector2 VelocityAt(Vector2 point) {
        var w = State.AngularVelocity * GridPhysics.DegToRad;
        var r = point - State.Position;
        return State.Velocity + new Vector2(-w * r.Y, w * r.X);
    }

    public void UpdatePose() {
        (Sin, Cos) = MathF.SinCos(State.Angle * GridPhysics.DegToRad);
        ComWorld = ToHost(Com);
    }

    /// <summary>Most distance a point of it moves in dt</summary>
    internal float Reach(float dt) => (State.Velocity.Length() + MathF.Abs(State.AngularVelocity * GridPhysics.DegToRad) * Radius) * dt;
}

/// <summary>
/// Collision of shuttle grids, a small rigid body solver in the manner of Box2D (which SS14 uses through Robust):
/// each tile is a unit square, contacts come from the separating axis test of tile pairs, a step is cut into
/// substeps so that no point moves more than <see cref="MaxSubstepMove"/> tiles (a ship at top speed does not pass a
/// one-tile wall), speculative contacts let it close a gap to zero and not go in, sequential impulses with Coulomb
/// friction and restitution, then a push out for what is left. Hosts are static (infinite mass).
/// </summary>
public sealed class GridPhysics {
    public const float DegToRad = MathF.PI / 180f;
    public const float RadToDeg = 180f / MathF.PI;
    /// <summary>SS14 SharedShuttleSystem.TileDensityMultiplier: kg of a 1x1 tile fixture</summary>
    public const float TileMass = 800f;
    /// <summary>SS14 sets this on every grid fixture</summary>
    public const float DefaultRestitution = 0.1f;
    /// <summary>Robust PhysicsConstants.DefaultContactFriction</summary>
    public const float DefaultFriction = 0.4f;
    /// <summary>Below this closing speed (tiles/s) a hit does not bounce (Box2D velocity threshold, 0.5 m/s)</summary>
    public const float RestitutionThreshold = 0.5f;
    /// <summary>Box2D linear slop</summary>
    public const float Slop = 0.005f;
    public const float MaxSubstepMove = 0.2f;
    private const int MaxSubsteps = 64;
    /// <summary>A ship this deep in a thing when it first finds it (placed there) is not pushed: it may fly out</summary>
    public const float StuckDepth = 0.25f;
    /// <summary>A push out that leaves more than this keeps the pose from before the substep</summary>
    private const float GiveUpDepth = 0.05f;
    private const int VelocityIterations = 10;
    private const int RestitutionIterations = 12;
    private const int PositionIterations = 4;
    private const float TileHalfDiagonal = 0.70711f;

    private struct Contact {
        public GridBody A;
        public GridBody? B;
        public GridContactKind Kind;
        public Vector2i TileA, TileB;
        public Vector2 Normal, Point;
        public float Separation, After;
        public bool Dead;
        public Vector2 RA, RB;
        public float NormalMass, TangentMass, NormalImpulse, TangentImpulse, Vn0, Restitution, Friction;
    }

    private readonly List<Contact> _contacts = new();
    private readonly List<GridBody> _bodies = new();
    private readonly List<GridImpact> _impacts = new();

    /// <summary>The impacts of the last step, in order</summary>
    public IReadOnlyList<GridImpact> Impacts => _impacts;

    /// <summary>
    /// One tick of the bodies on one host: thrust was applied to their velocities already. Moves each body that moves
    /// and every body it can reach, with collisions. Bodies with no tiles fly through everything.
    /// </summary>
    public void Step(List<GridBody> bodies, IGridHost host, float dt, IGridImpactHandler? handler) {
        _impacts.Clear();
        _bodies.Clear();
        if (dt <= 0)
            return;

        var maxReach = 0f;
        foreach (var b in bodies) {
            b.InStep = false;
            b.HadImpact = false;
            b.Moving = !b.Static && !b.State.AtRest;
            if (b.Moving)
                maxReach = MathF.Max(maxReach, b.Reach(dt));
        }

        // Movers and what they can reach this tick
        foreach (var b in bodies) {
            var join = b.Moving;
            if (!join && b.Mass > 0) {
                foreach (var m in bodies) {
                    if (m.Moving && m.Mass > 0 && (m.State.Position - b.State.Position).Length() <= m.Radius + b.Radius + 2 * maxReach + 0.1f) {
                        join = true;
                        break;
                    }
                }
            }

            if (!join)
                continue;

            b.InStep = true;
            b.TouchingNow.Clear();
            b.Reported.Clear();
            b.AtEdge = false;
            b.FreeAhead = 1;
            b.InvMass = b.Static || b.Mass <= 0 ? 0 : 1 / b.Mass;
            b.InvInertia = b.Static || b.Inertia <= 0 ? 0 : 1 / b.Inertia;
            b.UpdatePose();
            _bodies.Add(b);
        }

        if (_bodies.Count == 0)
            return;

        foreach (var b in _bodies)
            GatherSolids(b, host, dt, maxReach);

        var substeps = Math.Clamp((int)MathF.Ceiling(maxReach / MaxSubstepMove), 1, MaxSubsteps);
        var h = dt / substeps;
        for (var s = 0; s < substeps; s++)
            Substep(host, h, handler, dt, maxReach);

        foreach (var b in _bodies) {
            b.Touching.Clear();
            foreach (var key in b.TouchingNow)
                b.Touching.Add(key);
            AgeIgnores(b);
            b.UpdatePose();
        }

        // How far each mover can go on in the next tick (the client draws it ahead of the state by up to a tick)
        foreach (var b in _bodies) {
            if (b.Moving && b.Mass > 0 && !b.Static)
                b.FreeAhead = FreeAhead(b, host, dt);
        }
    }

    private void Substep(IGridHost host, float h, IGridImpactHandler? handler, float dt, float maxReach) {
        foreach (var b in _bodies) {
            b.UpdatePose();
            b.SavedPosition = b.State.Position;
            b.SavedAngle = b.State.Angle;
            b.HadContact = false;
            b.Slowed = false;
        }

        for (var attempt = 0; ; attempt++) {
            FindContacts(host, h, 0.02f);
            if (handler == null || attempt > 8 || !BeginContacts(h, handler))
                break;

            // A hook ran: it can change the map, the ships and their velocities. Look again.
            _bodies.RemoveAll(b => !b.InStep);
            if (_bodies.Count == 0)
                return;
            foreach (var b in _bodies) {
                b.UpdatePose();
                b.SavedPosition = b.State.Position;
                b.SavedAngle = b.State.Angle;
                GatherSolids(b, host, dt, maxReach);
            }
        }

        var contacts = CollectionsMarshal.AsSpan(_contacts);
        PrepareContacts(contacts);

        // Speculative: a contact with a gap lets the bodies close it in this substep, no more.
        // Normals first: friction on half-solved normals would turn a flat hit.
        SolveSymmetric(contacts, false, h);

        foreach (var b in _bodies) {
            if (b.Static)
                continue;
            GridFlight.Move(ref b.State, h);
            b.UpdatePose();
        }

        // The gap after the move, to first order
        for (var c = 0; c < contacts.Length; c++) {
            ref var k = ref contacts[c];
            if (!k.Dead)
                k.After = k.Separation + Vector2.Dot(RelativeVelocity(ref k), k.Normal) * h;
        }

        // Restitution on contacts that took a hit (Box2D: after the move, on the speed before the solve)
        SolveSymmetric(contacts, true, h);

        var deep = false;
        for (var c = 0; c < contacts.Length; c++) {
            ref var k = ref contacts[c];
            if (k.Dead)
                continue;
            var after = k.After;
            if (k.NormalImpulse > 0 && k.Vn0 < -k.A.ImpactMinSpeed) {
                k.A.HadImpact = true;
                if (k.B != null)
                    k.B.HadImpact = true;
            }

            if (after <= 0.02f) {
                k.A.TouchingNow.Add(KeyForA(ref k));
                k.B?.TouchingNow.Add(KeyForB(ref k));
                if (k.Kind == GridContactKind.Edge)
                    k.A.AtEdge = true;
            }

            if (after < -Slop)
                deep = true;
        }

        if (deep)
            PushOut(host);
    }

    #region Contacts

    private void FindContacts(IGridHost host, float h, float extra) {
        _contacts.Clear();
        foreach (var b in _bodies)
            b.Margin = b.Static ? 0 : b.Reach(h) * 1.5f + extra;

        foreach (var a in _bodies) {
            if (a.Static || a.Mass <= 0)
                continue;
            HostContacts(a, a.Margin);
            EdgeContacts(a, host, a.Margin);
        }

        for (var i = 0; i < _bodies.Count; i++) {
            var a = _bodies[i];
            if (a.Mass <= 0)
                continue;
            for (var j = i + 1; j < _bodies.Count; j++) {
                var b = _bodies[j];
                if (b.Mass <= 0 || (a.Static && b.Static))
                    continue;
                var margin = a.Margin + b.Margin;
                if ((a.State.Position - b.State.Position).Length() > a.Radius + b.Radius + margin)
                    continue;
                if (a.Static) // A is the one that moves: the normal points to it
                    ShipContacts(b, a, margin);
                else
                    ShipContacts(a, b, margin);
            }
        }

        // Ignored keys, and things it was deep in when it first found them (placed there): not solved
        var contacts = CollectionsMarshal.AsSpan(_contacts);
        for (var c = 0; c < contacts.Length; c++) {
            ref var k = ref contacts[c];
            var keyA = KeyForA(ref k);
            if (k.Separation < -StuckDepth && !k.A.Ignore.ContainsKey(keyA) && !k.A.Touching.Contains(keyA) && !k.A.TouchingNow.Contains(keyA)) {
                k.A.Ignore[keyA] = 1;
                if (k.B != null)
                    k.B.Ignore[KeyForB(ref k)] = 1;
            }
        }

        for (var c = 0; c < contacts.Length; c++) {
            ref var k = ref contacts[c];
            if (k.A.Ignore.ContainsKey(KeyForA(ref k)) || (k.B != null && k.B.Ignore.ContainsKey(KeyForB(ref k))))
                k.Dead = true;
        }
    }

    private void HostContacts(GridBody a, float margin) {
        if (a.Solids.Count == 0)
            return;

        var reach = 0.5f + TileHalfDiagonal + margin;
        var u = new Vector2(a.Cos, a.Sin);
        foreach (var solid in a.Solids) {
            var hc = new Vector2(solid.X, solid.Y);
            var local = a.ToShip(hc);
            if (local.X < a.TileMin.X - reach || local.X > a.TileMax.X + reach || local.Y < a.TileMin.Y - reach || local.Y > a.TileMax.Y + reach)
                continue;

            for (var y = (int)MathF.Ceiling(local.Y - reach); y <= (int)MathF.Floor(local.Y + reach); y++) {
                for (var x = (int)MathF.Ceiling(local.X - reach); x <= (int)MathF.Floor(local.X + reach); x++) {
                    if (!a.HasTile(x, y))
                        continue;
                    var ca = a.ToHost(new Vector2(x, y));
                    if (!Collide(ca, u, hc, Vector2.UnitX, margin, out var sep, out var normal, out var point))
                        continue;
                    _contacts.Add(new Contact {
                        A = a, Kind = GridContactKind.Host, TileA = new(x, y), TileB = solid,
                        Normal = normal, Point = point, Separation = sep
                    });
                }
            }
        }
    }

    private void EdgeContacts(GridBody a, IGridHost host, float margin) {
        var size = host.Size;
        var lo = new Vector2(0.5f, 0.5f);
        var hi = new Vector2(size.X + 0.5f, size.Y + 0.5f);
        var p = a.State.Position;
        var r = a.Radius + margin;
        if (p.X - r > lo.X && p.X + r < hi.X && p.Y - r > lo.Y && p.Y + r < hi.Y)
            return;

        var u = new Vector2(a.Cos, a.Sin) * 0.5f;
        var v = new Vector2(-a.Sin, a.Cos) * 0.5f;
        Span<Vector2> corners = stackalloc Vector2[4];
        foreach (var tile in ContactTiles(a)) {
            var c = a.ToHost(new Vector2(tile.X, tile.Y));
            if (c.X - TileHalfDiagonal - margin > lo.X && c.X + TileHalfDiagonal + margin < hi.X &&
                c.Y - TileHalfDiagonal - margin > lo.Y && c.Y + TileHalfDiagonal + margin < hi.Y)
                continue;

            corners[0] = c + u + v;
            corners[1] = c + u - v;
            corners[2] = c - u + v;
            corners[3] = c - u - v;
            // Each side: the corner deepest past it (two that tie: their middle)
            for (var side = 0; side < 4; side++) {
                var normal = side switch { 0 => Vector2.UnitX, 1 => -Vector2.UnitX, 2 => Vector2.UnitY, _ => -Vector2.UnitY };
                var limit = side switch { 0 => lo.X, 1 => -hi.X, 2 => lo.Y, _ => -hi.Y };
                var best = float.PositiveInfinity;
                var point = Vector2.Zero;
                var count = 0;
                foreach (var corner in corners) {
                    var d = Vector2.Dot(corner, normal) - limit;
                    if (d < best - 1e-4f) {
                        best = d;
                        point = corner;
                        count = 1;
                    } else if (d <= best + 1e-4f) {
                        point += corner;
                        count++;
                    }
                }

                if (best > margin)
                    continue;
                _contacts.Add(new Contact {
                    A = a, Kind = GridContactKind.Edge, TileA = tile, TileB = new Vector2i(-(int)normal.X, -(int)normal.Y),
                    Normal = normal, Point = point / count, Separation = best
                });
            }
        }
    }

    private void ShipContacts(GridBody a, GridBody b, float margin) {
        var reach = 2 * TileHalfDiagonal + margin;
        var ua = new Vector2(a.Cos, a.Sin);
        var ub = new Vector2(b.Cos, b.Sin);
        foreach (var tile in ContactTiles(a)) {
            var ca = a.ToHost(new Vector2(tile.X, tile.Y));
            var local = b.ToShip(ca);
            if (local.X < b.TileMin.X - reach || local.X > b.TileMax.X + reach || local.Y < b.TileMin.Y - reach || local.Y > b.TileMax.Y + reach)
                continue;

            for (var y = (int)MathF.Ceiling(local.Y - reach); y <= (int)MathF.Floor(local.Y + reach); y++) {
                for (var x = (int)MathF.Ceiling(local.X - reach); x <= (int)MathF.Floor(local.X + reach); x++) {
                    if (!b.HasTile(x, y))
                        continue;
                    var cb = b.ToHost(new Vector2(x, y));
                    if (!Collide(ca, ua, cb, ub, margin, out var sep, out var normal, out var point))
                        continue;
                    _contacts.Add(new Contact {
                        A = a, B = b, Kind = GridContactKind.Ship, TileA = tile, TileB = new(x, y),
                        Normal = normal, Point = point, Separation = sep
                    });
                }
            }
        }
    }

    private static GridContactKey KeyForA(ref Contact k) => k.Kind switch {
        GridContactKind.Host => new(k.Kind, null, default, k.TileB),
        GridContactKind.Edge => new(k.Kind, null, default, k.TileB),
        _ => new(k.Kind, k.B, k.TileA, k.TileB)
    };

    private static GridContactKey KeyForB(ref Contact k) => new(k.Kind, k.A, k.TileB, k.TileA);

    /// <summary>
    /// Separating axis test of two unit squares (centre, first axis). False if they are more than margin apart.
    /// The normal points from b to a; sep is the gap along it (below 0: overlap); the point is on the square that
    /// goes into the other (the middle of the overlap of an edge on a face).
    /// </summary>
    public static bool Collide(Vector2 ca, Vector2 ua, Vector2 cb, Vector2 ub, float margin, out float sep, out Vector2 normal, out Vector2 point) {
        var va = new Vector2(-ua.Y, ua.X);
        var vb = new Vector2(-ub.Y, ub.X);
        var d = ca - cb;
        sep = float.NegativeInfinity;
        normal = default;
        point = default;
        var refB = true;
        // b's faces first; a's must be clearly better (a host's faces give steady normals on a tie)
        Span<float> gaps = stackalloc float[4];
        if (!Axis(ub, true, 0, gaps, ref sep, ref normal, ref refB) || !Axis(vb, true, 1, gaps, ref sep, ref normal, ref refB) ||
            !Axis(ua, false, 2, gaps, ref sep, ref normal, ref refB) || !Axis(va, false, 3, gaps, ref sep, ref normal, ref refB))
            return false;

        // Edge to edge on another axis: they can meet only at a corner. Not a contact (a ship's face on a wall does
        // not also hit the wall tiles past its corners).
        for (var i = 0; i < 4; i++) {
            var axis = i switch { 0 => ub, 1 => vb, 2 => ua, _ => va };
            if (MathF.Abs(gaps[i]) < 1e-3f && MathF.Abs(Vector2.Dot(axis, normal)) < 0.999f)
                return false;
        }

        // The incident square's corners deepest into the reference square
        Vector2 ci, ui, vi, cr, ur, vr;
        if (refB) {
            (ci, ui, vi, cr, ur, vr) = (ca, ua, va, cb, ub, vb);
        } else {
            (ci, ui, vi, cr, ur, vr) = (cb, ub, vb, ca, ua, va);
        }

        var dir = refB ? -normal : normal;
        var du = Vector2.Dot(ui, dir);
        var dv = Vector2.Dot(vi, dir);
        var su = du >= 0 ? 0.5f : -0.5f;
        var sv = dv >= 0 ? 0.5f : -0.5f;
        if (MathF.Abs(du) < 1e-3f || MathF.Abs(dv) < 1e-3f) {
            // An edge flat on the face: the middle of the part over the face
            var alongU = MathF.Abs(du) < 1e-3f;
            var e1 = alongU ? ci + 0.5f * ui + sv * vi : ci + su * ui + 0.5f * vi;
            var e2 = alongU ? ci - 0.5f * ui + sv * vi : ci + su * ui - 0.5f * vi;
            var t = new Vector2(-normal.Y, normal.X);
            var t1 = Vector2.Dot(e1, t);
            var t2 = Vector2.Dot(e2, t);
            var rc = Vector2.Dot(cr, t);
            var rr = 0.5f * (MathF.Abs(Vector2.Dot(ur, t)) + MathF.Abs(Vector2.Dot(vr, t)));
            var low = MathF.Max(MathF.Min(t1, t2), rc - rr);
            var high = MathF.Min(MathF.Max(t1, t2), rc + rr);
            var mid = low <= high ? (low + high) / 2 : (t1 + t2) / 2;
            point = e1 + t * (mid - t1);
        } else {
            point = ci + su * ui + sv * vi;
        }

        return true;

        bool Axis(Vector2 axis, bool ofB, int index, Span<float> gapsOut, ref float best, ref Vector2 bestNormal, ref bool bestRefB) {
            var rA = 0.5f * (MathF.Abs(Vector2.Dot(ua, axis)) + MathF.Abs(Vector2.Dot(va, axis)));
            var rB = 0.5f * (MathF.Abs(Vector2.Dot(ub, axis)) + MathF.Abs(Vector2.Dot(vb, axis)));
            var p = Vector2.Dot(d, axis);
            var s = MathF.Abs(p) - rA - rB;
            gapsOut[index] = s;
            if (s > margin)
                return false;
            if (s > best + (ofB ? 0 : 1e-3f)) {
                best = s;
                bestNormal = p >= 0 ? axis : -axis;
                bestRefB = ofB;
            }

            return true;
        }
    }

    #endregion

    #region Solver

    private readonly List<(Vector2 V, float W)> _bodyStart = new(), _bodyFirst = new();
    private readonly List<(float N, float T)> _impulseStart = new(), _impulseFirst = new();

    /// <summary>
    /// The sequential passes run twice from the same start, first pass along the list and first pass back along it,
    /// and the two results are averaged: a hit that is the same on both sides of the ship stays straight. (One run of
    /// alternate passes left 5 contacts of a flat hit 8 degrees a second turned, SHUTTLE-16.)
    /// </summary>
    private void SolveSymmetric(Span<Contact> contacts, bool restitution, float h) {
        _bodyStart.Clear();
        _impulseStart.Clear();
        foreach (var b in _bodies)
            _bodyStart.Add((b.State.Velocity, b.State.AngularVelocity));
        foreach (ref var k in contacts)
            _impulseStart.Add((k.NormalImpulse, k.TangentImpulse));

        SolvePasses(contacts, restitution, h, true);
        _bodyFirst.Clear();
        _impulseFirst.Clear();
        for (var i = 0; i < _bodies.Count; i++) {
            var b = _bodies[i];
            _bodyFirst.Add((b.State.Velocity, b.State.AngularVelocity));
            b.State.Velocity = _bodyStart[i].V;
            b.State.AngularVelocity = _bodyStart[i].W;
        }

        for (var c = 0; c < contacts.Length; c++) {
            _impulseFirst.Add((contacts[c].NormalImpulse, contacts[c].TangentImpulse));
            contacts[c].NormalImpulse = _impulseStart[c].N;
            contacts[c].TangentImpulse = _impulseStart[c].T;
        }

        SolvePasses(contacts, restitution, h, false);
        for (var i = 0; i < _bodies.Count; i++) {
            var b = _bodies[i];
            b.State.Velocity = (b.State.Velocity + _bodyFirst[i].V) / 2;
            b.State.AngularVelocity = (b.State.AngularVelocity + _bodyFirst[i].W) / 2;
        }

        for (var c = 0; c < contacts.Length; c++) {
            contacts[c].NormalImpulse = (contacts[c].NormalImpulse + _impulseFirst[c].N) / 2;
            contacts[c].TangentImpulse = (contacts[c].TangentImpulse + _impulseFirst[c].T) / 2;
        }

        // The mean of two near answers can leave a contact closing a little (a ship at rest on a wall crept): one
        // pass each way on the normals
        if (restitution)
            return;
        for (var i = 0; i < 2; i++) {
            for (var n = 0; n < contacts.Length; n++) {
                ref var k = ref contacts[i == 0 ? n : contacts.Length - 1 - n];
                if (!k.Dead)
                    SolveNormal(ref k, k.Separation > 0 ? -k.Separation / h : 0);
            }
        }
    }

    private static void SolvePasses(Span<Contact> contacts, bool restitution, float h, bool forwardFirst) {
        var passes = restitution ? RestitutionIterations : 2 * VelocityIterations;
        for (var i = 0; i < passes; i++) {
            var forward = (i % 2 == 0) == forwardFirst;
            for (var n = 0; n < contacts.Length; n++) {
                ref var k = ref contacts[forward ? n : contacts.Length - 1 - n];
                if (k.Dead)
                    continue;
                if (restitution) {
                    if (k.Vn0 > -RestitutionThreshold || k.NormalImpulse <= 0 || k.Restitution <= 0)
                        continue;
                    SolveNormal(ref k, -k.Restitution * k.Vn0);
                    continue;
                }

                if (i >= VelocityIterations)
                    SolveFriction(ref k);
                SolveNormal(ref k, k.Separation > 0 ? -k.Separation / h : 0);
            }
        }
    }

    private static void PrepareContacts(Span<Contact> contacts) {
        for (var c = 0; c < contacts.Length; c++) {
            ref var k = ref contacts[c];
            if (k.Dead)
                continue;

            var a = k.A;
            var b = k.B;
            k.RA = k.Point - a.ComWorld;
            k.RB = b != null ? k.Point - b.ComWorld : Vector2.Zero;
            var t = new Vector2(-k.Normal.Y, k.Normal.X);
            k.NormalMass = InverseMass(a, b, k.RA, k.RB, k.Normal);
            k.TangentMass = InverseMass(a, b, k.RA, k.RB, t);
            k.NormalImpulse = 0;
            k.TangentImpulse = 0;
            k.Vn0 = Vector2.Dot(RelativeVelocity(ref k), k.Normal);
            k.Restitution = b != null ? MathF.Max(a.Restitution, b.Restitution) : a.Restitution;
            k.Friction = b != null ? MathF.Sqrt(a.Friction * b.Friction) : a.Friction;
            a.HadContact = true;
            if (b != null)
                b.HadContact = true;
        }
    }

    private static float InverseMass(GridBody a, GridBody? b, Vector2 ra, Vector2 rb, Vector2 n) {
        var rna = Cross(ra, n);
        var k = a.InvMass + a.InvInertia * rna * rna;
        if (b != null) {
            var rnb = Cross(rb, n);
            k += b.InvMass + b.InvInertia * rnb * rnb;
        }

        return k > 0 ? 1 / k : 0;
    }

    private static Vector2 RelativeVelocity(ref Contact k) {
        var v = k.A.VelocityAt(k.Point);
        if (k.B != null)
            v -= k.B.VelocityAt(k.Point);
        return v;
    }

    /// <summary>Normal impulse so that the closing speed is no more than allowed (accumulated, never pulls)</summary>
    private static void SolveNormal(ref Contact k, float target) {
        var vn = Vector2.Dot(RelativeVelocity(ref k), k.Normal);
        var lambda = -(vn - target) * k.NormalMass;
        var total = MathF.Max(k.NormalImpulse + lambda, 0);
        lambda = total - k.NormalImpulse;
        k.NormalImpulse = total;
        ApplyPair(ref k, k.Normal * lambda);
    }

    private static void SolveFriction(ref Contact k) {
        var t = new Vector2(-k.Normal.Y, k.Normal.X);
        var vt = Vector2.Dot(RelativeVelocity(ref k), t);
        var lambda = -vt * k.TangentMass;
        var max = k.Friction * k.NormalImpulse;
        var total = Math.Clamp(k.TangentImpulse + lambda, -max, max);
        lambda = total - k.TangentImpulse;
        k.TangentImpulse = total;
        ApplyPair(ref k, t * lambda);
    }

    private static void ApplyPair(ref Contact k, Vector2 impulse) {
        ApplyImpulse(k.A, impulse, k.Point);
        if (k.B != null)
            ApplyImpulse(k.B, -impulse, k.Point);
    }

    /// <summary>An impulse at a host point: the centre of mass and the turn change; the pivot's velocity follows</summary>
    public static void ApplyImpulse(GridBody b, Vector2 impulse, Vector2 point) {
        if (b.InvMass == 0)
            return;

        var dv = impulse * b.InvMass;
        var dw = Cross(point - b.ComWorld, impulse) * b.InvInertia;
        var pc = b.State.Position - b.ComWorld;
        b.State.Velocity += dv + new Vector2(-dw * pc.Y, dw * pc.X);
        b.State.AngularVelocity += dw * RadToDeg;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    /// <summary>
    /// What is still inside something after the move goes out: each body by the deepest contact along its normal,
    /// a few times. If it is still in, the body goes back to its pose before the substep.
    /// </summary>
    private void PushOut(IGridHost host) {
        for (var i = 0; i < PositionIterations; i++) {
            FindContacts(host, 0, 0);
            var any = false;
            foreach (var b in _bodies) {
                if (b.Static || b.InvMass == 0)
                    continue;

                var worst = -Slop;
                Vector2 push = default;
                foreach (var k in _contacts) {
                    if (k.Dead || (k.A != b && k.B != b) || k.Separation >= worst)
                        continue;
                    var other = k.A == b ? k.B : k.A;
                    var share = other == null || other.InvMass == 0 ? 1 : b.InvMass / (b.InvMass + other.InvMass);
                    worst = k.Separation;
                    push = (k.A == b ? k.Normal : -k.Normal) * (-k.Separation - Slop * 0.5f) * share;
                }

                if (worst >= -Slop)
                    continue;
                any = true;
                b.State.Position += push;
                b.UpdatePose();
            }

            if (!any)
                return;
        }

        FindContacts(host, 0, 0);
        foreach (var b in _bodies) {
            if (b.Static || b.InvMass == 0)
                continue;
            foreach (var k in _contacts) {
                if (k.Dead || (k.A != b && k.B != b) || k.Separation >= -GiveUpDepth)
                    continue;
                b.State.Position = b.SavedPosition;
                b.State.Angle = b.SavedAngle;
                b.State.Velocity = Vector2.Zero;
                b.State.AngularVelocity = 0;
                b.UpdatePose();
                break;
            }
        }
    }

    #endregion

    #region Impacts

    /// <summary>
    /// New contacts that close fast enough and touch in this substep: the handler hears of each first. True if it
    /// was called (the contacts must be found again).
    /// </summary>
    private readonly List<(GridImpact A, GridImpact? B, GridContactKey KeyA, GridContactKey KeyB)> _begun = new();

    private bool BeginContacts(float h, IGridImpactHandler handler) {
        // All new contacts first, with the velocities before any hook ran
        _begun.Clear();
        for (var c = 0; c < _contacts.Count; c++) {
            var k = _contacts[c];
            if (k.Dead)
                continue;

            var keyA = KeyForA(ref k);
            if (k.A.Touching.Contains(keyA) || k.A.Reported.Contains(keyA))
                continue;

            var vn = Vector2.Dot(RelativeVelocity(ref k), k.Normal);
            if (vn > -k.A.ImpactMinSpeed || k.Separation + vn * h > Slop)
                continue;

            k.A.Reported.Add(keyA);
            var keyB = k.B != null ? KeyForB(ref k) : default;
            k.B?.Reported.Add(keyB);

            var reduced = k.B == null || k.B.InvMass == 0 ? k.A.Mass : k.A.Mass * k.B.Mass / (k.A.Mass + k.B.Mass);
            var energy = 0.5f * reduced * vn * vn;
            var impactA = NewImpact(k.A, k.Kind, k.B, k.TileA, k.TileB, k.Point, k.Normal, -vn, energy, k.B?.Static == false ? k.B.Mass : 0);
            GridImpact? impactB = null;
            if (k.B is { Static: false } b)
                impactB = NewImpact(b, k.Kind, k.A, k.TileB, k.TileA, k.Point, -k.Normal, -vn, energy, k.A.Mass);
            _begun.Add((impactA, impactB, keyA, keyB));
        }

        foreach (var (impactA, impactB, keyA, keyB) in _begun) {
            if (!impactA.Body.InStep)
                continue;

            handler.OnImpact(impactA);
            if (impactB != null && impactB.Body.InStep && handler.StillActive(impactB.Body))
                handler.OnImpact(impactB);

            foreach (var b2 in _bodies) {
                if (b2.InStep && !b2.Static && !handler.StillActive(b2))
                    b2.InStep = false;
            }

            // The edge of the host does not break
            if (impactA.Kind != GridContactKind.Edge && (impactA.Passable || impactB?.Passable == true)) {
                var a = impactA.Body;
                var other = impactA.Other;
                a.Ignore[keyA] = 2; // This tick and the next
                if (other != null)
                    other.Ignore[keyB] = 2;
                Slow(a, other, impactA.Slowdown);
                if (other is { Static: false } && impactB != null)
                    Slow(other, a, impactB.Slowdown);
                a.HadImpact = true;
                if (other != null)
                    other.HadImpact = true;
            }
        }

        return _begun.Count > 0;
    }

    private GridImpact NewImpact(GridBody body, GridContactKind kind, GridBody? other, Vector2i ourTile, Vector2i otherTile,
        Vector2 point, Vector2 normal, float speed, float energy, float otherMass) {
        var impact = new GridImpact {
            Body = body, Kind = kind, Other = other, OurTile = ourTile, OtherTile = otherTile, Point = point,
            Normal = normal, Speed = speed, Energy = energy, Mass = body.Mass, OtherMass = otherMass,
            VelocityBefore = body.State.Velocity, AngularVelocityBefore = body.State.AngularVelocity
        };
        _impacts.Add(impact);
        return impact;
    }

    /// <summary>SS14 DoGridImpact: a hit that breaks through lerps the velocity toward the inelastic one</summary>
    private static void Slow(GridBody body, GridBody? other, float part) {
        // Once a substep: a face that breaks three wall tiles at once is one hit
        if (body.InvMass == 0 || !body.InStep || body.Slowed)
            return;
        body.Slowed = true;
        var inelastic = other == null || other.InvMass == 0
            ? Vector2.Zero
            : (body.State.Velocity * body.Mass + other.State.Velocity * other.Mass) / (body.Mass + other.Mass);
        body.State.Velocity = Vector2.Lerp(body.State.Velocity, inelastic, Math.Clamp(part, 0, 1));
    }

    private readonly List<GridContactKey> _ignoreKeys = new();

    private void AgeIgnores(GridBody b) {
        if (b.Ignore.Count == 0)
            return;
        _ignoreKeys.Clear();
        _ignoreKeys.AddRange(b.Ignore.Keys);
        foreach (var key in _ignoreKeys) {
            var ticks = b.Ignore[key];
            if (ticks <= 1)
                b.Ignore.Remove(key);
            else
                b.Ignore[key] = ticks - 1;
        }
    }

    #endregion

    /// <summary>Env OPENDREAM_SHIP_OUTLINE=0: every tile takes part in host, edge and ship contacts (to compare)</summary>
    public static readonly bool OutlineOnly = Environment.GetEnvironmentVariable("OPENDREAM_SHIP_OUTLINE") != "0";

    /// <summary>The tiles that can touch something: all, or only the outline (a thing inside the hull is not reached)</summary>
    private static List<Vector2i> ContactTiles(GridBody b) => OutlineOnly ? b.Outline : b.Tiles;

    [ThreadStatic] private static int[]? _seenStamp;
    [ThreadStatic] private static int _seenGen;

    /// <summary>Host tiles that stop the body in the box it can sweep in two ticks (this one and the next)</summary>
    private static void GatherSolids(GridBody b, IGridHost host, float dt, float maxReach) {
        b.Solids.Clear();
        if (b.Static || b.Mass <= 0)
            return;

        // No point of it moves more than reach (turning included): the tile box at its pose, grown by that
        var reach = MathF.Max(b.Reach(dt), maxReach) * 2 + 1.5f;
        var size = host.Size;
        var corners = BoxCorners(b);
        var min = Vector2.Min(Vector2.Min(corners.Item1, corners.Item2), Vector2.Min(corners.Item3, corners.Item4)) - new Vector2(reach);
        var max = Vector2.Max(Vector2.Max(corners.Item1, corners.Item2), Vector2.Max(corners.Item3, corners.Item4)) + new Vector2(reach);
        var x0 = Math.Max(1, (int)MathF.Floor(min.X));
        var y0 = Math.Max(1, (int)MathF.Floor(min.Y));
        var x1 = Math.Min(size.X, (int)MathF.Ceiling(max.X));
        var y1 = Math.Min(size.Y, (int)MathF.Ceiling(max.Y));
        if (x0 > x1 || y0 > y1)
            return;

        var w = x1 - x0 + 1;
        var area = w * (y1 - y0 + 1);
        // Only host tiles within reach of the outline: one under the hull's inside would be in it already
        if (!OutlineOnly || b.Outline.Count * (2 * reach + 2) * (2 * reach + 2) >= area) {
            for (var y = y0; y <= y1; y++) {
                for (var x = x0; x <= x1; x++) {
                    if (host.IsSolid(x, y, b))
                        b.Solids.Add(new Vector2i(x, y));
                }
            }

            return;
        }

        if (_seenStamp == null || _seenStamp.Length < area)
            _seenStamp = new int[Math.Max(area, (_seenStamp?.Length ?? 0) * 2)];
        if (++_seenGen == int.MaxValue) {
            Array.Clear(_seenStamp);
            _seenGen = 1;
        }

        var r = reach + TileHalfDiagonal;
        foreach (var tile in b.Outline) {
            var c = b.ToHost(new Vector2(tile.X, tile.Y));
            var tx0 = Math.Max(x0, (int)MathF.Floor(c.X - r));
            var tx1 = Math.Min(x1, (int)MathF.Ceiling(c.X + r));
            var ty0 = Math.Max(y0, (int)MathF.Floor(c.Y - r));
            var ty1 = Math.Min(y1, (int)MathF.Ceiling(c.Y + r));
            for (var y = ty0; y <= ty1; y++) {
                for (var x = tx0; x <= tx1; x++) {
                    var i = (y - y0) * w + x - x0;
                    if (_seenStamp[i] == _seenGen)
                        continue;
                    _seenStamp[i] = _seenGen;
                    if (host.IsSolid(x, y, b))
                        b.Solids.Add(new Vector2i(x, y));
                }
            }
        }
    }

    private static (Vector2, Vector2, Vector2, Vector2) BoxCorners(GridBody b) {
        var lo = new Vector2(b.TileMin.X - 0.5f, b.TileMin.Y - 0.5f);
        var hi = new Vector2(b.TileMax.X + 0.5f, b.TileMax.Y + 0.5f);
        return (b.ToHost(lo), b.ToHost(hi), b.ToHost(new Vector2(lo.X, hi.Y)), b.ToHost(new Vector2(hi.X, lo.Y)));
    }

    /// <summary>Part of the next tick the body can move at its velocity before a contact closes (0 to 1)</summary>
    private float FreeAhead(GridBody b, IGridHost host, float dt) {
        var reach = b.Reach(dt);
        if (reach <= 0)
            return 1;

        _contacts.Clear();
        b.UpdatePose();
        HostContacts(b, reach + 0.02f);
        EdgeContacts(b, host, reach + 0.02f);
        foreach (var other in _bodies) {
            if (other == b || other.Mass <= 0)
                continue;
            var margin = reach + other.Reach(dt) + 0.02f;
            if ((b.State.Position - other.State.Position).Length() <= b.Radius + other.Radius + margin)
                ShipContacts(b, other, margin);
        }

        var free = 1f;
        var contacts = CollectionsMarshal.AsSpan(_contacts);
        for (var c = 0; c < contacts.Length; c++) {
            ref var k = ref contacts[c];
            if (b.Ignore.ContainsKey(KeyForA(ref k)))
                continue;
            var vn = Vector2.Dot(RelativeVelocity(ref k), k.Normal);
            if (vn >= 0)
                continue;
            free = MathF.Min(free, Math.Clamp(MathF.Max(k.Separation, 0) / (-vn * dt), 0, 1));
        }

        _contacts.Clear();
        return free;
    }
}
