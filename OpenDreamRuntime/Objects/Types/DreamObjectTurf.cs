using OpenDreamRuntime.Map;
using OpenDreamRuntime.Procs;
using OpenDreamShared.Dream;

namespace OpenDreamRuntime.Objects.Types;

public sealed class DreamObjectTurf : DreamObjectAtom {
    // A shuttle moves turf objects between cells (DreamMapManager.PutCells): the same turf, a new place
    public int X { get; private set; }
    public int Y { get; private set; }
    public int Z { get; private set; }
    public readonly TurfContentsList Contents;
    /// <summary>vis_contents lists that hold this turf. They hold its place, so a move tells them.</summary>
    public List<DreamVisContentsList>? VisHolders;
    public ImmutableAppearance Appearance;
    public IDreamMapManager.Cell Cell;
    public bool IsDense;

    public DreamObjectTurf(DreamObjectDefinition objectDefinition, int x, int y, int z) : base(objectDefinition) {
        X = x;
        Y = y;
        Z = z;

        Cell = default!; // NEEDS to be set by DreamMapManager after creation
        Appearance = default!; // This will be set by DreamMapManager
        Contents = new TurfContentsList(ObjectTree.List.ObjectDefinition, this);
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
    }

    public void SetTurfType(DreamObjectDefinition objectDefinition) {
        if (!objectDefinition.IsSubtypeOf(ObjectTree.Turf))
            throw new DMException($"Cannot set turf's type to {objectDefinition.Type}");

        ObjectDefinition = objectDefinition;

        ClearInstanceVariables();

        Initialize(new());
    }

    protected override bool ShouldDelete() {
        return false;
    }

    public void OnAreaChange(DreamObjectArea oldArea) {
        if (Cell == null!)
            return;

        if (Appearance == null! || oldArea.Appearance == null!)
            return;

        using var newAppearance = Appearance.ToMutable();

        newAppearance.Overlays.Remove(oldArea.Appearance);
        DreamMapManager.SetTurfAppearance(this, newAppearance);
    }

    protected override void HandleDeletion() {
        Contents.DecRef();
        Contents.Delete();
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
