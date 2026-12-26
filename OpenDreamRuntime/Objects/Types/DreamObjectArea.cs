using System.Linq;
using OpenDreamShared.Dream;

namespace OpenDreamRuntime.Objects.Types;

public sealed class DreamObjectArea : DreamObjectAtom {
    // Areas are reference counted, but BYOND never garbage collects them
    public override bool ShouldGarbageCollect => false;

    public int X {
        get {
            UpdateCoordinateCache();
            return _cachedX!.Value;
        }
    }

    public int Y {
        get {
            UpdateCoordinateCache();
            return _cachedY!.Value;
        }
    }

    public int Z {
        get {
            UpdateCoordinateCache();
            return _cachedZ!.Value;
        }
    }

    public ImmutableAppearance Appearance;

    /// <summary>Its number for the clients (ServerAreaSystem); 0 until a client needs it</summary>
    public int AreaId;
    public readonly HashSet<DreamObjectTurf> Turfs;

    private readonly AreaContentsList _contents;

    // Iterating all our turfs to find the one with the lowest coordinates is slow business
    private int? _cachedX, _cachedY, _cachedZ;

    public DreamObjectArea(DreamObjectDefinition objectDefinition) : base(objectDefinition) {
        Appearance = AppearanceSystem?.DefaultAppearance ?? new ImmutableAppearance(MutableAppearance.Default, null);
        Turfs = new();
        _contents = new(ObjectTree.List.ObjectDefinition, this);
        AtomManager.SetAtomAppearance(this, AtomManager.GetAppearanceFromDefinition(ObjectDefinition));
    }

    protected override void DeleteContents() {
        var defaultArea = DreamMapManager.DefaultArea;
        if (defaultArea == this)
            return;

        foreach (var turf in Turfs.ToArray())
            turf.Cell.Area = defaultArea;
    }

    protected override void HandleDeletion() {
        _contents.DecRef();
        _contents.Delete();
        base.HandleDeletion();
    }

    /// <summary>
    /// Forces us to find the up-to-date "lowest" turf on next coordinate var access
    /// </summary>
    public void ResetCoordinateCache() {
        _cachedX = _cachedY = _cachedZ = null;
        _orderedTurfs = null;
    }

    private DreamObjectTurf[]? _orderedTurfs;

    /// <summary>Turfs in BYOND's area.contents order: by z, then y, then x. Made again after Turfs changes.</summary>
    public DreamObjectTurf[] OrderedTurfs {
        get {
            if (_orderedTurfs != null)
                return _orderedTurfs;

            var turfs = new DreamObjectTurf[Turfs.Count];
            Turfs.CopyTo(turfs);
            Array.Sort(turfs, static (a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
            return _orderedTurfs = turfs;
        }
    }

    protected override bool TryGetVar(string varName, out DreamValue value) {
        switch (varName) {
            case "x":
                value = new(X);
                return true;
            case "y":
                value = new(Y);
                return true;
            case "z":
                value = new(Z);
                return true;
            case "contents":
                _contents.IncRef();
                value = new(_contents);
                return true;
            default:
                return base.TryGetVar(varName, out value);
        }
    }

    protected override void SetVar(string varName, DreamValue value) {
        switch (varName) {
            case "x":
            case "y":
            case "z":
                throw new DMException($"Cannot set coordinate var '{varName}' on an area");
            case "contents":
                if (!value.TryGetValueAsIDreamList(out var newContents))
                    throw new Exception($"Cannot set area contents to {value}");

                var oldTurfs = new DreamObjectTurf[Turfs.Count];
                Turfs.CopyTo(oldTurfs);

                foreach (var turf in oldTurfs) {
                    turf.Cell.Area = DreamMapManager.DefaultArea;
                }

                foreach (var entry in newContents.EnumerateValues()) {
                    if (!entry.TryGetValueAsDreamObject<DreamObjectTurf>(out var turf))
                        throw new Exception($"Cannot add {entry} to area contents");

                    turf.Cell.Area = this;
                }
                break;
            default:
                base.SetVar(varName, value);
                break;
        }
    }

    public override void OperatorOutput(DreamValue b) {
        if (b.TryGetValueAsDreamObject<DreamObjectSound>(out _)) {
            // Output the sound to every connection with a mob inside this area
            foreach (var connection in DreamManager.Connections) {
                var mob = connection.Mob;
                if (mob == null)
                    continue;

                if (!DreamMapManager.TryGetCellAt(mob.Position, mob.Z, out var cell))
                    continue;

                if (cell.Area != this)
                    continue;

                connection.OutputDreamValue(b);
            }

            return;
        }

        base.OperatorOutput(b);
    }

    /// <summary>
    /// Updates our cached coordinates with the location of the "lowest" turf, if we don't already have them cached.
    /// <br/>
    /// The "lowest" turf is the turf with the lowest z, y, then x.
    /// </summary>
    private void UpdateCoordinateCache() {
        if (_cachedX != null)
            return;

        foreach (var turf in Turfs) {
            if (_cachedX != null) {
                if (turf.Z > _cachedZ)
                    continue;

                int index = turf.Y * DreamMapManager.Size.X + turf.X;
                if (index >= _cachedY * DreamMapManager.Size.X + _cachedX)
                    continue;
            }

            _cachedX = turf.X;
            _cachedY = turf.Y;
            _cachedZ = turf.Z;
        }

        // 0 if there were no turfs
        _cachedX ??= _cachedY = _cachedZ = 0;
    }
}
