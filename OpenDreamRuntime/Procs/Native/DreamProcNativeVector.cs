using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using DreamValueTypeFlag = OpenDreamRuntime.DreamValue.DreamValueTypeFlag;

namespace OpenDreamRuntime.Procs.Native;

internal static class DreamProcNativeVector {
    private static void CheckArgumentCount(NativeProc.Bundle bundle, int count, string procName) {
        if (bundle.Arguments.Length != count)
            throw new DMException($"wrong number of arguments in {procName}()");
    }

    private static DreamObjectVector VectorArgument(NativeProc.Bundle bundle, string procName) {
        if (!bundle.Arguments[0].TryGetValueAsDreamObject<DreamObjectVector>(out var vector))
            throw new DMException($"bad vector in {procName}()");

        return vector;
    }

    [DreamProc("Cross")]
    [DreamProcParameter("B", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_Cross(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var vector = (DreamObjectVector)src!;
        CheckArgumentCount(bundle, 1, "Cross");
        var other = VectorArgument(bundle, "Cross");

        return new DreamValue(DreamObjectVector.Create(bundle.ObjectTree,
            vector.Y * other.Z - vector.Z * other.Y,
            vector.Z * other.X - vector.X * other.Z,
            vector.X * other.Y - vector.Y * other.X, true));
    }

    [DreamProc("Dot")]
    [DreamProcParameter("B", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_Dot(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var vector = (DreamObjectVector)src!;
        CheckArgumentCount(bundle, 1, "Dot");
        var other = VectorArgument(bundle, "Dot");

        // The sum is in double, as in BYOND
        return new DreamValue((double)vector.X * other.X + (double)vector.Y * other.Y + (double)vector.Z * other.Z);
    }

    [DreamProc("Interpolate")]
    [DreamProcParameter("B", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("t", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_Interpolate(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var a = (DreamObjectVector)src!;
        CheckArgumentCount(bundle, 2, "Interpolate");
        var b = VectorArgument(bundle, "Interpolate");

        // A t that is not a number is 0
        bundle.Arguments[1].TryGetValueAsFloat(out var t);

        return new DreamValue(DreamObjectVector.Create(bundle.ObjectTree,
            a.X + (b.X - a.X) * t,
            a.Y + (b.Y - a.Y) * t,
            a.Z + (b.Z - a.Z) * t, a.Is3D || b.Is3D));
    }

    [DreamProc("Normalize")]
    public static DreamValue NativeProc_Normalize(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var vector = (DreamObjectVector)src!;

        vector.Size = 1;
        vector.IncRef();
        return new DreamValue(vector);
    }

    /// <summary>
    /// Turn(angle) turns a 2D vector counterclockwise. Turn(vector) turns a 3D vector clockwise around the vector,
    /// by its size in degrees. The vector changes in place.
    /// </summary>
    [DreamProc("Turn")]
    [DreamProcParameter("angle")]
    public static DreamValue NativeProc_Turn(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var vector = (DreamObjectVector)src!;
        CheckArgumentCount(bundle, 1, "Turn");
        var angle = bundle.Arguments[0];

        if (vector.Is3D) {
            if (!angle.TryGetValueAsDreamObject<DreamObjectVector>(out var axis) || !axis.Is3D)
                throw new DMException("bad vector in Turn()");

            Rotate3D(vector, axis, -1);
        } else {
            if (!angle.TryGetValueAsFloat(out var degrees))
                throw new DMException("bad angle");

            Rotate2D(vector, degrees);
        }

        vector.IncRef();
        return new DreamValue(vector);
    }

    /// <summary>Turns counterclockwise for a positive angle, or clockwise</summary>
    public static void Rotate2D(DreamObjectVector vector, float degrees, bool clockwise = false) {
        var (sin, cos) = DreamObjectMatrix.RotationSinCos(degrees);
        var (x, y) = (vector.X, vector.Y);

        if (clockwise) {
            vector.X = x * cos + y * sin;
            vector.Y = -(x * sin) + y * cos;
        } else {
            vector.X = x * cos - y * sin;
            vector.Y = x * sin + y * cos;
        }
    }

    /// <summary>Turns around the axis by its size in degrees, right-handed for a sign of 1</summary>
    public static void Rotate3D(DreamObjectVector vector, DreamObjectVector axis, int sign) {
        double size = Math.Sqrt((double)axis.X * axis.X + (double)axis.Y * axis.Y + (double)axis.Z * axis.Z);
        if (size == 0)
            return;

        var (sinF, cosF) = DreamObjectMatrix.RotationSinCos((float)(size * sign));
        double sin = sinF, cos = cosF;
        double kx = axis.X / size, ky = axis.Y / size, kz = axis.Z / size;
        double x = vector.X, y = vector.Y, z = vector.Z;
        double dot = kx * x + ky * y + kz * z;

        vector.X = (float)(x * cos + (ky * z - kz * y) * sin + kx * dot * (1 - cos));
        vector.Y = (float)(y * cos + (kz * x - kx * z) * sin + ky * dot * (1 - cos));
        vector.Z = (float)(z * cos + (kx * y - ky * x) * sin + kz * dot * (1 - cos));
    }
}
