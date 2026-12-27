using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Procs.Native;
using OpenDreamRuntime.Rendering;
using OpenDreamShared.Dream;
using Robust.Shared.Map;

namespace OpenDreamRuntime.Objects.Types;

[Virtual]
public class DreamObjectMovable : DreamObjectAtom {
    public EntityUid Entity;
    public readonly DMISpriteComponent SpriteComponent;
    public DreamObjectAtom? Loc;

    // SHUTTLE-12 held-key latch (DreamMapManager.KeyStepDir): the dir of the last get_step(src, dir) and its tick; a
    // key held through a frame change, the level it was pressed in, and the tick it was last used; the dir the last
    // key's get_step stepped in, and whether that step went onto another level
    internal int StepKey, KeyLatch, KeyLatchFromZ, StepKeyResult;
    internal uint StepKeyTick, KeyLatchTick, KeyTurnedTick;
    internal bool KeyStepCrossed;

    // In a container: the turf of the outermost one. The world position was the same while each level was at its
    // map's origin; a level on another level's map is not.
    public Vector2i Position => OuterTurf() is { } turf
        ? (turf.X, turf.Y)
        : (Vector2i?)TransformSystem?.GetWorldPosition(_transformComponent) ?? (0, 0);
    public int X => Position.X;
    public int Y => Position.Y;
    public int Z => OuterTurf() is { } turf ? turf.Z : (int)_transformComponent.MapID;

    private DreamObjectTurf? OuterTurf() {
        var loc = Loc;
        for (var depth = 0; loc is DreamObjectMovable movable && depth < 64; depth++)
            loc = movable.Loc;
        return loc as DreamObjectTurf;
    }

    private readonly TransformComponent _transformComponent;
    private readonly MetaDataComponent _metaDataComponent;

    /// <summary>Mobs in this movable's contents, at any depth</summary>
    public void CollectContainedMobs(List<DreamObjectMob> mobs) {
        if (Inside is not { Count: > 0 } inside)
            return;

        foreach (var movable in inside) {
            if (movable is DreamObjectMob mob)
                mobs.Add(mob);
            movable.CollectContainedMobs(mobs);
        }
    }

    /// <summary>Movables with this as loc, in BYOND's contents order. Null until something comes in.</summary>
    public ContentsOrder? Inside;

    // Made on first read of contents; it is a view of Inside
    private MovableContentsList? _contents;
    private MovableContentsList Contents => _contents ??= new(ObjectTree.List.ObjectDefinition, this);
    private string? _screenLoc;
    private double? _boundX;
    private double? _boundY;
    private double? _boundWidth;
    private double? _boundHeight;
    private bool _hasLocRef;
    // Turfs other than loc that the bounds cover
    private List<DreamObjectTurf>? _coveredTurfs;

    public bool HasLocRef => _hasLocRef;

    /// <summary>The atom that refused the last Enter() of a Move(), so Move() can Bump() it</summary>
    public DreamObject? MoveBlocker;

    private string? ScreenLoc {
        get => _screenLoc;
        set => SetScreenLoc(value);
    }

    public DreamObjectParticles? Particles {
        get;
        set {
            if(field == value)
                return;

            // Detach first, DecRef last: the DecRef can delete the old particles, and their deletion sets
            // Particles = null again on each owner. Done in the other order, that inner call cleared the owners
            // and RemoveOwner() hit a null list (TGMC particle_holder Destroy).
            var old = field;
            field = value;
            old?.RemoveOwner(this);

            if(value is not null) {
                value.AddOwner(this);
                value.IncRef();
            }

            old?.DecRef();
        }
    }

    public DreamObjectMovable(DreamObjectDefinition objectDefinition) : base(objectDefinition) {
        Entity = AtomManager.CreateMovableEntity(this);
        SpriteComponent = EntityManager.GetComponent<DMISpriteComponent>(Entity);
        // Bounds set at compile time
        _boundX = DefinitionBound("bound_x");
        _boundY = DefinitionBound("bound_y");
        _boundWidth = DefinitionBound("bound_width");
        _boundHeight = DefinitionBound("bound_height");
        UpdateSpriteBounds();

        _transformComponent = EntityManager.GetComponent<TransformComponent>(Entity);
        _metaDataComponent = EntityManager.GetComponent<MetaDataComponent>(Entity);
    }

    public override void Initialize(DreamProcArguments args) {
        base.Initialize(args);

        ObjectDefinition.Variables["screen_loc"].TryGetValueAsString(out var screenLoc);
        ScreenLoc = screenLoc;

        if (EntityManager.TryGetComponent(Entity, out MetaDataComponent? metaData)) {
            MetaDataSystem?.SetEntityName(Entity, GetDisplayName(), metaData);
            MetaDataSystem?.SetEntityDescription(Entity, GetRTEntityDesc(), metaData);
        }

        args.GetArgument(0).TryGetValueAsDreamObject<DreamObjectAtom>(out var loc);
        SetLoc(loc); //loc is set before /New() is ever called
    }

    private DreamObjectTurf? FirstTurfOf(DreamObjectArea area) {
        // We don't actually keep track of area turfs currently, so look through every turf
        for (int z = 1; z <= DreamMapManager.Levels; z++) {
            for (int y = 1; y <= DreamMapManager.Size.Y; y++) {
                for (int x = 1; x <= DreamMapManager.Size.X; x++) {
                    if (DreamMapManager.TryGetCellAt((x, y), z, out var cell) && cell.Area == area)
                        return cell.Turf;
                }
            }
        }

        return null;
    }

    protected override void DeleteContents() {
        // From the start each time: a Del() can move the others out or put new things in
        while (Inside is { Count: > 0 } inside)
            inside[0].DeleteFromLoc();
    }

    /// <summary>Deletes it as BYOND does when what it was in goes: at no loc in Del(), with no Exited() or Move()</summary>
    public void DeleteFromLoc() {
        IncRef();
        SetLoc(null);
        Delete();
        DecRef();
    }

    internal override int DropIdleLists() {
        var dropped = base.DropIdleLists();
        if (_contents is not { IsIdleView: true } contents)
            return dropped;

        _contents = null;
        contents.DecRef();
        return dropped + 1;
    }

    protected override void HandleDeletion() {
        SetLoc(null);
        WalkManager.StopWalks(this);
        Particles = null;
        AtomManager.DeleteMovableEntity(this);

        _contents?.DecRef();
        _contents?.Delete();
        base.HandleDeletion();
    }

    protected override bool TryGetVar(string varName, out DreamValue value) {
        switch (varName) {
            // An atom that is not on a turf is at 0,0,0
            case "x":
                value = new(Loc is DreamObjectTurf ? X : 0);
                return true;
            case "y":
                value = new(Loc is DreamObjectTurf ? Y : 0);
                return true;
            case "z":
                value = new(Loc is DreamObjectTurf ? Z : 0);
                return true;
            case "loc":
                Loc?.IncRef();
                value = new(Loc);
                return true;
            case "bound_width":
                value = new(_boundWidth ?? DreamManager.WorldInstance.IconSize);
                return true;
            case "bound_height":
                value = new(_boundHeight ?? DreamManager.WorldInstance.IconSize);
                return true;
            case "bound_x":
                value = new(_boundX ?? 0);
                return true;
            case "bound_y":
                value = new(_boundY ?? 0);
                return true;
            case "screen_loc":
                value = (ScreenLoc != null) ? new(ScreenLoc) : DreamValue.Null;
                return true;
            case "contents":
                Contents.IncRef();
                value = new(Contents);
                return true;
            case "locs":
                DreamList locs = ObjectTree.CreateList();
                switch (Loc) {
                    case DreamObjectTurf turf: {
                        // Row by row from the bottom left, the loc in its place (BYOND)
                        var added = false;
                        if (_coveredTurfs != null) {
                            foreach (var covered in _coveredTurfs) {
                                if (!added && (turf.Y < covered.Y || (turf.Y == covered.Y && turf.X < covered.X))) {
                                    locs.AddValue(new(turf));
                                    added = true;
                                }

                                locs.AddValue(new(covered));
                            }
                        }

                        if (!added)
                            locs.AddValue(new(turf));
                        break;
                    }
                    case not null:
                        locs.AddValue(new(Loc));
                        break;
                }

                value = new DreamValue(locs);
                return true;
            case "particles":
                Particles?.IncRef();
                value = new(Particles);
                return true;
            default:
                return base.TryGetVar(varName, out value);
        }
    }

    protected override void SetVar(string varName, DreamValue value) {
        switch (varName) {
            case "x":
            case "y":
            case "z": {
                int x = (varName == "x") ? value.MustGetValueAsInteger() : X;
                int y = (varName == "y") ? value.MustGetValueAsInteger() : Y;
                int z = (varName == "z") ? value.MustGetValueAsInteger() : Z;

                DreamMapManager.TryGetTurfAt((x, y), z, out var newLoc);
                SetLoc(newLoc);
                break;
            }
            case "loc": {
                // A loc that is not an atom is null, as in BYOND
                value.TryGetValueAsDreamObject<DreamObjectAtom>(out var newLoc);

                SetLoc(newLoc);
                break;
            }
            case "name":
            case "desc": {
                base.SetVar(varName, value); // Let DreamObjectAtom do its own name/desc handling

                if (varName == "name") {
                    MetaDataSystem?.SetEntityName(Entity, GetDisplayName());
                } else {
                    value.TryGetValueAsString(out string? valueStr);

                    MetaDataSystem?.SetEntityDescription(Entity, valueStr ?? string.Empty);
                }

                break;
            }
            case "screen_loc":
                value.TryGetValueAsString(out var screenLoc);

                ScreenLoc = screenLoc;
                break;
            case "bound_x":
                value.TryGetValueAsFloat(out var boundX);
                _boundX = boundX;
                UpdateSpriteBounds();
                break;
            case "bound_y":
                value.TryGetValueAsFloat(out var boundY);
                _boundY = boundY;
                UpdateSpriteBounds();
                break;
            case "bound_width":
                value.TryGetValueAsFloat(out var boundWidth);
                _boundWidth = boundWidth;
                UpdateSpriteBounds();
                break;
            case "step_size":
                // A step size of 0 is the icon size
                value.TryGetValueAsFloat(out var stepSize);
                base.SetVar(varName, stepSize == 0 ? new DreamValue(DreamManager.WorldInstance.IconSize) : value);
                break;
            case "bound_height":
                value.TryGetValueAsFloat(out var boundHeight);
                _boundHeight = boundHeight;
                UpdateSpriteBounds();
                break;
            case "contents":
                Contents.Assign(value);
                break;
            case "particles":
                value.TryGetValueAsDreamObject<DreamObjectParticles>(out var particles);

                Particles = particles;
                break;
            default:
                base.SetVar(varName, value);
                break;
        }
    }

    public void SetLoc(DreamObjectAtom? loc) {
        // An area as a loc is the first turf of the area, by z, then y, then x. Nullspace if it has none.
        if (loc is DreamObjectArea area)
            loc = FirstTurfOf(area);
        // Off a flying ship's hull on its level is the place in the world there (SHUTTLE-4)
        if (loc is DreamObjectTurf toTurf && DreamMapManager.HasMovingGrids && DreamMapManager.OffHullTurf(toTurf, this) is { } worldTurf)
            loc = worldTurf;

        // BYOND ignores a loc that is the movable itself or something in it
        for (var holder = loc as DreamObjectMovable; holder != null; holder = holder.Loc as DreamObjectMovable) {
            if (holder == this)
                return;
        }

        var oldLoc = Loc;
        try {
            ChangeLoc(oldLoc, loc);
        } finally {
            oldLoc?.DecRef(); // Do this last, it can delete the old loc and everything still in it
        }
    }

    private void ChangeLoc(DreamObjectAtom? oldLoc, DreamObjectAtom? loc) {
        var oldMapCell = oldLoc is DreamObjectTurf oldTurf ? oldTurf.Cell : null;
        // PHYS-2: a move ends a rest between tiles (the client's glide starts at the drawn place: it eases back onto
        // the grid); where a drift that starts now takes the step's glide from
        if (loc != oldLoc)
            RestOffset = Vector2.Zero;
        if (oldLoc is DreamObjectTurf moveFrom && loc is DreamObjectTurf moveTo) {
            MoveFrom = (moveFrom.X, moveFrom.Y, moveFrom.Z);
            MoveTick = Map.DreamMapManager.DriftClock;
            // Off a moving ship: a drift that starts now keeps the hull's velocity there
            CarryVelocity = moveFrom.Z != moveTo.Z && DreamMapManager.HasMovingGrids
                ? DreamMapManager.HullVelocityOff(moveFrom.Z, moveTo) : Vector2.Zero;
        }

        loc?.IncRef();
        Loc = loc;
        if (oldLoc is DreamObjectMovable oldHolder)
            oldHolder.Inside?.Leave(this);
        if (loc is DreamObjectMovable newHolder)
            (newHolder.Inside ??= new()).Enter(this);
        // A frame change turns dir; a held step key keeps its world direction (SHUTTLE-12)
        if (oldLoc is DreamObjectTurf fromTurf && loc is DreamObjectTurf intoTurf && (fromTurf.Z != intoTurf.Z || KeyLatch != 0))
            DreamMapManager.AfterTurfMove(this, fromTurf.Z, intoTurf.Z);
        if (_coveredTurfs is { Count: > 0 } || _boundWidth != null || _boundHeight != null || _boundX is not (null or 0d) || _boundY is not (null or 0d))
            UpdateCovering();
        if (TransformSystem == null)
            return;

        // An opaque movable that goes on or off a turf changes what views see
        bool opaque = SpriteComponent?.Appearance?.Opacity ?? false;
        if (oldMapCell?.Movables.Leave(this) == true && opaque)
            ViewCache.OpacityChanged();

        // The entity is gone when a container's deletion took it along. Only the references are left to update.
        if (_transformComponent.Deleted) {
            if (loc is DreamObjectTurf or DreamObjectMovable) {
                if (loc is DreamObjectTurf deadTurf) {
                    deadTurf.Cell.MovablesToChange.Enter(this);
                    if (opaque)
                        ViewCache.OpacityChanged();
                }
                if (!_hasLocRef) {
                    IncRef();
                    _hasLocRef = true;
                }
            } else if (_hasLocRef) {
                ReleaseLocRef();
                _hasLocRef = false;
            }

            return;
        }

        switch (loc) {
            case DreamObjectTurf turf:
                var zLevelEntity = DreamMapManager.GetZLevelEntity(turf.Z);
                if (zLevelEntity != EntityUid.Invalid) {
                    // One move, local to the z-level grid. SetWorldPosition searched for the grid at the point.
                    TransformSystem.SetCoordinates((Entity, _transformComponent, _metaDataComponent), new EntityCoordinates(zLevelEntity, new Vector2(turf.X, turf.Y) + RestOffset));
                }

                turf.Cell.MovablesToChange.Enter(this);
                if (opaque)
                    ViewCache.OpacityChanged();
                if (!_hasLocRef) {
                    IncRef();
                    _hasLocRef = true;
                }
                break;
            case DreamObjectMovable movable:
                // One move. SetParent kept the world position, and a second move set it to zero.
                TransformSystem.SetCoordinates((Entity, _transformComponent, _metaDataComponent), new EntityCoordinates(movable.Entity, Vector2.Zero), Angle.Zero);
                if (!_hasLocRef) {
                    IncRef();
                    _hasLocRef = true;
                }
                break;
            case null:
                // A new entity is already in nullspace. Moving it there again costs a full engine move.
                if (_transformComponent.ParentUid.IsValid())
                    TransformSystem.DetachEntity(Entity, _transformComponent, _metaDataComponent, null);
                if (_hasLocRef) {
                    ReleaseLocRef();
                    _hasLocRef = false;
                }
                break;
            default:
                throw new ArgumentException($"Invalid loc {loc}");
        }
    }

    /// <summary>
    /// The loc turf moved to another place (a shuttle moves cells): the entity goes to the turf's new place, with no
    /// Enter or Exit. True if the bounds cover more turfs than loc (call <see cref="UpdateCoveredTurfs"/> after all
    /// cells moved).
    /// </summary>
    public bool FollowTurf() {
        if (Loc is not DreamObjectTurf turf || TransformSystem == null || _transformComponent.Deleted)
            return _coveredTurfs is { Count: > 0 };

        var level = DreamMapManager.GetZLevelEntity(turf.Z);
        TransformSystem.SetCoordinates((Entity, _transformComponent, _metaDataComponent), new EntityCoordinates(level, new Vector2(turf.X, turf.Y) + RestOffset));
        return _coveredTurfs is { Count: > 0 } || _boundWidth != null || _boundHeight != null;
    }

    /// <summary>PHYS-2: the drift body of this movable (od_drift), or null</summary>
    public Map.DriftBody? Drift;

    /// <summary>PHYS-2: the turf of the last move from one turf to another, and the tick (DreamMapManager.DriftClock)</summary>
    public (int X, int Y, int Z) MoveFrom;
    public long MoveTick = long.MinValue;

    /// <summary>PHYS-2: the last move was off a moving ship: the hull's velocity at the place it came to (tiles a second)</summary>
    public Vector2 CarryVelocity;

    /// <summary>PHYS-2: at rest between tiles after a drift: the place from loc's centre (tiles); a move ends it</summary>
    public Vector2 RestOffset;

    /// <summary>PHYS-2: the entity at a place between tiles on its loc turf's level (tile centres at whole numbers)</summary>
    public void SetDriftPlace(Vector2 place) {
        if (Loc is not DreamObjectTurf turf || TransformSystem == null || _transformComponent.Deleted)
            return;

        var level = DreamMapManager.GetZLevelEntity(turf.Z);
        TransformSystem.SetCoordinates((Entity, _transformComponent, _metaDataComponent), new EntityCoordinates(level, place));
    }

    public void UpdateCoveredTurfs() => UpdateCovering();

    /// <summary>Turfs covered by the bounds, not counting loc</summary>
    public IReadOnlyList<DreamObjectTurf> CoveredTurfs => _coveredTurfs ?? (IReadOnlyList<DreamObjectTurf>)Array.Empty<DreamObjectTurf>();

    private void ReleaseLocRef() {
        if (Deleting && !Deleted) {
            RefCount--;
        } else {
            DecRef();
        }
    }

    private double? DefinitionBound(string name) {
        return ObjectDefinition.Variables.TryGetValue(name, out var value) && value.TryGetValueAsFloat(out var f) ? f : null;
    }

    private void UpdateSpriteBounds() {
        var iconSize = DreamManager.WorldInstance.IconSize;
        var boundX = (int)MathF.Round((float)(_boundX ?? 0));
        var boundY = (int)MathF.Round((float)(_boundY ?? 0));
        var width = (int)MathF.Round((float)(_boundWidth ?? iconSize));
        var height = (int)MathF.Round((float)(_boundHeight ?? iconSize));
        AtomManager.SetMovableBounds(this, (boundX, boundY), (width, height));
        UpdateCovering();
    }

    /// <summary>
    /// Puts this in the Covering list of each turf other than loc that its bounds cover, so turf.contents lists it there
    /// (BYOND does). Row by row from the bottom left, as in locs.
    /// </summary>
    private void UpdateCovering() {
        if (_coveredTurfs != null) {
            foreach (var old in _coveredTurfs)
                old.Cell.Covering?.Remove(this);
            _coveredTurfs.Clear();
        }

        if (Loc is not DreamObjectTurf turf)
            return;

        // The tiles under the bounding box, which starts at bound_x/bound_y from the loc's corner. TGMC's tank hitbox
        // (bound_x/y -32, 96x96) covers the 3x3 tiles around its loc; it took the 3x3 north-east of it (T38).
        var iconSize = DreamManager.WorldInstance.IconSize;
        var left = (_boundX ?? 0) + GetFloatVar("step_x");
        var bottom = (_boundY ?? 0) + GetFloatVar("step_y");
        var x1 = turf.X + (int)Math.Floor(left / iconSize);
        var y1 = turf.Y + (int)Math.Floor(bottom / iconSize);
        var x2 = turf.X + (int)Math.Floor((left + Math.Max(1, _boundWidth ?? iconSize) - 1) / iconSize);
        var y2 = turf.Y + (int)Math.Floor((bottom + Math.Max(1, _boundHeight ?? iconSize) - 1) / iconSize);
        if (x1 == turf.X && x2 == turf.X && y1 == turf.Y && y2 == turf.Y)
            return;

        for (int y = y1; y <= y2; y++) {
            for (int x = x1; x <= x2; x++) {
                if ((x == turf.X && y == turf.Y) || !DreamMapManager.TryGetTurfAt((x, y), turf.Z, out var covered))
                    continue;

                _coveredTurfs ??= new();
                _coveredTurfs.Add(covered);
                (covered.Cell.Covering ??= new()).Add(this);
            }
        }
    }

    public override bool TryGetPixelPosition(out float x, out float y, out int z) {
        x = y = z = 0;
        if (Loc is not DreamObjectTurf)
            return false;

        var iconSize = DreamManager.WorldInstance.IconSize;
        x = (X - 1) * iconSize + GetFloatVar("bound_x") + GetFloatVar("step_x") + 1;
        y = (Y - 1) * iconSize + GetFloatVar("bound_y") + GetFloatVar("step_y") + 1;
        z = Z;
        return true;
    }

    /// <summary>A pixloc moves to its loc and steps. A turf moves to it. Other values move off the map.</summary>
    protected override void ApplyPixLoc(DreamValue value) {
        float stepX = 0, stepY = 0;
        if (value.TryGetValueAsDreamObject<DreamObjectPixloc>(out var pixLoc)) {
            SetLoc(pixLoc.Loc);
            (stepX, stepY) = (pixLoc.StepX, pixLoc.StepY);
        } else if (value.TryGetValueAsDreamObject<DreamObjectTurf>(out var turf)) {
            SetLoc(turf);
        } else {
            SetLoc(null);
        }

        SetVariableValue("step_x", new DreamValue(stepX));
        SetVariableValue("step_y", new DreamValue(stepY));
    }

    private float GetFloatVar(string varName) {
        using var value = GetVariable(varName);

        return value.TryGetValueAsFloatCoerceNull(out var floatValue) ? floatValue : 0;
    }

    private void SetScreenLoc(string? screenLoc) {
        _screenLoc = screenLoc;
        // BYOND doesn't display a screen object without a screen_loc, or with one it can't read
        ScreenLocation? location = null;
        if (!string.IsNullOrEmpty(screenLoc)) {
            try {
                location = new ScreenLocation(screenLoc);
                if (location.Invalid || location.Range?.Invalid == true)
                    location = null;
            } catch (Exception) {
                location = null;
            }
        }

        AtomManager.SetMovableScreenLoc(this, location);
    }
}
