using OpenDreamRuntime.Objects.Types;

namespace OpenDreamRuntime.Objects;

/// <summary>
/// The movables in a turf or in a movable, in BYOND's order: all non-mobs (objs and plain /atom/movable) in the
/// order they came in, then all mobs in the order they came in. Change it only with Enter() and Leave().
/// </summary>
public sealed class ContentsOrder : List<DreamObjectMovable> {
    /// <summary>Count of non-mobs. They are at the start, so this is also the index of the first mob.</summary>
    public int ObjCount { get; private set; }

    /// <summary>The list of a cell that has had no movable (Cell.Movables). Never entered.</summary>
    public static readonly ContentsOrder Empty = new();

    public void Enter(DreamObjectMovable movable) {
        if (ReferenceEquals(this, Empty))
            throw new InvalidOperationException("Enter into the shared empty contents (use Cell.MovablesToChange)");

        if (movable is DreamObjectMob) {
            base.Add(movable);
        } else {
            // Mobs are few, so the shift is short
            Insert(ObjCount, movable);
            ObjCount++;
        }
    }

    public bool Leave(DreamObjectMovable movable) {
        // Look in the movable's own group only
        int index = movable is DreamObjectMob
            ? IndexOf(movable, ObjCount, Count - ObjCount)
            : IndexOf(movable, 0, ObjCount);
        if (index < 0)
            return false;

        RemoveAt(index);
        if (index < ObjCount)
            ObjCount--;
        return true;
    }

    public new void Add(DreamObjectMovable movable) =>
        throw new InvalidOperationException("Use Enter() to keep the BYOND order");

    public new bool Remove(DreamObjectMovable movable) =>
        throw new InvalidOperationException("Use Leave() to keep the BYOND order");
}
