namespace OpenDreamRuntime.Objects.Types;

[Virtual]
public class DreamObjectAtom(DreamObjectDefinition objectDefinition) : DreamObject(objectDefinition) {
    private DreamOverlaysList Overlays => _overlays ??= new(ObjectTree.List.ObjectDefinition, this, AppearanceSystem, false);
    private DreamOverlaysList Underlays => Rare.Underlays ??= new(ObjectTree.List.ObjectDefinition, this, AppearanceSystem, true);
    private DreamVisContentsList VisContents => _visContents ??= new(ObjectTree.List.ObjectDefinition, PvsOverrideSystem, this);
    private DreamFilterList Filters => Rare.Filters ??= new(ObjectTree.List.ObjectDefinition, this);
    private DreamVisLocsList VisLocs => Rare.VisLocs ??= new(ObjectTree.List.ObjectDefinition, this);

    private DreamOverlaysList? _overlays;
    private DreamVisContentsList? _visContents;

    /// <summary>
    /// Fields that few atoms use, made on first use: on a /tg/ map 1.07M atoms, so 48 bytes less each is 50 MB.
    /// Overlays and vis_contents stay on the atom: tg gives them to many atoms.
    /// </summary>
    private sealed class AtomRare {
        public DreamOverlaysList? Underlays;
        public DreamFilterList? Filters;
        public DreamVisLocsList? VisLocs;
        public List<DreamVisContentsList>? VisHolders;
        public int VisGlobalHolders;
        public EntityUid EngineLight;
        public (byte Kind, float Speed, float Depth, float Phase) EngineLightAnim;
    }

    private AtomRare? _rareAtom;

    private AtomRare Rare => _rareAtom ??= new();

    /// <summary>The vis_contents list, if one was made</summary>
    public DreamVisContentsList? VisContentsIfMade => _visContents;

    /// <summary>
    /// The vis_contents lists that hold this atom (vis_locs). A turf's hold its place, so a move tells them.
    /// </summary>
    public List<DreamVisContentsList>? VisHolders {
        get => _rareAtom?.VisHolders;
        set {
            if (value != null || _rareAtom != null)
                Rare.VisHolders = value;
        }
    }

    /// <summary>Holders that are not movables (turfs, images): for them the atom is sent to every client</summary>
    public int VisGlobalHolders {
        get => _rareAtom?.VisGlobalHolders ?? 0;
        set {
            if (value != 0 || _rareAtom != null)
                Rare.VisGlobalHolders = value;
        }
    }

    /// <summary>PERF-11: the entity of this atom's engine light (od_set_light), or invalid</summary>
    public EntityUid EngineLight {
        get => _rareAtom?.EngineLight ?? EntityUid.Invalid;
        set {
            if (value.IsValid() || _rareAtom != null)
                Rare.EngineLight = value;
        }
    }

    /// <summary>od_light_anim: kind, speed, depth, phase of this atom's engine light (kept while the light is off)</summary>
    public (byte Kind, float Speed, float Depth, float Phase) EngineLightAnim {
        get => _rareAtom?.EngineLightAnim ?? default;
        set {
            if (!value.Equals(default((byte, float, float, float))) || _rareAtom != null)
                Rare.EngineLightAnim = value;
        }
    }

    protected string GetRTEntityDesc() {
        if (AtomManager.TryGetAppearance(this, out var appearance) && appearance.Desc != null)
            return appearance.Desc;

        return ObjectDefinition.Type;
    }

    protected override void HandleDeletion() {
        _overlays?.DecRef();
        _rareAtom?.Underlays?.DecRef();
        _visContents?.ClearVisContentsRefs(); // Also when the list is still referenced: its items leave
        _visContents?.DecRef();
        _rareAtom?.Filters?.DecRef();
        _rareAtom?.VisLocs?.DecRef();
        if (EngineLight.IsValid())
            EntityManager.System<Rendering.ServerEngineLightSystem>().Forget(this);

        base.HandleDeletion();
    }

    protected override bool TryGetVar(string varName, out DreamValue value) {
        switch (varName) {
            // x/y/z/loc should be overriden by subtypes
            case "x":
            case "y":
            case "z":
                value = new(0);
                return true;
            case "loc":
                value = DreamValue.Null;
                return true;
            case "pixloc":
                value = CreatePixLoc();
                return true;
            case "appearance":
                var appearanceCopy = AtomManager.MustGetAppearance(this).ToMutable();

                value = new(appearanceCopy);
                return true;
            case "overlays":
                Overlays.IncRef();
                value = new(Overlays);
                return true;
            case "underlays":
                Underlays.IncRef();
                value = new(Underlays);
                return true;
            case "verbs":
                value = new(new VerbsList(ObjectTree, AtomManager, this));
                return true;
            case "filters":
                Filters.IncRef();
                value = new(Filters);
                return true;
            case "vis_locs":
                VisLocs.IncRef();
                value = new(VisLocs);
                return true;
            case "vis_contents":
                VisContents.IncRef();
                value = new(VisContents);
                return true;

            default:
                if (AtomManager.IsValidAppearanceVar(varName)) {
                    var appearance = AtomManager.MustGetAppearance(this);

                    value = AtomManager.GetAppearanceVar(appearance, varName);
                    return true;
                }

                return base.TryGetVar(varName, out value);
        }
    }

    protected override void SetVar(string varName, DreamValue value) {
        switch (varName) {
            case "verbs": // BYOND changes verbs only through the list's procs and operators
                throw new DMException("Cannot assign to verbs; use verbs += or verbs -=");
            // x/y/z/loc should be overriden by subtypes
            case "x":
            case "y":
            case "z":
            case "loc":
                break;
            case "pixloc":
                ApplyPixLoc(value);
                break;
            case "density":
                // density is 1 or 0
                base.SetVar(varName, value.IsTruthy() ? DreamValue.True : DreamValue.False);
                break;
            case "appearance":
                if (!AtomManager.TryCreateAppearanceFrom(value, out var newAppearance))
                    return; // Ignore attempts to set an invalid appearance

                // BYOND 516: the dir and the verbs are kept, except from a /mutable_appearance object
                if (!value.TryGetValueAsDreamObject<DreamObjectImage>(out var sourceImage) || !sourceImage.IsMutableAppearance) {
                    var oldAppearance = AtomManager.MustGetAppearance(this);
                    newAppearance.Direction = oldAppearance.Direction;
                    newAppearance.Verbs.Clear();
                    newAppearance.Verbs.AddRange(oldAppearance.Verbs);
                }

                // The atom keeps its own vis_contents
                newAppearance.VisContents.Clear();
                newAppearance.VisContents.AddRange(AtomManager.MustGetAppearance(this).VisContents);

                AtomManager.SetAtomAppearance(this, newAppearance);
                newAppearance.Dispose();
                break;
            case "vis_locs":
                // vis_locs = null takes the atom out of every vis_contents (/tg/'s Destroy). Nothing else is set.
                if (value.IsNull || (value.TryGetValueAsDreamList(out var locsList) && locsList.GetLength() == 0))
                    VisLocs.Cut();
                break;
            case "overlays": {
                Overlays.ReplaceWith(value);
                break;
            }
            case "underlays": {
                Underlays.ReplaceWith(value);
                break;
            }
            case "vis_contents": {
                VisContents.Cut();

                if (value.TryGetValueAsDreamList(out var valueList)) {
                    // TODO: This should postpone UpdateAppearance until after everything is added
                    foreach (DreamValue visContentsValue in valueList.EnumerateValues()) {
                        VisContents.AddValue(visContentsValue);
                    }
                }

                // A value that is not a list (even an atom) only clears it, as in BYOND 516 (PARITY-7)

                break;
            }
            case "filters": {
                Filters.Cut();

                // filters = list("type"=...) or list(filter(...), filter(...))
                if (value.TryGetValueAsDreamList(out var valueList)) {
                    using var typeArg = valueList.GetValue(new("type"));

                    if (typeArg != DreamValue.Null) { // It's a single filter
                        var filterObject = DreamObjectFilter.TryCreateFilter(ObjectTree, valueList);
                        if (filterObject == null) // list() with invalid "type" is ignored
                            break;

                        Filters.AddValue(new(filterObject));
                        filterObject.DecRef();
                    } else { // It's a list of filters
                        foreach (var filter in valueList.EnumerateValues()) {
                            // A filter object in the list is the list's ref, not ours: drop only a ref we made (TG-4)
                            bool made = false;
                            if (!filter.TryGetValueAsDreamObject<DreamObjectFilter>(out var filterObject)) {
                                if (!filter.TryGetValueAsDreamList(out var filterValues))
                                    continue;

                                filterObject = DreamObjectFilter.TryCreateFilter(ObjectTree, filterValues);
                                if (filterObject == null)
                                    continue;
                                made = true;
                            }

                            Filters.AddValue(new(filterObject));
                            if (made)
                                filterObject.DecRef();
                        }
                    }
                } else if (!value.IsNull) {
                    Filters.AddValue(value);
                }

                break;
            }
            default:
                if (AtomManager.IsValidAppearanceVar(varName)) {
                    // Basically AtomManager.UpdateAppearance() but without the performance impact of using actions
                    var source = AtomManager.MustGetAppearance(this);
                    if (AppearanceTransitionStats.Enabled)
                        AppearanceTransitionStats.Count(source, varName, value);

                    using var appearance = source.ToMutable();
                    AtomManager.SetAppearanceVar(appearance, varName, value);
                    AtomManager.SetAtomAppearance(this, appearance);
                    break;
                }

                base.SetVar(varName, value);
                break;
        }
    }

    private DreamValue CreatePixLoc() {
        if (!TryGetPixelPosition(out var x, out var y, out var z))
            return DreamValue.Null;

        return new(DreamObjectPixloc.Create(ObjectTree, x, y, z));
    }

    /// <summary>The pixel position of the atom's pixloc. An area is at its first turf.</summary>
    public virtual bool TryGetPixelPosition(out float x, out float y, out int z) {
        var iconSize = DreamManager.WorldInstance.IconSize;
        (int tileX, int tileY, int tileZ) = this switch {
            DreamObjectTurf turf => (turf.X, turf.Y, turf.Z),
            DreamObjectArea area => (area.X, area.Y, area.Z),
            _ => (0, 0, 0)
        };

        x = (tileX - 1) * iconSize + 1;
        y = (tileY - 1) * iconSize + 1;
        z = tileZ;
        return tileZ > 0;
    }

    protected virtual void ApplyPixLoc(DreamValue value) {
        // Non-movable atoms cannot be repositioned through pixloc in BYOND.
    }
}
