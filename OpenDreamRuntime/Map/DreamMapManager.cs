using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.InteropServices;
using DMCompiler.Json;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Procs.Native;
using OpenDreamRuntime.Rendering;
using OpenDreamShared.Dream;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Utility;
using Level = OpenDreamRuntime.Map.IDreamMapManager.Level;
using Cell = OpenDreamRuntime.Map.IDreamMapManager.Cell;

namespace OpenDreamRuntime.Map;

public sealed partial class DreamMapManager : IDreamMapManager {
    [Dependency] private DreamManager _dreamManager = default!;
    [Dependency] private AtomManager _atomManager = default!;
    [Dependency] private DreamObjectTree _objectTree = default!;
    [Dependency] private IEntitySystemManager _entitySystemManager = default!;
    [Dependency] private Robust.Shared.Configuration.IConfigurationManager _cfg = default!;

    // Set in Initialize
    private ServerAppearanceSystem _appearanceSystem = default!;
    private SharedMapSystem _mapSystem = default!;
    private SharedTransformSystem _transformSystem = default!;
    private DreamLevelSystem _levelSystem = default!;

    public Vector2i Size { get; private set; }
    public int Levels => _levels.Count;

    public DreamObjectArea DefaultArea => GetOrCreateArea(_defaultArea);

    private readonly List<Level> _levels = new();
    private readonly Dictionary<MapObjectJson, DreamObjectArea> _areas = new();

    // Set in Initialize
    private MapObjectJson _defaultArea = default!;
    /// <summary>Only while a map loads</summary>
    private readonly Dictionary<MapObjectJson, DreamObjectDefinition> _editedDefinitions = new();
    private MapObjectJson _defaultTurf = default!;

    private List<DreamMapJson>? _jsonMaps = new();
    private readonly Dictionary<DreamObjectDefinition, ImmutableAppearance> _defaultTurfAppearanceCache = new();

    public void Initialize() {
        _appearanceSystem = _entitySystemManager.GetEntitySystem<ServerAppearanceSystem>();
        _mapSystem = _entitySystemManager.GetEntitySystem<MapSystem>();
        _transformSystem = _entitySystemManager.GetEntitySystem<SharedTransformSystem>();
        _levelSystem = _entitySystemManager.GetEntitySystem<DreamLevelSystem>();
        // PERF-11 B: the sight rule; a change empties the view cache
        _cfg.OnValueChanged(OpenDreamShared.OpenDreamCVars.SightRays, on => {
            SightRays = on;
            ViewCache.OpacityChanged();
        }, true);

        DreamObjectDefinition worldDefinition = _objectTree.World.ObjectDefinition;

        _editedDefinitions.Clear();

        // Default area
        var defaultArea = worldDefinition.Variables["area"];
        if (!defaultArea.TryGetValueAsType(out var defaultAreaValue) &&
            defaultArea.TryGetValueAsFloatCoerceNull(out var areaInt) && areaInt == 0) //TODO: Properly handle disabling default area
            defaultAreaValue = _objectTree.Area;
        if(defaultAreaValue?.ObjectDefinition.IsSubtypeOf(_objectTree.Area) is not true)
            throw new Exception("bad area");

        //Default turf
        var defaultTurf = worldDefinition.Variables["turf"];
        if (!defaultTurf.TryGetValueAsType(out var defaultTurfValue) &&
            defaultTurf.TryGetValueAsFloatCoerceNull(out var turfInt) && turfInt == 0) //TODO: Properly handle disabling default turf
            defaultTurfValue = _objectTree.Turf;
        if(defaultTurfValue?.ObjectDefinition.IsSubtypeOf(_objectTree.Turf) is not true)
            throw new Exception("bad turf");

        _defaultArea = new MapObjectJson(defaultAreaValue.Id);
        _defaultTurf = new MapObjectJson(defaultTurfValue.Id);
    }

    private readonly Dictionary<Vector2i, Tile> _lastTile = new();

    public void UpdateTiles() {
        foreach (Level level in _levels) {
            if (level.QueuedTileUpdates.Count == 0)
                continue;

            var t = GridProbe.Start();
            var queued = level.QueuedTileUpdates;
            // A grid with no tiles yet: an empty tile is no change (and an empty grid is deleted)
            var noTiles = level.Grid.Comp.ChunkCount == 0;
            if ((queued.Count > 4096 || noTiles) && !LegacyShipLevelTiles) {
                // A place set more than once in a tick: the last counts (a new ship level sets and clears each turf)
                _lastTile.Clear();
                foreach (var (pos, tile) in queued)
                    _lastTile[pos] = tile;
                queued.Clear();
                foreach (var (pos, tile) in _lastTile) {
                    if (!noTiles || !tile.IsEmpty)
                        queued.Add((pos, tile));
                }

                if (queued.Count == 0)
                    continue;
            }

            GridProbe.Count("tiles.set_count", queued.Count);
            _mapSystem.SetTiles(level.Grid, queued);
            queued.Clear();
            // The map load queues every tile of a level once (14 MB on /tg/); later changes are a few a tick
            if (queued.Capacity > 16384)
                queued.TrimExcess();
            GridProbe.Add("tiles.set", t);
        }
    }

    public void LoadMaps(List<DreamMapJson>? maps) {
        var world = _dreamManager.WorldInstance;
        var maxX = (int)world.ObjectDefinition.Variables["maxx"].UnsafeGetValueAsFloat();
        var maxY = (int)world.ObjectDefinition.Variables["maxy"].UnsafeGetValueAsFloat();
        var maxZ = (int)world.ObjectDefinition.Variables["maxz"].UnsafeGetValueAsFloat();

        if (maps != null) {
            foreach (var map in maps) {
                maxX = Math.Max(maxX, map.MaxX);
                maxY = Math.Max(maxY, map.MaxY);
                maxZ = Math.Max(maxZ, map.MaxZ);
            }
        }

        // BYOND makes one level when maxx and maxy are set without maxz or a map
        if (maxZ < 1 && maxX > 0 && maxY > 0)
            maxZ = 1;

        Size = new Vector2i(maxX, maxY);
        SetZLevels(maxZ);

        if (maps != null) {
            _jsonMaps = maps;

            // Load turfs and areas of compiled-in maps, recursively calling <init>, but suppressing all New
            foreach (var map in maps) {
                foreach (MapBlockJson block in map.Blocks) {
                    LoadMapAreasAndTurfs(block, map.CellDefinitions);
                }
            }
        }
    }

    public void InitializeAtoms() {
        // Call New() on all /area in this particular order, each with waitfor=FALSE
        var seenAreas = new HashSet<DreamObject>();
        for (var z = 1; z <= Levels; ++z) {
            for (var y = 1; y <= Size.Y; ++y) {
                for (var x = 1; x <= Size.X; ++x) {
                    var area = _levels[z - 1].Cells[x - 1, y - 1].Area;
                    if (seenAreas.Add(area)) {
                        area.SpawnProc("New").Dispose();
                    }
                }
            }
        }

        // Also call New() on all /area not in the grid.
        // This may call New() a SECOND TIME. This is intentional.
        foreach (var thing in _atomManager.EnumerateAtoms(_objectTree.Area)) {
            if (seenAreas.Add(thing)) {
                thing.SpawnProc("New").Dispose();
            }
        }

        // Call New() on all /turf in the grid, each with waitfor=FALSE
        for (var z = 1; z <= Levels; ++z) {
            for (var y = Size.Y; y >= 1; --y) {
                for (var x = Size.X; x >= 1; --x) {
                    _levels[z - 1].Cells[x - 1, y - 1].Turf.SpawnProc("New").Dispose();
                }
            }
        }

        if (_jsonMaps != null) {
            // new() up /objs and /mobs from compiled-in maps
            foreach (var map in _jsonMaps) {
                foreach (MapBlockJson block in map.Blocks) {
                    LoadMapObjectsAndMobs(block, map.CellDefinitions);
                }
            }

            // No longer needed
            _jsonMaps = null;
        }

        _editedDefinitions.Clear();
        _atomsInitialized = true;
    }

    /// <summary>After the map load a new level's tiles wait for the tick's UpdateTiles(): a ship takes the level in the
    /// same tick (use_level) and its tile bounds clear them before any is sent</summary>
    private bool _atomsInitialized;

    private void SetTurf(Vector2i pos, int z, DreamObjectDefinition type, DreamProcArguments creationArguments, DreamObject? usr = null) {
        if (IsInvalidCoordinate(pos, z))
            throw new ArgumentException("Invalid coordinates");

        var cell = _levels[z - 1].CellOrNull(pos.X, pos.Y) ?? throw new ArgumentException("No turf there");

        cell.Turf.SetTurfType(type);
        TurfStamp++;

        if (!_defaultTurfAppearanceCache.TryGetValue(cell.Turf.ObjectDefinition, out var appearance)) {
            var mutable = _atomManager.GetAppearanceFromDefinition(cell.Turf.ObjectDefinition);

            appearance = _appearanceSystem.AddAppearance(mutable);
            _defaultTurfAppearanceCache.Add(cell.Turf.ObjectDefinition, appearance);
        }

        if (cell.Turf.Appearance is { VisContents.Length: > 0 } oldAppearance) {
            // vis_contents stays through a type change
            using var kept = appearance.ToMutable();
            kept.VisContents.AddRange(oldAppearance.VisContents);
            SetTurfAppearance(cell.Turf, kept);
        } else {
            SetTurfAppearance(cell.Turf, appearance);
        }

        cell.Turf.InitSpawn(creationArguments, usr);
    }

    public void SetTurf(DreamObjectTurf turf, DreamObjectDefinition type, DreamProcArguments creationArguments, DreamObject? usr = null) {
        turf.RunDelOverride(); // Runs the old turf's Del()
        if (turf.Deleted) {
            creationArguments.Dispose();
            return;
        }

        SetTurf((turf.X, turf.Y), turf.Z, type, creationArguments, usr);
    }

    public void ResetTurf(DreamObjectTurf turf) {
        var type = _objectTree.GetTreeEntry(_defaultTurf.Type).ObjectDefinition;
        SetTurf(turf, type, new DreamProcArguments(new DreamValue(turf)));
    }

    public void SetTurfAppearance(DreamObjectTurf turf, ImmutableAppearance appearance) {
        appearance.EnabledMouseEvents = _atomManager.GetEnabledMouseEvents(turf);

        var level = _levels[turf.Z - 1];
        var turfId = appearance.MustGetId();
        var turfPos = new Vector2i(turf.X, turf.Y);
        if (level.TileBounds is not { } bounds || InBounds(bounds, turfPos))
            level.QueuedTileUpdates.Add( (turfPos, SeenThrough(level, turf) ? Tile.Empty : new Tile((int)turfId)) );
        if ((turf.Appearance?.Opacity ?? false) != appearance.Opacity)
            ViewCache.OpacityChanged();
        turf.Appearance = appearance;
    }

    public void SetTurfAppearance(DreamObjectTurf turf, MutableAppearance appearance) {
        var immutable = _appearanceSystem.AddAppearance(appearance);

        SetTurfAppearance(turf, immutable);
    }

    public void SetAreaAppearance(DreamObjectArea area, MutableAppearance appearance) {
        appearance.AppearanceFlags |= AppearanceFlags.ResetColor | AppearanceFlags.ResetAlpha | AppearanceFlags.ResetTransform;
        area.Appearance  = _appearanceSystem.AddAppearance(appearance);
        AreaSystem?.AppearanceChanged(area);
    }

    public void TileAreaChanged(DreamObjectTurf turf) {
        AreaSystem?.TileChanged(turf);
    }

    private ServerAreaSystem? AreaSystem {
        get {
            if (field is null)
                _entitySystemManager.TryGetEntitySystem(out field);
            return field;
        }
    }

    public bool TryGetCellAt(Vector2i pos, int z, [NotNullWhen(true)] out Cell? cell) {
        if (IsInvalidCoordinate(pos, z) || !_levels.TryGetValue(z - 1, out var level)) {
            cell = null;
            return false;
        }

        cell = level.CellOrNull(pos.X, pos.Y);
        return cell != null;
    }

    public bool TryGetTurfAt(Vector2i pos, int z, [NotNullWhen(true)] out DreamObjectTurf? turf) {
        if (TryGetCellAt(pos, z, out var cell)) {
            turf = cell.Turf;
            return true;
        }

        turf = null;
        return false;
    }

    public DreamList CreateTurfsBlock(int startX, int startY, int startZ, int endX, int endY, int endZ) {
        int valueCount = (endX - startX + 1) * (endY - startY + 1) * (endZ - startZ + 1);
        var values = new DreamValue[valueCount];
        var valueIndex = 0;

        for (int z = startZ; z <= endZ; z++) {
            var level = _levels[z - 1];

            for (int y = startY; y <= endY; y++) {
                for (int x = startX; x <= endX; x++) {
                    if (level.CellOrNull(x, y) is { } cell) // A ship level has turfs only round its ship
                        values[valueIndex++] = new(cell.Turf);
                }
            }
        }

        if (valueIndex < valueCount)
            Array.Resize(ref values, valueIndex);
        return new DreamList(_objectTree.List.ObjectDefinition, values, null);
    }

    //Returns an area loaded by a DMM
    //Does not include areas created by DM code
    private DreamObjectArea GetOrCreateArea(MapObjectJson prototype) {
        if (!_areas.TryGetValue(prototype, out DreamObjectArea? area)) {
            var definition = CreateMapObjectDefinition(prototype);
            area = new DreamObjectArea(definition);
            area.InitSpawn(new());
            _areas.Add(prototype, area);
        }

        return area;
    }

    /// <summary>The map got smaller: the turf goes, then what was on it, at no loc by then (BYOND)</summary>
    private void DeleteCell(Level level, Cell cell, Vector2i pos) {
        cell.Turf.HardDelete();
        cell.Area.Turfs.Remove(cell.Turf);
        cell.Area.ResetCoordinateCache();
        _mapSystem.SetTile(level.Grid, pos, Tile.Empty);
        foreach (var movable in cell.Movables.ToArray()) {
            // A Del() before it can have deleted or moved it
            if (!movable.Deleted && movable.Loc == cell.Turf)
                movable.DeleteFromLoc();
        }
    }

    public void SetWorldSize(Vector2i size) {
        ViewCache.OpacityChanged(); // Tiles that exist change
        Vector2i oldSize = Size;
        _dreamManager.StallLog?.Event($"map size {oldSize.X}x{oldSize.Y} -> {size.X}x{size.Y}");

        var newX = Math.Max(oldSize.X, size.X);
        var newY = Math.Max(oldSize.Y, size.Y);

        Size = (newX, newY);

        if(Size.X > oldSize.X || Size.Y > oldSize.Y) {
            foreach (Level existingLevel in _levels) {
                if (existingLevel.Sparse) // A ship level keeps its window
                    continue;
                var oldCells = existingLevel.Cells;

                existingLevel.Cells = new Cell[Size.X, Size.Y];
                existingLevel.Window = new Box2i(1, 1, Size.X, Size.Y);
                for (var x = 1; x <= Size.X; x++) {
                    for (var y = 1; y <= Size.Y; y++) {
                        if (x <= oldSize.X && y <= oldSize.Y) {
                            existingLevel.Cells[x - 1, y - 1] = oldCells[x - 1, y - 1];
                            continue;
                        }

                        var defaultTurfDef = _objectTree.GetTreeEntry(_defaultTurf.Type).ObjectDefinition;
                        var defaultTurf = new DreamObjectTurf(defaultTurfDef, x, y, existingLevel.Z);
                        var cell = new Cell(DefaultArea, defaultTurf);
                        defaultTurf.Cell = cell;
                        existingLevel.Cells[x - 1, y - 1] = cell;
                        SetTurf(new Vector2i(x, y), existingLevel.Z, defaultTurfDef, new());
                        defaultTurf.DecRef();
                    }
                }
            }
        }

        if (Size.X > size.X || Size.Y > size.Y) {
            Size = size;

            foreach (Level existingLevel in _levels) {
                if (existingLevel.Sparse)
                    continue;
                var oldCells = existingLevel.Cells;

                existingLevel.Cells = new Cell[size.X, size.Y];
                existingLevel.Window = new Box2i(1, 1, size.X, size.Y);
                // All kept cells first: Del() of what goes can look at any turf
                for (var x = 1; x <= size.X; x++) {
                    for (var y = 1; y <= size.Y; y++)
                        existingLevel.Cells[x - 1, y - 1] = oldCells[x - 1, y - 1];
                }

                for (var y = 1; y <= oldSize.Y; y++) {
                    for (var x = 1; x <= oldSize.X; x++) {
                        if (x > size.X || y > size.Y)
                            DeleteCell(existingLevel, oldCells[x - 1, y - 1], new Vector2i(x, y));
                    }
                }
            }
        }

        ViewCache.OpacityChanged(); // New turfs ran DM code, which can look at views
    }

    public void SetZLevels(int levels) => SetZLevels(levels, null);

    /// <summary>New levels get these tile bounds before their turfs are made: a ship's level then queues no tile for
    /// each of its map-size turfs (PERF-44: 130,000 tiles set and cleared at a ship's first undock on /tg/)</summary>
    private void SetZLevels(int levels, Box2i? tileBounds) {
        ViewCache.OpacityChanged(); // Tiles that exist change
        levels = Math.Max(levels, 0);
        if (levels != Levels)
            _dreamManager.StallLog?.Event($"z levels {Levels} -> {levels} (a map template or level load)");

        if (levels > Levels) {
            var defaultTurfDef = _objectTree.GetTreeEntry(_defaultTurf.Type).ObjectDefinition;

            for (int z = Levels + 1; z <= levels; z++) {
                MapId mapId = new(z);
                _mapSystem.CreateMap(mapId);

                var grid = _mapSystem.CreateGridEntity(mapId);
                _levelSystem.SetLevel(grid, z, 0);
                Level level = new Level(z, grid, mapId, defaultTurfDef, DefaultArea, Size);
                level.TileBounds = tileBounds;
                _levels.Add(level);

                for (int x = 1; x <= Size.X; x++) {
                    for (int y = 1; y <= Size.Y; y++) {
                        Vector2i pos = (x, y);

                        SetTurf(pos, z, defaultTurfDef, new());
                    }
                }
            }

            if (!_atomsInitialized || LegacyShipLevelTiles)
                UpdateTiles();
        } else if (levels < Levels) {
            // TODO: the maps and grids of the removed levels stay (they always did: this loop ran from the new count)
            _levels.RemoveRange(levels, Levels - levels);
        }

        ViewCache.OpacityChanged(); // New turfs ran DM code, which can look at views
    }

    private static bool InBounds(Box2i bounds, Vector2i pos) {
        return pos.X >= bounds.Left && pos.X <= bounds.Right && pos.Y >= bounds.Bottom && pos.Y <= bounds.Top;
    }

    private bool IsInvalidCoordinate(Vector2i pos, int z) {
        return pos.X < 1 || pos.X > Size.X ||
               pos.Y < 1 || pos.Y > Size.Y ||
               z < 1 || z > Levels;
    }

    private void LoadMapAreasAndTurfs(MapBlockJson block, Dictionary<string, CellDefinitionJson> cellDefinitions) {
        int blockX = 1;
        int blockY = 1;

        // Order here doesn't really matter because it's not observable.
        foreach (string cell in block.Cells) {
            CellDefinitionJson cellDefinition = cellDefinitions[cell];
            DreamObjectArea area = GetOrCreateArea(cellDefinition.Area ?? _defaultArea);

            Vector2i pos = (block.X + blockX - 1, block.Y + block.Height - blockY);

            _levels[block.Z - 1].Cells[pos.X - 1, pos.Y - 1].Area = area;
            SetTurf(pos, block.Z, CreateMapObjectDefinition(cellDefinition.Turf ?? _defaultTurf), new());

            blockX++;
            if (blockX > block.Width) {
                blockX = 1;
                blockY++;
            }
        }
    }

    private void LoadMapObjectsAndMobs(MapBlockJson block, Dictionary<string, CellDefinitionJson> cellDefinitions) {
        // The order we call New() here should be (1,1), (2,1), (1,2), (2,2)
        int blockY = block.Y;
        foreach (var row in block.Cells.Chunk(block.Width).Reverse()) {
            int blockX = block.X;
            foreach (var cell in row) {
                CellDefinitionJson cellDefinition = cellDefinitions[cell];

                if (TryGetTurfAt((blockX, blockY), block.Z, out var turf)) {
                    foreach (MapObjectJson mapObject in cellDefinition.Objects) {
                        var objDef = CreateMapObjectDefinition(mapObject);

                        // TODO: Use modified types during compile so this hack isn't necessary
                        DreamObject obj;
                        if (objDef.IsSubtypeOf(_objectTree.Mob)) {
                            obj = new DreamObjectMob(objDef);
                        } else if (objDef.IsSubtypeOf(_objectTree.Movable)) {
                            obj = new DreamObjectMovable(objDef);
                        } else if (objDef.IsSubtypeOf(_objectTree.Atom)) {
                            obj = new DreamObjectAtom(objDef);
                        } else {
                            obj = new DreamObject(objDef);
                        }

                        obj.InitSpawn(new(new DreamValue(turf)));
                        obj.DecRef();
                    }
                }

                ++blockX;
            }

            ++blockY;
        }
    }

    private DreamObjectDefinition CreateMapObjectDefinition(MapObjectJson mapObject) {
        DreamObjectDefinition definition = _objectTree.GetObjectDefinition(mapObject.Type);
        if (mapObject.VarOverrides?.Count > 0) {
            // Each thing the map places with these edits gets the same one
            if (_editedDefinitions.TryGetValue(mapObject, out var made))
                return made;

            definition = new DreamObjectDefinition(definition);
            _editedDefinitions.Add(mapObject, definition);

            foreach (KeyValuePair<string, object?> varOverride in mapObject.VarOverrides) {
                if (definition.HasVariable(varOverride.Key)) {
                    using var overrideValue = _objectTree.GetDreamValueFromJsonElement(varOverride.Value);

                    definition.SetVariableDefinition(varOverride.Key, overrideValue);
                    overrideValue.IncRef();
                }
            }
        }

        return definition;
    }

    public EntityUid GetZLevelEntity(int z) {
        return _levels[z - 1].Grid.Owner;
    }

    public bool TryGetLevel(int z, [NotNullWhen(true)] out Level? level) {
        return _levels.TryGetValue(z - 1, out level);
    }

    public int GetZOfGrid(EntityUid grid, TransformComponent? xform = null) {
        return _levelSystem.GetZ(grid, xform);
    }

    public MapCoordinates LevelToMap(int z, Vector2 position) {
        if (!_levels.TryGetValue(z - 1, out var level))
            return new MapCoordinates(position, new MapId(z));
        if (level.HostZ == 0)
            return new MapCoordinates(position, level.MapId);

        return new MapCoordinates(Vector2.Transform(position, _transformSystem.GetWorldMatrix(level.Grid.Owner)), level.MapId);
    }

    /// <summary>
    /// Mobs on the turfs within distance (a square, as BYOND ranges are) and in their contents. Walks the cells:
    /// the engine's range query also visited every item on the turfs, which made hearers() most of TGMC's spawn time.
    /// </summary>
    public IEnumerable<DreamObjectMob> GetMobsInRange((int X, int Y, int Z) loc, int distance) {
        if (!_levels.TryGetValue(loc.Z - 1, out var level))
            return [];

        var mobs = new List<DreamObjectMob>();
        var w = level.Window;
        for (int x = Math.Max(w.Left, loc.X - distance); x <= Math.Min(w.Right, loc.X + distance); x++) {
            for (int y = Math.Max(w.Bottom, loc.Y - distance); y <= Math.Min(w.Top, loc.Y + distance); y++) {
                if (level.CellOrNull(x, y) is not { } cell)
                    continue;
                foreach (var movable in cell.Movables) {
                    if (movable is DreamObjectMob mob)
                        mobs.Add(mob);
                    movable.CollectContainedMobs(mobs);
                }
            }
        }

        return mobs;
    }
}

public interface IDreamMapManager {
    /// <summary>
    /// A DM z-level: a grid of cells. Its engine grid has a tile for each turf, grid tile (x, y) = turf (x, y). The
    /// grid sits on <see cref="MapId"/>: the level's own map at the origin, or (<see cref="HostZ"/>) the map of
    /// another level at any place and angle.
    /// </summary>
    public sealed class Level {
        public readonly int Z;
        public readonly Entity<MapGridComponent> Grid;
        /// <summary>The engine map this level made for itself</summary>
        public readonly MapId OwnMap;
        /// <summary>The engine map the grid is on now</summary>
        public MapId MapId;
        /// <summary>The level whose map the grid is on, 0 for its own map</summary>
        public int HostZ;
        /// <summary>When set, only turfs in these bounds (inclusive) have grid tiles</summary>
        public Box2i? TileBounds;
        /// <summary>The level of a ship of the SS14 model (od_grid ss14): od_ship_block 0 turfs on it are not hull</summary>
        public bool ShipModel;
        /// <summary>The places that may hold a cell (inclusive). A normal level: all of the map. A ship level (Sparse):
        /// only the ship's box and a margin; places outside have no turf, and so may places inside.</summary>
        public Box2i Window;
        public bool Sparse;
        /// <summary>Indexed from the window's corner: use the indexer or <see cref="CellOrNull"/></summary>
        public Cell[,] Cells;
        public readonly List<(Vector2i, Tile)> QueuedTileUpdates = new();

        public Cell this[int x, int y] {
            get => Cells[x - Window.Left, y - Window.Bottom];
            set => Cells[x - Window.Left, y - Window.Bottom] = value;
        }

        public Cell? CellOrNull(int x, int y) {
            int i = x - Window.Left, j = y - Window.Bottom;
            if (i < 0 || j < 0 || i >= Cells.GetLength(0) || j >= Cells.GetLength(1))
                return null;
            return Cells[i, j];
        }

        /// <summary>A ship level with no cells yet</summary>
        public Level(int z, Entity<MapGridComponent> grid, MapId mapId) {
            Z = z;
            Grid = grid;
            OwnMap = mapId;
            MapId = mapId;
            Sparse = true;
            Window = new Box2i(1, 1, 0, 0);
            Cells = new Cell[0, 0];
        }

        public Level(int z, Entity<MapGridComponent> grid, MapId mapId, DreamObjectDefinition turfType, DreamObjectArea area, Vector2i size) {
            Z = z;
            Grid = grid;
            OwnMap = mapId;
            MapId = mapId;

            Window = new Box2i(1, 1, size.X, size.Y);
            Cells = new Cell[size.X, size.Y];
            for (int x = 0; x < size.X; x++) {
                for (int y = 0; y < size.Y; y++) {
                    var turf = new DreamObjectTurf(turfType, x + 1, y + 1, z);
                    var cell = new Cell(area, turf);

                    turf.Cell = cell;
                    Cells[x, y] = cell;
                    turf.DecRef();
                }
            }
        }
    }

    public sealed class Cell {
        public DreamObjectArea Area {
            get => _area;
            set {
                _area.Turfs.Remove(Turf);
                _area.ResetCoordinateCache();

                var oldArea = _area;
                _area = value;
                _area.Turfs.Add(Turf);
                _area.ResetCoordinateCache();

                Turf.OnAreaChange(oldArea);
            }
        }

        public readonly DreamObjectTurf Turf;
        /// <summary>The movables on the turf; a shared empty one until the first comes (most cells never get one)</summary>
        public ContentsOrder Movables => _movables ?? ContentsOrder.Empty;

        /// <summary>For Enter(): the cell's own list, made now if needed</summary>
        public ContentsOrder MovablesToChange => _movables ??= new();

        private ContentsOrder? _movables;

        /// <summary>Movables on another turf whose bounds cover this one. turf.contents lists them after Movables.</summary>
        public List<DreamObjectMovable>? Covering;

        /// <summary>For the view code: if the turf or a movable in it is opaque. See <see cref="ViewCache.IsOpaque"/>.</summary>
        public long ViewOpacity;

        private DreamObjectArea _area;

        public Cell(DreamObjectArea area, DreamObjectTurf turf) {
            Turf = turf;
            Turf.IncRef();
            _area = area;
            Area = area;
        }
    }

    public Vector2i Size { get; }
    public int Levels { get; }
    public DreamObjectArea DefaultArea { get; }

    public void Initialize();
    public void LoadMaps(List<DreamMapJson>? maps);
    public void InitializeAtoms();
    public void UpdateTiles();

    public void SetTurf(DreamObjectTurf turf, DreamObjectDefinition type, DreamProcArguments creationArguments, DreamObject? usr = null);
    /// <summary>Replaces the turf with a new world.turf</summary>
    public void ResetTurf(DreamObjectTurf turf);
    public void SetTurfAppearance(DreamObjectTurf turf, ImmutableAppearance appearance);
    public void SetTurfAppearance(DreamObjectTurf turf, MutableAppearance appearance);
    public void SetAreaAppearance(DreamObjectArea area, MutableAppearance appearance);
    public void TileAreaChanged(DreamObjectTurf turf);
    public bool TryGetCellAt(Vector2i pos, int z, [NotNullWhen(true)] out Cell? cell);
    public bool TryGetTurfAt(Vector2i pos, int z, [NotNullWhen(true)] out DreamObjectTurf? turf);
    public DreamList CreateTurfsBlock(int startX, int startY, int startZ, int endX, int endY, int endZ);
    public void SetZLevels(int levels);
    public void SetWorldSize(Vector2i size);
    public EntityUid GetZLevelEntity(int z);
    public bool TryGetLevel(int z, [NotNullWhen(true)] out Level? level);
    /// <summary>The z-level of a grid entity</summary>
    public int GetZOfGrid(EntityUid grid, TransformComponent? xform = null);
    /// <summary>A point of a level (in its tiles) on the engine map its grid is on</summary>
    public MapCoordinates LevelToMap(int z, Vector2 position);

    /// <summary>A ship flies (or makes its final dock approach): get_step() and loc changes ask about its hull</summary>
    public bool HasMovingGrids => false;
    /// <summary>get_step() from level fromZ to place to, across the hull of a flying ship (see DreamMapManager.Boarding)</summary>
    public DreamObjectTurf? StepAcrossHull(int fromZ, Vector2i to, DreamObjectMovable? movable = null) =>TryGetTurfAt(to, fromZ, out var turf) ? turf : null;
    /// <summary>A turf of a flying ship's level that is not its hull: the turf at that place in the world. Else null.</summary>
    public DreamObjectTurf? OffHullTurf(DreamObjectTurf turf, DreamObjectMovable movable) => null;
    /// <summary>PHYS-2: a move from a moving ship's level to its host turf: the hull's velocity there, else zero</summary>
    public Vector2 HullVelocityOff(int fromZ, DreamObjectTurf to) => Vector2.Zero;
    /// <summary>get_step(movable, dir) of the code: the dir it steps in, after a held key's latch (SHUTTLE-12)</summary>
    public int KeyStepDir(DreamObjectMovable movable, int dir, bool use) => dir;
    /// <summary>The game turned the dirs this movable steps in this tick into its level's frame itself</summary>
    public void KeyTurned(DreamObjectMovable movable) { }
    /// <summary>get_step(movable, dir) gave to: false when it is half of a key's diagonal step that goes back onto the
    /// level the key was pressed in (SHUTTLE-12); the step is then the movable's own turf</summary>
    public bool KeyStepAllowed(DreamObjectMovable movable, int dir, DreamObjectTurf? to) => true;
    /// <summary>A movable went from a turf of fromZ to a turf of toZ: dir turns with the frame (SHUTTLE-12)</summary>
    public void AfterTurfMove(DreamObjectMovable movable, int fromZ, int toZ) { }
    /// <summary>Two places on different levels in one world (a flying ship's level and its host, or two such ships)
    /// become their host tiles: true then, or when on one level. Else false, and they stay as they are.</summary>
    public bool SameWorld(ref (int X, int Y, int Z) a, ref (int X, int Y, int Z) b) => a.Z == b.Z;
    /// <summary>b on another level of a's world (a flying ship and its host) becomes the tile of a's level under its
    /// centre: true then, or when on a's level. Else false, b unchanged (SHUTTLE-10: get_dir() in a's frame).</summary>
    public bool InFrameOf((int X, int Y, int Z) a, ref (int X, int Y, int Z) b) => a.Z == b.Z;
    /// <summary>A point of level fromZ as a point of level toZ, if both are one world now</summary>
    public bool TryMapPoint(int fromZ, Vector2 p, int toZ, out Vector2 q) {
        q = p;
        return fromZ == toZ;
    }
    /// <summary>locate_world(): the turf at place at of level z in the world: a flying ship's hull there, else the
    /// host turf; off a flying ship's hull on its level, the turf at that place in the world</summary>
    public DreamObjectTurf? LocateWorld(int z, Vector2i at) => TryGetTurfAt(at, z, out var turf) ? turf : null;
    /// <summary>view() / range() places in world space while a ship flies near (DreamMapManager.Sight), else null</summary>
    public DreamMapManager.WorldSight? GetWorldSight((int X, int Y, int Z) eye, int width, int height, bool sight, bool ignoreLight) => null;
    public void ReturnWorldSight(DreamMapManager.WorldSight sight) { }

    public IEnumerable<DreamObjectMob> GetMobsInRange((int X, int Y, int Z) loc, int distance);

    public IEnumerable<AtomDirection> CalculateSteps((int X, int Y, int Z) loc, (int X, int Y, int Z) dest, int targetDistance, int maxSteps, DreamObjectAtom? mover = null);
}
