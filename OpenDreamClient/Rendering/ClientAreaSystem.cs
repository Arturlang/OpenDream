using OpenDreamShared;
using OpenDreamShared.Rendering;
using Robust.Shared.Configuration;

namespace OpenDreamClient.Rendering;

/// <summary>The area of each tile and each area's appearance (see <see cref="AreaMapEvent"/>)</summary>
public sealed partial class ClientAreaSystem : EntitySystem {
    [Dependency] private ClientAppearanceSystem _appearanceSystem = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    private readonly Dictionary<int, int[]> _levels = new();
    private readonly Dictionary<int, uint> _areaAppearance = new();
    private int _width, _height;
    private bool _draw = true;

    /// <summary>Incremented when the area map or an area's appearance changes</summary>
    public int Version { get; private set; }

    public override void Initialize() {
        SubscribeNetworkEvent<AreaMapEvent>(OnAreaMap);
        _cfg.OnValueChanged(OpenDreamCVars.DrawAreas, v => { _draw = v; Version++; }, true);
    }

    public override void Shutdown() {
        _levels.Clear();
        _areaAppearance.Clear();
    }

    private void OnAreaMap(AreaMapEvent e) {
        Version++;
        if (e.Full || e.Width != _width || e.Height != _height) {
            if (e.Full)
                _areaAppearance.Clear();
            ResizeLevels(e.Width, e.Height);
        }

        for (var i = 0; i + 1 < e.Areas.Length; i += 2)
            _areaAppearance[(int)e.Areas[i]] = e.Areas[i + 1];

        for (var l = 0; l < e.LevelZ.Length; l++) {
            var level = Level(e.LevelZ[l]);
            var runs = e.LevelRuns[l];
            var at = 0;
            for (var r = 0; r + 1 < runs.Length; r += 2) {
                var end = Math.Min(level.Length, at + runs[r + 1]);
                Array.Fill(level, runs[r], at, end - at);
                at = end;
            }
        }

        for (var i = 0; i + 3 < e.Tiles.Length; i += 4) {
            int x = e.Tiles[i], y = e.Tiles[i + 1];
            if (x < 1 || y < 1 || x > _width || y > _height)
                continue;
            Level(e.Tiles[i + 2])[(y - 1) * _width + x - 1] = e.Tiles[i + 3];
        }
    }

    /// <summary>The world grew: keep what each level had</summary>
    private void ResizeLevels(int width, int height) {
        foreach (var z in new List<int>(_levels.Keys)) {
            var old = _levels[z];
            var level = new int[width * height];
            for (var y = 0; y < Math.Min(height, _height); y++)
                Array.Copy(old, y * _width, level, y * width, Math.Min(width, _width));
            _levels[z] = level;
        }

        _width = width;
        _height = height;
    }

    private int[] Level(int z) {
        if (!_levels.TryGetValue(z, out var level))
            _levels[z] = level = new int[_width * _height];
        return level;
    }

    /// <summary>The appearance of the area of this tile; false when it is none or the default (nothing drawn)</summary>
    public bool TryGetAreaAppearance(int x, int y, int z, out uint appearanceId) {
        appearanceId = 0;
        if (x < 1 || y < 1 || x > _width || y > _height || !_levels.TryGetValue(z, out var level))
            return false;

        var id = level[(y - 1) * _width + x - 1];
        return id != 0 && _areaAppearance.TryGetValue(id, out appearanceId) && appearanceId != 0;
    }

    /// <summary>The icon to draw for the area of this tile, if it can draw anything</summary>
    internal DreamIcon? GetAreaIcon(int x, int y, int z) {
        if (!_draw || !TryGetAreaAppearance(x, y, z, out var appearanceId))
            return null;

        var icon = _appearanceSystem.GetTurfIcon(appearanceId);
        if (icon.Appearance is not { } appearance)
            return null;
        // Most areas have an icon file and no state in it (/tg/: icon_state ""): nothing to draw
        if (appearance.Overlays.Length == 0 && appearance.Underlays.Length == 0 && appearance.Maptext == null &&
            appearance.Filters.Length == 0 && icon.DMI?.GetState(appearance.IconState) == null)
            return null;
        return icon;
    }
}
