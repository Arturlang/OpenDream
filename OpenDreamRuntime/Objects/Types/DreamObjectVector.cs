using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// /vector: 2 or 3 float components. Math is in float, as in BYOND.
/// </summary>
public sealed class DreamObjectVector(DreamObjectDefinition definition) : DreamObject(definition) {
    public float X, Y;

    public float Z {
        get => Is3D ? _z : 0;
        set {
            if (!Is3D)
                return;
            _z = value;
        }
    }

    /// <summary>len 3. Going back to len 2 clears z.</summary>
    public bool Is3D {
        get;
        set {
            field = value;
            if (!value)
                _z = 0;
        }
    }

    public int Len => Is3D ? 3 : 2;

    public float Size {
        get => MathF.Sqrt(X * X + Y * Y + Z * Z);
        set {
            if (X == 0 && Y == 0 && Z == 0)
                return;

            var magnitude = Size;
            X = X / magnitude * value;
            Y = Y / magnitude * value;
            Z = Z / magnitude * value;
        }
    }

    public Vector2 AsVector2 => new(X, Y);
    public Vector3 AsVector3 => new(X, Y, Z);

    private float _z;

    public override void Initialize(DreamProcArguments args) {
        base.Initialize(args);

        SetFromArguments(args.Values);
    }

    /// <summary>
    /// vector(x, y, z), vector("x,y,z"), vector(list), vector(vector) or vector(pixloc).
    /// Two or three arguments are numbers, and null is 0. The count of the arguments is the len.
    /// </summary>
    public void SetFromArguments(ReadOnlySpan<DreamValue> args) {
        if (args.Length is 2 or 3) {
            var components = new float[args.Length];
            for (int i = 0; i < args.Length; i++)
                components[i] = ComponentArgument(args[i], i + 1);

            Set(components);
            return;
        }

        if (args.Length != 1)
            throw new DMException("bad vector size");

        SetFromValue(args[0]);
    }

    private void SetFromValue(DreamValue value) {
        if (value.TryGetValueAsString(out var text)) {
            Set(ParseText(text));
        } else if (value.TryGetValueAsDreamList(out var list)) {
            var items = list.EnumerateValues().ToList();
            if (items.Count == 1) {
                SetFromValue(items[0]);
                return;
            }

            if (items.Count is not (2 or 3))
                throw new DMException("bad vector size");

            var components = new float[items.Count];
            for (int i = 0; i < items.Count; i++)
                components[i] = ComponentArgument(items[i], i + 1);
            Set(components);
        } else if (value.TryGetValueAsDreamObject<DreamObjectVector>(out var vector)) {
            Is3D = vector.Is3D;
            X = vector.X;
            Y = vector.Y;
            Z = vector.Z;
        } else if (value.TryGetValueAsDreamObject<DreamObjectPixloc>(out var pixloc)) {
            Is3D = true;
            X = pixloc.X;
            Y = pixloc.Y;
            Z = pixloc.Z;
        } else {
            throw new DMException("bad vector size");
        }
    }

    private void Set(float[] components) {
        Is3D = components.Length == 3;
        X = components[0];
        Y = components[1];
        Z = Is3D ? components[2] : 0;
    }

    private static float ComponentArgument(DreamValue value, int position) {
        if (value.IsNull)
            return 0;
        if (value.TryGetValueAsFloat(out var number))
            return number;

        throw new DMException($"argument {position} in vector() is non-numeric: {ErrorText(value)}");
    }

    /// <summary>Numbers split by ',', 'x' or 'X'. One separator at the end is allowed.</summary>
    private static float[] ParseText(string text) {
        var components = new List<float>(3);
        int pos = 0;

        while (true) {
            SkipSpace(text, ref pos);
            if (!TryParseNumber(text, ref pos, out var number)) {
                if (pos >= text.Length && (components.Count > 0 || text.Trim().Length == 0))
                    break;
                throw new DMException("bad vector string");
            }

            components.Add(number);
            SkipSpace(text, ref pos);
            if (pos >= text.Length)
                break;
            if (text[pos] is not (',' or 'x' or 'X'))
                throw new DMException("bad vector string");
            pos++;
        }

        if (components.Count is not (2 or 3))
            throw new DMException("bad vector size");
        return components.ToArray();
    }

    private static void SkipSpace(string text, ref int pos) {
        while (pos < text.Length && char.IsWhiteSpace(text[pos]))
            pos++;
    }

    private static readonly string[] SpecialNumbers = ["infinity", "inf", "nan"];

    private static bool TryParseNumber(string text, ref int pos, out float number) {
        number = 0;
        int start = pos, i = pos;
        if (i < text.Length && text[i] is '+' or '-')
            i++;

        foreach (var word in SpecialNumbers) {
            if (string.Compare(text, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) != 0)
                continue;

            bool negative = text[start] == '-';
            number = word == "nan" ? float.NaN : negative ? float.NegativeInfinity : float.PositiveInfinity;
            pos = i + word.Length;
            return true;
        }

        int digits = 0;
        while (i < text.Length && char.IsAsciiDigit(text[i])) {
            i++;
            digits++;
        }

        if (i < text.Length && text[i] == '.') {
            i++;
            while (i < text.Length && char.IsAsciiDigit(text[i])) {
                i++;
                digits++;
            }
        }

        if (digits == 0)
            return false;

        if (i < text.Length && text[i] is 'e' or 'E') {
            int e = i + 1;
            if (e < text.Length && text[e] is '+' or '-')
                e++;
            if (e < text.Length && char.IsAsciiDigit(text[e])) {
                while (e < text.Length && char.IsAsciiDigit(text[e]))
                    e++;
                i = e;
            }
        }

        number = (float)double.Parse(text.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        pos = i;
        return true;
    }

    #region Operators

    public static DreamObjectVector Create(DreamObjectTree tree, float x, float y, float z, bool is3D) {
        var vector = tree.CreateObject<DreamObjectVector>(tree.Vector);
        vector.Is3D = is3D;
        vector.X = x;
        vector.Y = y;
        vector.Z = z;
        return vector;
    }

    /// <summary>The components of a vector, or of a list of 2 or 3 numbers, as the right side of vector math</summary>
    public static bool TryGetComponents(DreamValue value, out float x, out float y, out float z, out bool is3D) {
        if (value.TryGetValueAsDreamObject<DreamObjectVector>(out var vector)) {
            (x, y, z, is3D) = (vector.X, vector.Y, vector.Z, vector.Is3D);
            return true;
        }

        if (value.TryGetValueAsDreamList(out var list) && list.GetLength() is 2 or 3) {
            var items = list.EnumerateValues().ToList();
            x = Number(items[0]);
            y = Number(items[1]);
            is3D = items.Count == 3;
            z = is3D ? Number(items[2]) : 0;
            return true;
        }

        (x, y, z, is3D) = (0, 0, 0, false);
        return false;
    }

    private static float Number(DreamValue value) => value.TryGetValueAsFloat(out var number) ? number : 0;

    private DMException TypeMismatch(string op, DreamValue b) => new($"type mismatch: {this} {op} {ErrorText(b)}");

    /// <summary>A value in a runtime error, as BYOND writes it</summary>
    public static string ErrorText(DreamValue value) {
        if (value.IsNull)
            return "null";
        if (value.TryGetValueAsString(out var text))
            return $"\"{text}\"";
        if (value.TryGetValueAsDreamObject(out var dreamObject)) {
            return dreamObject switch {
                DreamObjectVector or DreamObjectPixloc => dreamObject.ToString(),
                DreamObjectWorld => "world",
                _ => $"{value.Stringify()} ({dreamObject!.ObjectDefinition.Type})"
            };
        }

        return value.Stringify();
    }

    /// <summary>+ and - with a vector or list. The result has the larger len.</summary>
    private bool TryAddValues(DreamValue b, float sign, out float x, out float y, out float z, out bool is3D) {
        if (!TryGetComponents(b, out var bx, out var by, out var bz, out var b3D)) {
            (x, y, z, is3D) = (0, 0, 0, false);
            return false;
        }

        (x, y, z, is3D) = (X + sign * bx, Y + sign * by, Z + sign * bz, Is3D || b3D);
        return true;
    }

    /// <summary>* with a number (null is 0), a vector or list (each component), or a matrix (a transform)</summary>
    private bool TryMultiplyValues(DreamValue b, out float x, out float y, out float z, out bool is3D) {
        if (b.IsNull || b.TryGetValueAsFloat(out _)) {
            var scalar = Number(b);
            (x, y, z, is3D) = (X * scalar, Y * scalar, Z * scalar, Is3D);
            return true;
        }

        if (b.TryGetValueAsDreamObject<DreamObjectMatrix>(out var matrix)) {
            (x, y, z, is3D) = (matrix.A * X + matrix.B * Y + matrix.C, matrix.D * X + matrix.E * Y + matrix.F, Z, Is3D);
            return true;
        }

        if (TryGetComponents(b, out var bx, out var by, out var bz, out var b3D)) {
            (x, y, z, is3D) = (X * bx, Y * by, Z * bz, Is3D || b3D);
            return true;
        }

        (x, y, z, is3D) = (0, 0, 0, false);
        return false;
    }

    /// <summary>
    /// / with a number or a vector. A zero divisor in this vector's len is an error.
    /// A list multiplies, as in BYOND.
    /// </summary>
    private bool TryDivideValues(DreamValue b, out float x, out float y, out float z, out bool is3D) {
        if (b.IsNull || b.TryGetValueAsFloat(out _)) {
            var scalar = Number(b);
            if (scalar == 0)
                throw new DMException("Division by zero");

            (x, y, z, is3D) = (X / scalar, Y / scalar, Z / scalar, Is3D);
            return true;
        }

        if (b.TryGetValueAsDreamList(out _))
            return TryMultiplyValues(b, out x, out y, out z, out is3D);

        if (b.TryGetValueAsDreamObject<DreamObjectVector>(out var right)) {
            if (right.X == 0 || right.Y == 0 || (Is3D && right.Z == 0))
                throw new DMException("division by zero");

            (x, y, z, is3D) = (X / right.X, Y / right.Y, Z / right.Z, Is3D || right.Is3D);
            return true;
        }

        (x, y, z, is3D) = (0, 0, 0, false);
        return false;
    }

    private DreamValue SetInPlace(float x, float y, float z, bool is3D) {
        Is3D = is3D;
        (X, Y, Z) = (x, y, z);
        IncRef();
        return new DreamValue(this);
    }

    public override DreamValue OperatorAdd(DreamValue b, DMProcState state) {
        if (b.TryGetValueAsDreamObject<DreamObjectPixloc>(out var pixloc))
            return new DreamValue(pixloc.Offset(X, Y));
        if (TryAddValues(b, 1, out var x, out var y, out var z, out var is3D))
            return new DreamValue(Create(ObjectTree, x, y, z, is3D));

        throw TypeMismatch("+", b);
    }

    public override DreamValue OperatorSubtract(DreamValue b, DMProcState state) {
        if (TryAddValues(b, -1, out var x, out var y, out var z, out var is3D))
            return new DreamValue(Create(ObjectTree, x, y, z, is3D));

        throw TypeMismatch("-", b);
    }

    public override DreamValue OperatorMultiply(DreamValue b, DMProcState state) {
        if (TryMultiplyValues(b, out var x, out var y, out var z, out var is3D))
            return new DreamValue(Create(ObjectTree, x, y, z, is3D));

        throw TypeMismatch("*", b);
    }

    public override DreamValue OperatorMultiplyRef(DreamValue b, DMProcState state) {
        if (TryMultiplyValues(b, out var x, out var y, out var z, out var is3D))
            return SetInPlace(x, y, z, is3D);

        throw TypeMismatch("*=", b);
    }

    public override DreamValue OperatorDivide(DreamValue b, DMProcState state) {
        if (TryDivideValues(b, out var x, out var y, out var z, out var is3D))
            return new DreamValue(Create(ObjectTree, x, y, z, is3D));

        throw TypeMismatch("/", b);
    }

    public override DreamValue OperatorDivideRef(DreamValue b, DMProcState state) {
        if (TryDivideValues(b, out var x, out var y, out var z, out var is3D))
            return SetInPlace(x, y, z, is3D);

        throw TypeMismatch("/=", b);
    }

    public override DreamValue OperatorAppend(DreamValue b) {
        if (TryAddValues(b, 1, out var x, out var y, out var z, out var is3D))
            return SetInPlace(x, y, z, is3D);

        throw TypeMismatch("+=", b);
    }

    public override DreamValue OperatorRemove(DreamValue b) {
        if (TryAddValues(b, -1, out var x, out var y, out var z, out var is3D))
            return SetInPlace(x, y, z, is3D);

        throw TypeMismatch("-=", b);
    }

    /// <summary>~= is the same len and the same components</summary>
    public override DreamValue OperatorEquivalent(DreamValue b) {
        return b.TryGetValueAsDreamObject<DreamObjectVector>(out var other) && SameAs(other)
            ? DreamValue.True
            : DreamValue.False;
    }

    public bool SameAs(DreamObjectVector other) {
        return other.Is3D == Is3D && other.X == X && other.Y == Y && other.Z == Z;
    }

    public DreamObjectVector Negated() => Create(ObjectTree, -X, -Y, -Z, Is3D);

    /// <summary>
    /// % (whole numbers) or %% (fractions) of each component, by a number or a vector.
    /// A zero divisor in the len of the left side is an error. The result has the len of the left side.
    /// </summary>
    public static (float X, float Y, float Z) Modulus(float x, float y, float z, int len, DreamValue b, bool fractional) {
        float bx, by, bz;
        if (b.IsNull || b.TryGetValueAsFloat(out _)) {
            bx = by = bz = Number(b);
        } else if (!TryGetComponents(b, out bx, out by, out bz, out _)) {
            throw new DMException($"type mismatch: {(len == 3 ? $"vector({Text(x)},{Text(y)},{Text(z)})" : $"vector({Text(x)},{Text(y)})")} {(fractional ? "%%=" : "%=")} {ErrorText(b)}");
        }

        float Component(float a, float d) {
            if (fractional) {
                if (d == 0)
                    throw new DMException("Division by zero");
                return a % d;
            }

            int divisor = (int)d;
            if (divisor == 0)
                throw new DMException("Division by zero");
            return (int)a % divisor;
        }

        return (Component(x, bx), Component(y, by), len == 3 ? Component(z, bz) : 0);
    }

    public DreamValue Modulus(DreamValue b, bool fractional, bool inPlace) {
        var (x, y, z) = Modulus(X, Y, Z, Len, b, fractional);

        return inPlace ? SetInPlace(x, y, z, Is3D) : new DreamValue(Create(ObjectTree, x, y, z, Is3D));
    }

    #endregion Operators

    public override DreamValue OperatorIndex(DreamValue index, DMProcState state) {
        if (!index.TryGetValueAsInteger(out var integerIndex))
            throw new DMException("bad index");

        return integerIndex switch {
            1 => new DreamValue(X),
            2 => new DreamValue(Y),
            3 when Is3D => new DreamValue(Z),
            _ => throw new DMException("list index out of bounds")
        };
    }

    public override void OperatorIndexAssign(DreamValue index, DMProcState state, DreamValue value) {
        if (!index.TryGetValueAsInteger(out var integerIndex))
            throw new DMException("bad index");
        if (integerIndex < 1 || integerIndex > Len)
            throw new DMException("list index out of bounds");

        throw new DMException("cannot write to indexed value in this type of list");
    }

    protected override bool TryGetVar(string varName, out DreamValue value) {
        switch (varName) {
            case "type":
                value = new(ObjectDefinition.TreeEntry);
                return true;
            case "len":
                value = new(Len);
                return true;
            case "size":
                value = new(Size);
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
            default:
                // Hide the base vars
                throw new DMException($"undefined variable vector/var/{varName}");
        }
    }

    protected override void SetVar(string varName, DreamValue value) {
        switch (varName) {
            case "type":
                throw new DMException("Cannot set type var");
            case "len":
                // Something like 2.3 actually isn't valid here; it doesn't cast to an int
                if (!value.TryGetValueAsFloat(out var newLen) || (newLen != 2f && newLen != 3f))
                    throw new DMException("bad vector size");

                Is3D = newLen == 3f;
                break;
            case "size":
                Size = Number(value);
                break;
            case "x":
                X = Number(value);
                break;
            case "y":
                Y = Number(value);
                break;
            case "z":
                if (!Is3D)
                    throw new DMException("cannot write to vector/var/z");

                Z = Number(value);
                break;
            default:
                // Hide the base vars
                throw new DMException($"undefined variable vector/var/{varName}");
        }
    }

    /// <summary>
    /// Attempt to create a <see cref="DreamObjectVector"/> from a DreamValue<br/>
    /// A vector can be created from a list containing 2 or 3 numbers
    /// </summary>
    public static bool TryCreateFromValue(DreamValue value, DreamObjectTree tree, [NotNullWhen(true)] out DreamObjectVector? vector) {
        if (value.TryGetValueAsDreamObject(out vector))
            return true;

        if (TryGetComponents(value, out var x, out var y, out var z, out var is3D)) {
            vector = Create(tree, x, y, z, is3D);
            return true;
        }

        vector = null;
        return false;
    }

    /// <summary>
    /// <see cref="TryCreateFromValue"/> but falls back to a zero vector if it fails
    /// </summary>
    public static DreamObjectVector CreateFromValue(DreamValue value, DreamObjectTree tree) {
        if (TryCreateFromValue(value, tree, out var vector))
            return vector;

        // Fallback to Vector2.Zero
        return Create(tree, 0, 0, 0, false);
    }

    /// <summary>
    /// Creates a <see cref="DreamObjectVector"/> from a <see cref="Vector3"/>
    /// </summary>
    public static DreamObjectVector CreateFromValue(Vector3 value, DreamObjectTree tree) {
        return Create(tree, value.X, value.Y, value.Z, true);
    }

    /// <summary>
    /// Creates a <see cref="DreamObjectVector"/> from a <see cref="Vector2"/>
    /// </summary>
    public static DreamObjectVector CreateFromValue(Vector2 value, DreamObjectTree tree) {
        return Create(tree, value.X, value.Y, 0, false);
    }

    private static string Text(float value) => new DreamValue(value).Stringify();

    /// <summary>"[vector]" text, with numbers as DM writes them</summary>
    public override string ToString() {
        return Is3D ? $"vector({Text(X)},{Text(Y)},{Text(Z)})" : $"vector({Text(X)},{Text(Y)})";
    }

    public override string GetTextName(bool atTextStart = false) => ToString();
}
