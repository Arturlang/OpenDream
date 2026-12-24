using OpenDreamRuntime.Objects.Types;
using Robust.Server.GameStates;
using Robust.Shared.Utility;
using GridMode = OpenDreamRuntime.Objects.Types.DreamObjectGrid.GridMode;

namespace OpenDreamRuntime.Map;

// The height of flying ships (OdGrid.dm: height, climb(), change_host()). DM's z stays the real place: height is where
// the ship is between its level and the next one, for the look and for what the hull meets on the ground.
public sealed partial class DreamMapManager {
    /// <summary>climb(): goes to a height over some seconds, then on_height() is called</summary>
    public void ClimbGrid(DreamObjectGrid grid, float height, float seconds) {
        height = Math.Clamp(height, 0, 1);
        grid.ClimbTo = height;
        var way = height - grid.Height.Value;
        // Even when it's there already, on_height() comes in the next flight step
        grid.ClimbRate = seconds > 0 && way != 0 ? way / seconds : float.PositiveInfinity;
    }

    /// <summary>change_host(): the ship flies on over another level, at the same place there</summary>
    public bool ChangeHost(DreamObjectGrid grid, int hostZ, float height) {
        if (grid.Mode != GridMode.Flying || hostZ == grid.HostZ || hostZ == grid.ShipZ)
            return false;
        if (!_levels.TryGetValue(hostZ - 1, out var host) || host.HostZ != 0 || MovingGridOfShipZ(hostZ) != null)
            return false;

        grid.Riders.Clear();
        if (grid.Holders.Count > 0)
            ReleaseHolders(grid);
        grid.HostZ = hostZ;
        grid.Height = grid.Height with { Value = Math.Clamp(height, 0, 1) };
        grid.ClimbRate = 0;
        PlaceGrid(grid);
        SendHeight(grid);
        return true;
    }

    private void StepHeights(float dt) {
        for (var i = 0; i < _grids.Count; i++) {
            var grid = _grids[i];
            if (!IsMoving(grid)) {
                grid.ClimbRate = 0;
                grid.Height = grid.Height with { Value = 0 };
            }

            var arrived = false;
            if (grid.ClimbRate != 0) {
                var step = grid.ClimbRate * dt;
                var left = grid.ClimbTo - grid.Height.Value;
                arrived = MathF.Abs(step) >= MathF.Abs(left) - 1e-5f;
                grid.Height = grid.Height with { Value = arrived ? grid.ClimbTo : grid.Height.Value + step };
                if (arrived)
                    grid.ClimbRate = 0;
            }

            SendHeight(grid);
            if (arrived)
                grid.SpawnProc("on_height", null, new DreamValue(grid.Height.Value)).Dispose();
        }

        UpdateHeightViews();
    }

    private void SendHeight(DreamObjectGrid grid) {
        if (grid.ShipZ <= 0 || !_levels.TryGetValue(grid.ShipZ - 1, out var level))
            return;

        _levelSystem.SetHeight(level.Grid.Owner, grid.Height);
        SendShadow(grid, level.Grid.Owner, grid.Height.BelowZ != 0 && IsMoving(grid));
    }

    /// <summary>The levels over this one with a ship near this place: its shadow falls here only through open turfs,
    /// so clients need that level's turfs</summary>
    public void AddShadowLevels(int x, int y, int z, HashSet<int> levels) {
        foreach (var grid in _grids) {
            if (grid.Height.BelowZ != z || grid.Height.Shadow <= 0 || !IsMoving(grid))
                continue;
            if ((grid.State.Position - new Vector2(x, y)).Length() < ShadowRange + grid.Bounds.Width + grid.Bounds.Height)
                levels.Add(grid.HostZ);
        }
    }

    private const float ShadowRange = 24;

    /// <summary>Someone on the level below isn't sent the ship, only its grid for the shape of the shadow</summary>
    private void SendShadow(DreamObjectGrid grid, EntityUid uid, bool send) {
        if (send == grid.ShadowSent || !_entitySystemManager.TryGetEntitySystem<PvsOverrideSystem>(out var pvs))
            return;

        grid.ShadowSent = send;
        if (send)
            pvs.AddGlobalOverride(uid);
        else
            pvs.RemoveGlobalOverride(uid);
    }

    private bool _heightViews;

    /// <summary>On board of a ship in the air the ground is drawn smaller, so more of it is sent</summary>
    private void UpdateHeightViews() {
        if (_grids.Count == 0 && !_heightViews)
            return;

        _heightViews = false;
        foreach (var connection in _dreamManager.Connections) {
            var eyeZ = connection.Eye switch {
                DreamObjectMovable movable => movable.Z,
                DreamObjectTurf turf => turf.Z,
                _ => 0
            };
            var scale = 1f;
            var reach = 0f;
            if (eyeZ > 0 && MovingGridOfShipZ(eyeZ) is { } ship && (ship.InAir || ship.Height.Value > 0 || ship.ClimbRate != 0)) {
                scale = ship.Height.TopScale;
                if (ship.Height.BelowZ != 0)
                    scale *= ship.Height.TopScale;
                // The ground shrinks about the ship's middle: from its far end one looks past it
                reach = (scale - 1) * new Vector2(ship.Bounds.Width + 1, ship.Bounds.Height + 1).Length();
                _heightViews = true;
            }

            connection.SetGroundView(scale, reach);
        }
    }
}
