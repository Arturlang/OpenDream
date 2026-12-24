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
        if (grid.Mode != DreamObjectGrid.GridMode.Flying) // Docked or in the final approach: no pilot input
            return DreamValue.Null;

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

    [DreamProc("climb")]
    [DreamProcParameter("height", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("time", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_climb(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var grid = (DreamObjectGrid)src!;
        if (grid.Mode != DreamObjectGrid.GridMode.Flying)
            return DreamValue.False;

        Maps(bundle).ClimbGrid(grid, Float(bundle, 0, "height", grid.Height.Value), Float(bundle, 1, "time", 0));
        return DreamValue.True;
    }

    [DreamProc("change_host")]
    [DreamProcParameter("host_z", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("height", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_change_host(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "host_z").TryGetValueAsInteger(out var z))
            return DreamValue.False;
        return Maps(bundle).ChangeHost((DreamObjectGrid)src!, z, Float(bundle, 1, "height", 0)) ? DreamValue.True : DreamValue.False;
    }

    [DreamProc("set_velocity")]
    [DreamProcParameter("vel_x", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("vel_y", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("angular_velocity", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_set_velocity(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var grid = (DreamObjectGrid)src!;
        if (grid.Mode != DreamObjectGrid.GridMode.Flying)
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

    [DreamProc("attach")]
    [DreamProcParameter("M", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_attach(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "M").TryGetValueAsDreamObject<DreamObjectMovable>(out var movable))
            return DreamValue.False;
        return Maps(bundle).AttachRider((DreamObjectGrid)src!, movable) ? DreamValue.True : DreamValue.False;
    }

    [DreamProc("detach")]
    [DreamProcParameter("M", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_detach(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "M").TryGetValueAsDreamObject<DreamObjectMovable>(out var movable))
            return DreamValue.False;
        return Maps(bundle).DetachRider((DreamObjectGrid)src!, movable) ? DreamValue.True : DreamValue.False;
    }

    [DreamProc("can_dock")]
    [DreamProcParameter("ship_port", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("ship_dir", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("host_port", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("host_dir", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_can_dock(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var grid = (DreamObjectGrid)src!;
        GetPorts(bundle, out var shipPort, out var shipDir, out var hostPort, out var hostDir);
        var maps = Maps(bundle);
        var check = maps.CanDock(grid, shipPort, shipDir, hostPort, hostDir);
        maps.SetDockResult(grid, check);
        return check.Ok ? DreamValue.True : DreamValue.False;
    }

    [DreamProc("dock")]
    [DreamProcParameter("ship_port", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("ship_dir", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("host_port", Type = DreamValueTypeFlag.DreamObject)]
    [DreamProcParameter("host_dir", Type = DreamValueTypeFlag.Float)]
    [DreamProcParameter("force", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_dock(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var grid = (DreamObjectGrid)src!;
        GetPorts(bundle, out var shipPort, out var shipDir, out var hostPort, out var hostDir);
        var force = bundle.GetArgument(4, "force").IsTruthy();
        return Maps(bundle).BeginDock(grid, shipPort, shipDir, hostPort, hostDir, force) ? DreamValue.True : DreamValue.False;
    }

    [DreamProc("undock")]
    public static DreamValue NativeProc_undock(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return Maps(bundle).UndockGrid((DreamObjectGrid)src!) ? DreamValue.True : DreamValue.False;
    }

    [DreamProc("use_level")]
    [DreamProcParameter("z", Type = DreamValueTypeFlag.Float)]
    public static DreamValue NativeProc_use_level(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "z").TryGetValueAsInteger(out var z))
            return DreamValue.False;
        return Maps(bundle).UseShipLevel((DreamObjectGrid)src!, z) ? DreamValue.True : DreamValue.False;
    }

    [DreamProc("dock_blocked")]
    [DreamProcParameter("T", Type = DreamValueTypeFlag.DreamObject)]
    public static DreamValue NativeProc_dock_blocked(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        if (!bundle.GetArgument(0, "T").TryGetValueAsDreamObject<DreamObjectTurf>(out var turf))
            return DreamValue.Null;

        List<DreamObjectAtom>? blockers = null;
        Maps(bundle).DefaultDockBlockers(turf, ref blockers);
        if (blockers == null)
            return DreamValue.Null;

        var list = bundle.ObjectTree.CreateList();
        foreach (var atom in blockers)
            list.AddValue(new DreamValue(atom));
        return new DreamValue(list);
    }

    private static void GetPorts(NativeProc.Bundle bundle, out DreamObjectTurf? shipPort, out int shipDir, out DreamObjectTurf? hostPort, out int hostDir) {
        bundle.GetArgument(0, "ship_port").TryGetValueAsDreamObject(out shipPort);
        bundle.GetArgument(1, "ship_dir").TryGetValueAsInteger(out shipDir);
        bundle.GetArgument(2, "host_port").TryGetValueAsDreamObject(out hostPort);
        bundle.GetArgument(3, "host_dir").TryGetValueAsInteger(out hostDir);
    }

    private static DreamMapManager Maps(NativeProc.Bundle bundle) => (DreamMapManager)bundle.MapManager;

    private static float Float(NativeProc.Bundle bundle, int index, string name, float fallback) {
        return bundle.GetArgument(index, name).TryGetValueAsFloat(out var f) && float.IsFinite(f) ? f : fallback;
    }

    private static float Clamp(NativeProc.Bundle bundle, int index, string name) => Math.Clamp(Float(bundle, index, name, 0), -1f, 1f);
}
