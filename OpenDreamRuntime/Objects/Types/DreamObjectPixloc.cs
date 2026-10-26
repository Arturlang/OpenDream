using OpenDreamRuntime.Map;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// /pixloc: a pixel position on the map. x and y count from 1 at the bottom left of the map.
/// loc is the turf the position is on, kept inside the map, and step_x/step_y are the offset from that turf.
/// </summary>
public sealed class DreamObjectPixloc(DreamObjectDefinition definition) : DreamObject(definition) {
    public float X, Y;
    public int Z;

    /// <summary>fract() gives a position off the map: no loc, and the steps are the fractions</summary>
    private bool _offMap;

    private int IconSize => DreamManager.WorldInstance.IconSize;

    public override void Initialize(DreamProcArguments args) {
        base.Initialize(args);

        (X, Y, Z) = ResolveArguments(args.Values, DreamMapManager);
    }

    public static DreamObjectPixloc Create(DreamObjectTree tree, float x, float y, int z) {
        var pixloc = tree.CreateObject<DreamObjectPixloc>(tree.PixLoc);
        (pixloc.X, pixloc.Y, pixloc.Z) = (x, y, z);
        return pixloc;
    }

    public DreamObjectPixloc Offset(float dx, float dy) => Create(ObjectTree, X + dx, Y + dy, Z);

    /// <summary>
    /// pixloc(x, y, z), pixloc(atom or pixloc), pixloc(atom or pixloc, dx, dy) or pixloc(atom or pixloc, vector)
    /// </summary>
    public static (float X, float Y, int Z) ResolveArguments(ReadOnlySpan<DreamValue> args, IDreamMapManager mapManager) {
        var first = args.Length > 0 ? args[0] : DreamValue.Null;
        float x, y;
        int z;

        if (first.TryGetValueAsDreamObject<DreamObjectPixloc>(out var pixloc)) {
            (x, y, z) = (pixloc.X, pixloc.Y, pixloc.Z);
        } else if (first.TryGetValueAsDreamObject<DreamObjectAtom>(out var atom) && atom.TryGetPixelPosition(out var atomX, out var atomY, out var atomZ)) {
            (x, y, z) = (atomX, atomY, atomZ);
        } else if (first.TryGetValueAsFloat(out x)) {
            if (args.Length != 3)
                throw new DMException("pixloc(x,y,z) requires 3 numbers");
            if (!args[1].TryGetValueAsFloat(out y))
                throw new DMException($"bad argument in pixloc(): {DreamObjectVector.ErrorText(args[1])}");
            if (!args[2].TryGetValueAsFloat(out var zNumber) || zNumber != MathF.Floor(zNumber) || zNumber < 1 || zNumber > mapManager.Levels)
                throw new DMException($"z={DreamObjectVector.ErrorText(args[2])} is out of bounds in pixloc()");

            return (x, y, (int)zNumber);
        } else {
            throw new DMException($"unexpected argument in pixloc(): {DreamObjectVector.ErrorText(first)}");
        }

        // An offset from an atom or pixloc
        if (args.Length == 2) {
            if (!args[1].TryGetValueAsDreamObject<DreamObjectVector>(out var offset))
                throw new DMException($"bad argument in pixloc(): {DreamObjectVector.ErrorText(args[1])}");

            x += offset.X;
            y += offset.Y;
        } else if (args.Length >= 3) {
            if (!args[1].TryGetValueAsFloat(out var dx))
                throw new DMException($"bad argument in pixloc(): {DreamObjectVector.ErrorText(args[1])}");
            if (!args[2].TryGetValueAsFloat(out var dy))
                throw new DMException($"bad argument in pixloc(): {DreamObjectVector.ErrorText(args[2])}");

            x += dx;
            y += dy;
        }

        return (x, y, z);
    }

    /// <summary>The tile the position is on, kept inside the map</summary>
    private (int X, int Y) Tile {
        get {
            if (_offMap)
                return (0, 0);

            var iconSize = IconSize;
            var size = DreamMapManager.Size;
            int tileX = Math.Clamp((int)MathF.Floor((X - 1) / iconSize) + 1, 1, Math.Max(size.X, 1));
            int tileY = Math.Clamp((int)MathF.Floor((Y - 1) / iconSize) + 1, 1, Math.Max(size.Y, 1));
            return (tileX, tileY);
        }
    }

    public DreamObjectTurf? Loc {
        get {
            var (tileX, tileY) = Tile;
            return !_offMap && DreamMapManager.TryGetTurfAt((tileX, tileY), Z, out var turf) ? turf : null;
        }
    }

    public float StepX => X - 1 - (Tile.X - 1) * IconSize;
    public float StepY => Y - 1 - (Tile.Y - 1) * IconSize;

    /// <summary>fract(): the fractions of the steps, off the map</summary>
    public DreamObjectPixloc Fract() {
        static float Fraction(float value) => float.IsInfinity(value) ? 0 : value - MathF.Truncate(value);

        var iconSize = IconSize;
        var result = Create(ObjectTree, Fraction(StepX) + 1 - iconSize, Fraction(StepY) + 1 - iconSize, Z);
        result._offMap = true;
        return result;
    }

    #region Operators

    public override DreamValue OperatorAdd(DreamValue b, DMProcState state) {
        if (b.TryGetValueAsDreamObject<DreamObjectVector>(out var vector))
            return new DreamValue(Offset(vector.X, vector.Y));

        throw TypeMismatch("+", b);
    }

    public override DreamValue OperatorSubtract(DreamValue b, DMProcState state) {
        if (b.TryGetValueAsDreamObject<DreamObjectVector>(out var vector))
            return new DreamValue(Offset(-vector.X, -vector.Y));
        if (b.TryGetValueAsDreamObject<DreamObjectPixloc>(out var other))
            return new DreamValue(DreamObjectVector.Create(ObjectTree, X - other.X, Y - other.Y, 0, false));

        throw TypeMismatch("-", b);
    }

    public override DreamValue OperatorAppend(DreamValue b) {
        if (!b.TryGetValueAsDreamObject<DreamObjectVector>(out var vector))
            throw TypeMismatch("+=", b);

        SetPosition(X + vector.X, Y + vector.Y);
        IncRef();
        return new DreamValue(this);
    }

    public override DreamValue OperatorRemove(DreamValue b) {
        if (!b.TryGetValueAsDreamObject<DreamObjectVector>(out var vector))
            throw TypeMismatch("-=", b);

        SetPosition(X - vector.X, Y - vector.Y);
        IncRef();
        return new DreamValue(this);
    }

    /// <summary>% and %% work on vector(x, y)</summary>
    public DreamValue Modulus(DreamValue b, bool fractional) {
        if (b.TryGetValueAsDreamObject<DreamObjectPixloc>(out _))
            throw new DMException($"type mismatch: vector({Text(X)},{Text(Y)}) {(fractional ? "%%=" : "%=")} {DreamObjectVector.ErrorText(b)}");

        var (x, y, _) = DreamObjectVector.Modulus(X, Y, 0, 2, b, fractional);
        return new DreamValue(DreamObjectVector.Create(ObjectTree, x, y, 0, false));
    }

    private DMException TypeMismatch(string op, DreamValue b) => new($"type mismatch: {this} {op} {DreamObjectVector.ErrorText(b)}");

    #endregion Operators

    private void SetPosition(float x, float y) {
        (X, Y) = (x, y);
        _offMap = false;
    }

    private static float Number(DreamValue value) => value.TryGetValueAsFloat(out var number) ? number : 0;

    public override DreamValue OperatorIndex(DreamValue index, DMProcState state) {
        throw new DMException("cannot read from list");
    }

    protected override bool TryGetVar(string varName, out DreamValue value) {
        switch (varName) {
            case "type":
                value = new(ObjectDefinition.TreeEntry);
                return true;
            case "x":
                value = new(X);
                return true;
            case "y":
                value = new(Y);
                return true;
            case "z":
                value = new(Z);
                return true;
            case "loc":
                var loc = Loc;
                loc?.IncRef();
                value = new(loc);
                return true;
            case "step_x":
                value = new(StepX);
                return true;
            case "step_y":
                value = new(StepY);
                return true;
            default:
                value = default;
                return false;
        }
    }

    protected override void SetVar(string varName, DreamValue value) {
        switch (varName) {
            case "type":
                throw new DMException("Cannot set type var");
            case "x":
                SetPosition(Number(value), Y);
                break;
            case "y":
                SetPosition(X, Number(value));
                break;
            case "z":
                if (!value.TryGetValueAsFloat(out var z) || z != MathF.Floor(z) || z < 1 || z > DreamMapManager.Levels)
                    throw new DMException("turf out of bounds");

                Z = (int)z;
                break;
            case "step_x":
                SetPosition((Tile.X - 1) * IconSize + Number(value) + 1, Y);
                break;
            case "step_y":
                SetPosition(X, (Tile.Y - 1) * IconSize + Number(value) + 1);
                break;
            case "loc":
                if (!value.TryGetValueAsDreamObject<DreamObjectTurf>(out var turf))
                    throw new DMException("bad turf");

                var (stepX, stepY) = (StepX, StepY);
                SetPosition((turf.X - 1) * IconSize + stepX + 1, (turf.Y - 1) * IconSize + stepY + 1);
                Z = turf.Z;
                break;
            default:
                throw new DMException($"undefined variable pixloc/var/{varName}");
        }
    }

    private static string Text(float value) => new DreamValue(value).Stringify();

    public override string ToString() => $"pixloc({Text(X)},{Text(Y)},{Z})";

    public override string GetTextName(bool atTextStart = false) => ToString();
}
