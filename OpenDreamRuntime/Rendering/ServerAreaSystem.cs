using OpenDreamRuntime.Map;
using OpenDreamRuntime.Objects.Types;
using OpenDreamShared.Rendering;
using Robust.Server.Player;
using Robust.Shared.Enums;
using Robust.Shared.Player;

namespace OpenDreamRuntime.Rendering;

/// <summary>
/// Sends the area of each tile and the appearance of each area (see <see cref="AreaMapEvent"/>): a new player gets
/// all, the players in the game get the changes of each tick.
/// </summary>
public sealed partial class ServerAreaSystem : EntitySystem {
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private IDreamMapManager _dreamMapManager = default!;

    private readonly List<DreamObjectArea> _byId = new() { null! };
    private readonly HashSet<DreamObjectArea> _dirtyAreas = new();
    private readonly HashSet<DreamObjectTurf> _dirtyTiles = new();
    private int _inGame;

    public override void Initialize() {
        _playerManager.PlayerStatusChanged += OnPlayerStatusChanged;
    }

    public override void Shutdown() {
        _playerManager.PlayerStatusChanged -= OnPlayerStatusChanged;
    }

    private int IdOf(DreamObjectArea area) {
        if (area.AreaId == 0) {
            area.AreaId = _byId.Count;
            _byId.Add(area);
        }

        return area.AreaId;
    }

    public void AppearanceChanged(DreamObjectArea area) {
        // Players that join later get all; an area with no id is on no tile a player knows
        if (_inGame > 0 && area.AreaId != 0)
            _dirtyAreas.Add(area);
    }

    public void TileChanged(DreamObjectTurf turf) {
        if (_inGame > 0)
            _dirtyTiles.Add(turf);
    }

    /// <summary>After the tick's appearances are sent</summary>
    public void Flush() {
        if (_dirtyAreas.Count == 0 && _dirtyTiles.Count == 0)
            return;

        var ev = new AreaMapEvent { Width = _dreamMapManager.Size.X, Height = _dreamMapManager.Size.Y };
        var areas = new List<uint>();
        var tiles = new List<int>();
        var levelZ = new List<int>();
        var levelRuns = new List<int[]>();

        // A level with many changes (a new level, a big map load) goes whole
        var perLevel = new Dictionary<int, int>();
        foreach (var turf in _dirtyTiles)
            perLevel[turf.Z] = perLevel.GetValueOrDefault(turf.Z) + 1;
        foreach (var (z, count) in perLevel) {
            if (count > ev.Width * ev.Height / 8) {
                levelZ.Add(z);
                levelRuns.Add(LevelRuns(z));
            }
        }

        foreach (var turf in _dirtyTiles) {
            var area = turf.Cell.Area;
            if (area.AreaId == 0)
                _dirtyAreas.Add(area);
            var id = IdOf(area);
            if (levelZ.Contains(turf.Z))
                continue;
            tiles.Add(turf.X);
            tiles.Add(turf.Y);
            tiles.Add(turf.Z);
            tiles.Add(id);
        }

        foreach (var area in _dirtyAreas) {
            areas.Add((uint)IdOf(area));
            areas.Add(area.Appearance.MustGetId());
        }

        _dirtyAreas.Clear();
        _dirtyTiles.Clear();
        ev.Areas = areas.ToArray();
        ev.Tiles = tiles.ToArray();
        ev.LevelZ = levelZ.ToArray();
        ev.LevelRuns = levelRuns.ToArray();
        foreach (var session in _playerManager.Sessions) {
            if (session.Status == SessionStatus.InGame)
                RaiseNetworkEvent(ev, session.Channel);
        }
    }

    /// <summary>(area id, count) runs of level z, rows from y 1, each from x 1</summary>
    private int[] LevelRuns(int z) {
        var runs = new List<int>();
        int last = -1, count = 0;
        var size = _dreamMapManager.Size;
        for (var y = 1; y <= size.Y; y++) {
            for (var x = 1; x <= size.X; x++) {
                var id = _dreamMapManager.TryGetCellAt((x, y), z, out var cell) ? IdOf(cell.Area) : 0;
                if (id == last) {
                    count++;
                    continue;
                }

                if (count > 0) {
                    runs.Add(last);
                    runs.Add(count);
                }

                last = id;
                count = 1;
            }
        }

        if (count > 0) {
            runs.Add(last);
            runs.Add(count);
        }

        return runs.ToArray();
    }

    private void OnPlayerStatusChanged(object? sender, SessionStatusEventArgs e) {
        if (e.NewStatus == SessionStatus.InGame) {
            _inGame++;
            SendAll(e.Session);
        } else if (e.OldStatus == SessionStatus.InGame) {
            _inGame--;
        }
    }

    private void SendAll(ICommonSession session) {
        var ev = new AreaMapEvent { Full = true, Width = _dreamMapManager.Size.X, Height = _dreamMapManager.Size.Y };
        var levels = _dreamMapManager.Levels;
        ev.LevelZ = new int[levels];
        ev.LevelRuns = new int[levels][];
        for (var z = 1; z <= levels; z++) {
            ev.LevelZ[z - 1] = z;
            ev.LevelRuns[z - 1] = LevelRuns(z);
        }

        // Ids are given out above: all areas on a tile have one
        ev.Areas = new uint[(_byId.Count - 1) * 2];
        for (var id = 1; id < _byId.Count; id++) {
            ev.Areas[(id - 1) * 2] = (uint)id;
            ev.Areas[(id - 1) * 2 + 1] = _byId[id].Appearance.MustGetId();
        }

        RaiseNetworkEvent(ev, session.Channel);
    }
}
