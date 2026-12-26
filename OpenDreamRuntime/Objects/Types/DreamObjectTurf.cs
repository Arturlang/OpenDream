using OpenDreamRuntime.Map;
using OpenDreamRuntime.Procs;
using OpenDreamShared.Dream;

namespace OpenDreamRuntime.Objects.Types;

public sealed class DreamObjectTurf : DreamObjectAtom {
    // A shuttle moves turf objects between cells (DreamMapManager.PutCells): the same turf, a new place
    public int X { get; private set; }
    public int Y { get; private set; }
    public int Z { get; private set; }
    /// <summary>Made on first read: a /tg/ map has 780,000 turfs and few lists of them are read (PERF-12, 71 MB)</summary>
    public TurfContentsList Contents => _contents ??= new TurfContentsList(ObjectTree.List.ObjectDefinition, this);

    private TurfContentsList? _contents;
    public ImmutableAppearance Appearance;
    public IDreamMapManager.Cell Cell;
    public bool IsDense;
    /// <summary>od_ship_block (SHUTTLE-16): 1 a flying hull may not be over it, 0 it may, -1 null: the ship's rule</summary>
    public sbyte ShipBlock = -1;

    public DreamObjectTurf(DreamObjectDefinition objectDefinition, int x, int y, int z) : base(objectDefinition) {
        X = x;
        Y = y;
        Z = z;

        Cell = default!; // NEEDS to be set by DreamMapManager after creation
        Appearance = default!; // This will be set by DreamMapManager
    }

    /// <summary>Only for DreamMapManager, which puts the turf's cell there</summary>
    public void SetPlace(int x, int y, int z) {
        X = x;
        Y = y;
        Z = z;
    }

    public override void Initialize(DreamProcArguments args) {
        base.Initialize(args);

        ObjectDefinition.TryGetVariable("density", out var density);
        IsDense = density.IsTruthy();
        ShipBlock = ObjectDefinition.TryGetVariable("od_ship_block", out var block) ? ShipBlockOf(block) : (sbyte)-1;
    }

    private static sbyte ShipBlockOf(DreamValue value) => value.IsNull ? (sbyte)-1 : value.IsTruthy() ? (sbyte)1 : (sbyte)0;

    public void SetTurfType(DreamObjectDefinition objectDefinition) {
        if (!objectDefinition.IsSubtypeOf(ObjectTree.Turf))
            throw new DMException($"Cannot set turf's type to {objectDefinition.Type}");

        ObjectDefinition.TreeEntry.LiveCount--;
        objectDefinition.TreeEntry.LiveCount++;
        ObjectDefinition = objectDefinition;

        ClearInstanceVariables();

        Initialize(new());
    }

    // Turfs exist without any refs
    public override bool ShouldGarbageCollect => false;

    protected override bool ShouldDelete() {
        return false;
    }

    /// <summary>del() replaces it with a new world.turf, no matter what its Del() does</summary>
    public override void Delete() {
        if (!Deleting && !Deleted)
            DreamMapManager.ResetTurf(this);
    }

    public override void DefaultDel() {
    }

    public void OnAreaChange(DreamObjectArea oldArea) {
        if (Cell == null!)
            return;

        // The client draws the area's appearance on the tile (TG-47)
        DreamMapManager.TileAreaChanged(this);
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
        if (_contents != null) {
            _contents.DecRef();
            _contents.Delete();
        }
        base.HandleDeletion();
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
            case "loc":
                Cell.Area.IncRef();
                value = new(Cell.Area);
                return true;
            case "density":
                value = IsDense ? DreamValue.True : DreamValue.False;
                return true;
            case "contents":
                Contents.IncRef();
                value = new(Contents);
                return true;
            default:
                return base.TryGetVar(varName, out value);
        }
    }

    protected override void SetVar(string varName, DreamValue value) {
        switch (varName) {
            case "density":
                IsDense = value.IsTruthy();
                break;
            case "od_ship_block":
                ShipBlock = ShipBlockOf(value);
                OpenDreamRuntime.Map.DreamMapManager.TurfStamp++;
                base.SetVar(varName, value);
                break;
            case "contents":
                Contents.Cut();

                if (value.TryGetValueAsDreamList(out var valueList)) {
                    foreach (DreamValue contentValue in valueList.EnumerateValues()) {
                        Contents.AddValue(contentValue);
                    }
                }

                break;
            default:
                base.SetVar(varName, value);
                break;
        }
    }
}
