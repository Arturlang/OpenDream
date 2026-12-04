using OpenDreamRuntime.Map;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using DreamValueTypeFlag = OpenDreamRuntime.DreamValue.DreamValueTypeFlag;

namespace OpenDreamRuntime.Procs.Native;

/// <summary>Procs of /datum/od_grid (OpenDream only), see DMStandard/Types/OdGrid.dm</summary>
internal static class DreamProcNativeGrid {
    [DreamProc("set_input")]
    [DreamProcParameter("forward", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("strafe", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("turn", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("brake", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_set_input(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var grid = (DreamObjectGrid)src!;
        grid.Input = new GridFlightInput {
            Forward = Clamp(bundle, 0, "forward"),
            Strafe = Clamp(bundle, 1, "strafe"),
            Turn = Clamp(bundle, 2, "turn"),
            Brake = Math.Max(0, Clamp(bundle, 3, "brake"))
        };

        return DreamValue.Null;
    }

    [DreamProc("place")]
    [DreamProcParameter("x", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("y", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("angle", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("keep_velocity", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_place(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var grid = (DreamObjectGrid)src!;
        var x = Float(bundle, 0, "x", grid.State.Position.X);
        var y = Float(bundle, 1, "y", grid.State.Position.Y);
        var angle = Float(bundle, 2, "angle", 0);
        var keep = bundle.GetArgument(3, "keep_velocity").IsTruthy();
        Maps(bundle).SetGridPose(grid, new Vector2(x, y), angle, stop: !keep);
        return DreamValue.Null;
    }

    [DreamProc("set_velocity")]
    [DreamProcParameter("vel_x", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("vel_y", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("angular_velocity", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_set_velocity(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var grid = (DreamObjectGrid)src!;
        if (grid.ShipZ == 0)
            return DreamValue.Null;

        grid.State.Velocity = new Vector2(Float(bundle, 0, "vel_x", 0), Float(bundle, 1, "vel_y", 0));
        grid.State.AngularVelocity = Float(bundle, 2, "angular_velocity", 0);
        return DreamValue.Null;
    }

    [DreamProc("get_host_turf")]
    [DreamProcParameter("T", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_get_host_turf(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "T").TryGetValueAsDreamObject<DreamObjectTurf>(out var turf))
            return DreamValue.Null;

        var found = Maps(bundle).GetHostTurf((DreamObjectGrid)src!, turf);
        return found != null ? new DreamValue(found) : DreamValue.Null;
    }

    [DreamProc("get_ship_turf")]
    [DreamProcParameter("T", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_get_ship_turf(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "T").TryGetValueAsDreamObject<DreamObjectTurf>(out var turf))
            return DreamValue.Null;

        var found = Maps(bundle).GetShipTurf((DreamObjectGrid)src!, turf);
        return found != null ? new DreamValue(found) : DreamValue.Null;
    }

    [DreamProc("release")]
    public static DreamValue NativeProc_release(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return Maps(bundle).ReleaseGrid((DreamObjectGrid)src!, land: true) ? DreamValue.True : DreamValue.False;
    }

    private static DreamMapManager Maps(NativeProc.Bundle bundle) => (DreamMapManager)bundle.MapManager;

    private static float Float(NativeProc.Bundle bundle, int index, string name, float fallback) {
        return bundle.GetArgument(index, name).TryGetValueAsFloat(out var f) && float.IsFinite(f) ? f : fallback;
    }

    private static float Clamp(NativeProc.Bundle bundle, int index, string name) => Math.Clamp(Float(bundle, index, name, 0), -1f, 1f);
}
