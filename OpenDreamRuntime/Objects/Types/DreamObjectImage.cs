using System.Linq;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Rendering;
using OpenDreamShared.Dream;
using Robust.Shared.Map;

namespace OpenDreamRuntime.Objects.Types;

public sealed class DreamObjectImage : DreamObject {
    public EntityUid Entity = EntityUid.Invalid;
    public DMISpriteComponent? SpriteComponent { get; private set; }

    /// <summary>
    /// The image's appearance while it has no entity. Most images only ever serve as
    /// overlay/underlay sources, so they never need the networked entity; one is only
    /// spawned on demand (see <see cref="GetOrCreateEntity"/>). Spawning one per image
    /// eagerly floods PVS with tens of thousands of nullspace entities.
    /// </summary>
    private ImmutableAppearance? _entitylessAppearance;

    private DreamObject? _loc;
    // Made on first use: most images never read their lists, and four lists cost about 600 bytes
    private DreamList? _overlays;
    private DreamList? _underlays;
    private DreamVisContentsList? _visContents;
    private DreamList? _filters;

    private DreamList Overlays => _overlays ??= IsMutableAppearance
        ? new DreamMutableAppearanceList(ObjectTree.List.ObjectDefinition, this, false)
        : new DreamOverlaysList(ObjectTree.List.ObjectDefinition, this, AppearanceSystem, false);
    private DreamList Underlays => _underlays ??= IsMutableAppearance
        ? new DreamMutableAppearanceList(ObjectTree.List.ObjectDefinition, this, true)
        : new DreamOverlaysList(ObjectTree.List.ObjectDefinition, this, AppearanceSystem, true);
    public DreamVisContentsList VisContents => _visContents ??= new(ObjectTree.List.ObjectDefinition, PvsOverrideSystem, this);
    /// <summary>The vis_contents list, if one was made</summary>
    public DreamVisContentsList? VisContentsIfMade => _visContents;
    // A mutable_appearance's filters are in its appearance too, so they go with it into overlays and appearance
    private DreamList Filters => _filters ??= new DreamFilterList(ObjectTree.List.ObjectDefinition, this);
    public readonly bool IsMutableAppearance;

    /// <summary>The look of a mutable_appearance. Read it for the one use only: see <see cref="PackLook"/>.</summary>
    public MutableAppearance? MutableAppearance {
        get {
            if (_sharedLook == null)
                return _look;

            _look = MutableAppearance.GetCopy(_sharedLook);
            _sharedLook = null;
            return _look;
        }
        private set {
            _look = value;
            _sharedLook = null;
        }
    }

    private MutableAppearance? _look;
    // In place of _look: other objects have it too, so it never changes
    private MutableAppearance? _sharedLook;

    /// <summary>Objects with the same look share it until something reads it: games keep hundreds of thousands of them</summary>
    internal void PackLook(Memory.MemoryPacker.Seen seen) {
        var look = _look ?? _sharedLook;
        if (look == null)
            return;

        ref var twin = ref seen.FindLook(look);
        var twinLook = twin?._look ?? twin?._sharedLook;
        if (twin == null || twin.Deleted || twinLook == null || twin == this || twinLook.EnabledMouseEvents != look.EnabledMouseEvents ||
            !twinLook.Equals(look)) {
            twin = this;
            return;
        }

        if (ReferenceEquals(twinLook, look))
            return;

        // Not disposed: that would keep it in a pool
        _look = null;
        _sharedLook = twinLook;
        twin._look = null;
        twin._sharedLook = twinLook;
        seen.SharedLooks++;
    }

    /// <summary>
    /// All the args in /image/New() after "icon" and "loc", in their correct order
    /// </summary>
    private static readonly string[] IconCreationArgs = {
        "icon_state",
        "layer",
        "dir",
        "pixel_x",
        "pixel_y"
    };

    public DreamObjectImage(DreamObjectDefinition objectDefinition) : base(objectDefinition) {
        // /mutable_appearance.overlays and /mutable_appearance.underlays are normal lists
        IsMutableAppearance = objectDefinition.IsSubtypeOf(ObjectTree.MutableAppearance);

        if (IsMutableAppearance) {
            // BYOND ignores the appearance vars set by a /mutable_appearance type, including density and gender
            using var blank = MutableAppearance.Get();
            blank.Plane = 0; // Not FLOAT_PLANE
            AtomManager.TakeUndrawnVars(this, DreamValue.Null, blank, all: true);
            AtomManager.SetAtomAppearance(this, blank);
        } else {
            AtomManager.SetAtomAppearance(this, AtomManager.GetAppearanceFromDefinition(ObjectDefinition));
        }
    }

    public override void Initialize(DreamProcArguments args) {
        base.Initialize(args);

        DreamValue icon = args.GetArgument(0);
        MutableAppearance? mutableAppearance;
        if (icon.TryGetValueAsString(out var iconState)) { // Text is the icon_state, as for an overlay
            mutableAppearance = IsMutableAppearance ? MutableAppearance! : AtomManager.MustGetAppearance(this).ToMutable();
            mutableAppearance.IconState = iconState;
            if (IsMutableAppearance)
                mutableAppearance.Plane = MutableAppearance.Default.Plane;
        } else if (!IsMutableAppearance && (icon.TryGetValueAsDreamResource(out _) || icon.TryGetValueAsDreamObject<DreamObjectIcon>(out _))) {
            // Images keep the rest of their type's appearance, mutable appearances don't
            mutableAppearance = AtomManager.MustGetAppearance(this).ToMutable();
            AtomManager.SetAppearanceVar(mutableAppearance, "icon", icon);
        } else if (icon.IsNull || !AtomManager.TryCreateAppearanceFrom(icon, out mutableAppearance)) {
            // Use a default appearance, but log a warning about it if icon wasn't null
            mutableAppearance = IsMutableAppearance ? MutableAppearance! : AtomManager.MustGetAppearance(this).ToMutable(); //object def appearance is created in the constructor
            if (!icon.IsNull)
                Logger.GetSawmill("opendream.image")
                    .Warning($"Attempted to create an /image from {icon}. This is invalid and a default image was created instead.");
        } else {
            AtomManager.TakeUndrawnVars(this, icon, mutableAppearance, all: true);
        }

        mutableAppearance.VisContents.Clear(); // Not copied, as in BYOND

        int argIndex = 1;
        DreamValue loc = args.GetArgument(1);
        if (loc.TryGetValueAsDreamObject(out _loc)) { // If it's not a DreamObject, it's actually icon_state and not loc
            _loc?.IncRef();
            argIndex = 2;
        }

        foreach (string argName in IconCreationArgs) {
            var arg = args.GetArgument(argIndex++);
            if (arg.IsNull)
                continue;

            AtomManager.SetAppearanceVar(mutableAppearance, argName, arg);
            if (argName == "dir" && arg.TryGetValueAsInteger(out var argDir) && argDir > 0) {
                // If a dir is explicitly given in the constructor then overlays using this won't use their owner's dir
                // Setting dir after construction does not affect this
                // This is undocumented and I hate it
                mutableAppearance.InheritsDirection = false;
            }
        }

        // Shared copy: most images are made once and not changed
        AtomManager.SetAtomAppearance(this, mutableAppearance, intern: true);
        mutableAppearance.Dispose();
    }

    protected override bool TryGetVar(string varName, out DreamValue value) {
        // TODO: filters, transform
        switch(varName) {
            case "loc": {
                _loc?.IncRef();
                value = new(_loc);
                return true;
            }
            case "overlays":
                Overlays.IncRef();
                value = new(Overlays);
                return true;
            case "underlays":
                Underlays.IncRef();
                value = new(Underlays);
                return true;
            case "vis_contents":
                VisContents.IncRef();
                value = new(VisContents);
                return true;
            case "filters":
                Filters.IncRef();
                value = new(Filters);
                return true;
            case "appearance":
                var appearanceCopy = IsMutableAppearance
                    ? MutableAppearance.GetCopy(MutableAppearance!)
                    : AtomManager.MustGetAppearance(this).ToMutable();
                appearanceCopy.UndrawnVars = AtomManager.GetUndrawnVars(this);
                value = new(appearanceCopy);
                return true;
            case "override": // Kept on the appearance, not a var of the object
                var overrides = IsMutableAppearance ? MutableAppearance!.Override : AtomManager.MustGetAppearance(this).Override;
                value = overrides ? DreamValue.True : DreamValue.False;
                return true;
            default: {
                // An /image has vis_flags in its appearance but can't read them
                if (AtomManager.IsValidAppearanceVar(varName) && (varName != "vis_flags" || IsMutableAppearance)) {
                    if (IsMutableAppearance)
                        value = AtomManager.GetAppearanceVar(MutableAppearance!, varName);
                    else
                        value = AtomManager.GetAppearanceVar(AtomManager.MustGetAppearance(this), varName);

                    return true;
                } else {
                    return base.TryGetVar(varName, out value);
                }
            }
        }
    }

    protected override void SetVar(string varName, DreamValue value) {
        switch (varName) {
            case "density":
                // density is always 1 or 0
                base.SetVar(varName, value.IsTruthy() ? DreamValue.True : DreamValue.False);
                break;
            case "gender":
            case "luminosity":
            case "infra_luminosity":
            case "suffix":
            case "text":
                base.SetVar(varName, AtomManager.StoredVar(varName, value));
                break;
            case "appearance": // Appearance var is mutable, don't use AtomManager.SetAppearanceVar()
                if (!AtomManager.TryCreateAppearanceFor(this, value, out var newAppearance))
                    return; // Ignore attempts to set an invalid appearance

                AtomManager.TakeUndrawnVars(this, value, newAppearance);
                AtomManager.SetAtomAppearance(this, newAppearance);
                newAppearance.Dispose();
                break;
            case "loc":
                // The image holds one ref to its loc
                value.TryGetValueAsDreamObject(out var newLoc);
                if (newLoc == _loc)
                    break;

                // A client that shows the image is told its loc: it is drawn at the new one, as BYOND
                // (TGMC's shuttle landing outline moves its images this way)
                var holders = Holders;
                if (holders != null) {
                    foreach (var holder in holders)
                        (holder as ClientImagesList)?.HideImage(this);
                }

                newLoc?.IncRef();
                _loc?.DecRef();
                _loc = newLoc;

                if (holders != null) {
                    foreach (var holder in holders)
                        (holder as ClientImagesList)?.ShowImage(this);
                }

                break;
            case "overlays": {
                value.TryGetValueAsDreamList(out var valueList);

                // /mutable_appearance.overlays and underlays are normal lists. A list is copied into them; any
                // other value clears them and adds it when it is an overlay (a text or an appearance), as in BYOND.
                if (IsMutableAppearance) {
                    ((DreamMutableAppearanceList)Overlays).ReplaceWith(value);
                    return;
                }

                // As for an atom: a list replaces the entries, any other value clears them
                if (Overlays is DreamOverlaysList overlaysList) {
                    overlaysList.ReplaceWith(value);
                    break;
                }

                Overlays.Cut();
                if (valueList != null) {
                    foreach (DreamValue overlayValue in valueList.EnumerateValues()) {
                        Overlays.AddValue(overlayValue);
                    }
                }

                break;
            }
            case "underlays": {
                value.TryGetValueAsDreamList(out var valueList);

                // See the comment in the overlays setter
                if (IsMutableAppearance) {
                    ((DreamMutableAppearanceList)Underlays).ReplaceWith(value);
                    return;
                }

                // As for an atom: a list replaces the entries, any other value clears them
                if (Underlays is DreamOverlaysList underlaysList) {
                    underlaysList.ReplaceWith(value);
                    break;
                }

                Underlays.Cut();
                if (valueList != null) {
                    foreach (DreamValue overlayValue in valueList.EnumerateValues()) {
                        Underlays.AddValue(overlayValue);
                    }
                }

                break;
            }
            case "vis_contents":
                VisContents.Assign(value);
                break;
            case "filters": {
                value.TryGetValueAsDreamList(out var valueList);

                // New() sets filters from the type's default. Do not make the list only to clear it.
                if (_filters == null && (value.IsNull || valueList?.GetLength() == 0) &&
                    (IsMutableAppearance ? MutableAppearance!.Filters.Count : AtomManager.MustGetAppearance(this).Filters.Length) == 0)
                    break;

                Filters.Cut();

                // filters = list("type"=...) or list(filter(...), filter(...))
                if (valueList != null) { // filters = list("type"=...)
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
            case "override": {
                if (IsMutableAppearance) {
                    MutableAppearance!.Override = value.IsTruthy();
                    break;
                }

                using var mutableAppearance = IsMutableAppearance ? MutableAppearance! : AtomManager.MustGetAppearance(this).ToMutable();
                mutableAppearance.Override = value.IsTruthy();
                AtomManager.SetAtomAppearance(this, mutableAppearance);
                break;
            }
            default:
                // An /image can set vis_flags too, for atoms that copy its appearance
                if (AtomManager.IsValidAppearanceVar(varName)) {
                    if (IsMutableAppearance) {
                        AtomManager.SetAppearanceVar(MutableAppearance!, varName, value);
                        if (varName == "dir")
                            MutableAppearance!.DirAssigned = true; // Even a set that is ignored: BYOND marks it too
                        // A mutable appearance keeps 0 here; an atom or image takes 0 as 32 (BYOND 516)
                        else if (varName == "maptext_width")
                            MutableAppearance!.MaptextSize.X = AtomManager.ClampedWhole(value, 0, 65535);
                        else if (varName == "maptext_height")
                            MutableAppearance!.MaptextSize.Y = AtomManager.ClampedWhole(value, 0, 65535);
                        break;
                    }

                    using var mutableAppearance = IsMutableAppearance ? MutableAppearance! : AtomManager.MustGetAppearance(this).ToMutable();
                    AtomManager.SetAppearanceVar(mutableAppearance, varName, value);
                    if (varName == "dir")
                        mutableAppearance.DirAssigned = true; // As a mutable_appearance: as an overlay it gets dir 0
                    AtomManager.SetAtomAppearance(this, mutableAppearance);
                    break;
                }

                base.SetVar(varName, value);
                break;
        }
    }

    public override bool IsUnlistedVar(string name) => name == "vis_flags";

    public override IEnumerable<string> GetVariableNames() => base.GetVariableNames().Where(name => !IsUnlistedVar(name));

    public DreamObject? GetAttachedLoc() {
        return _loc;
    }

    /// <summary>
    /// The current appearance, whether it lives on the entity's sprite or is still entity-less.
    /// Null for mutable appearances (see <see cref="MutableAppearance"/>).
    /// </summary>
    public ImmutableAppearance? Appearance => SpriteComponent?.Appearance ?? _entitylessAppearance;

    /// <summary>A mutable_appearance used as an appearance: texts in its overlays and underlays become appearances</summary>
    public void MaterializeOverlayTexts() {
        (_overlays as DreamMutableAppearanceList)?.MaterializeText();
        (_underlays as DreamMutableAppearanceList)?.MaterializeText();
    }

    public void SetEntitylessAppearance(ImmutableAppearance appearance) {
        _entitylessAppearance = appearance;
    }

    /// <summary>
    /// Spawns this image's entity if it doesn't have one yet. Only needed when a client must
    /// track the image by entity (e.g. client.images); overlay usage reads the appearance directly.
    /// </summary>
    public EntityUid GetOrCreateEntity() {
        if (Entity != EntityUid.Invalid || IsMutableAppearance)
            return Entity;

        Entity = EntityManager.Spawn(null, new MapCoordinates(0, 0, MapId.Nullspace));
        SpriteComponent = EntityManager.AddComponent<DMISpriteComponent>(Entity);

        if (_entitylessAppearance != null) {
            // Fresh entities send a full state, no need to dirty.
            AtomManager.SetSpriteAppearance(new(Entity, SpriteComponent), _entitylessAppearance);
            _entitylessAppearance = null;
        }

        return Entity;
    }

    public void SetMutableAppearance(MutableAppearance appearance) {
        var oldAppearance = MutableAppearance;
        var appearanceCopy = MutableAppearance.GetCopy(appearance);
        var overlays = appearanceCopy.Overlays.ToArray();
        var underlays = appearanceCopy.Underlays.ToArray();
        appearanceCopy.Overlays.Clear();
        appearanceCopy.Underlays.Clear();

        if (!ReferenceEquals(oldAppearance, appearance))
            oldAppearance?.Dispose();

        MutableAppearance = appearanceCopy;

        if (_overlays != null || overlays.Length > 0) {
            Overlays.Cut();
            foreach (var overlay in overlays) {
                Overlays.AddValue(new(overlay.ToMutable()));
            }
        }

        if (_underlays != null || underlays.Length > 0) {
            Underlays.Cut();
            foreach (var underlay in underlays) {
                Underlays.AddValue(new(underlay.ToMutable()));
            }
        }
    }

    protected override void HandleDeletion() {
        if (Entity != EntityUid.Invalid) {
            EntityManager.DeleteEntity(Entity);
        }

        _look?.Dispose();
        _look = null;
        _sharedLook = null;
        var loc = _loc;
        _loc = null;
        loc?.DecRef();
        _overlays?.DecRef();
        _underlays?.DecRef();
        _visContents?.ClearVisContentsRefs();
        _visContents?.DecRef();
        _filters?.DecRef();
        base.HandleDeletion();
    }
}

public sealed class DreamMutableAppearanceList(DreamObjectDefinition listDef, DreamObjectImage owner, bool isUnderlays) : DreamList(listDef, 0) {
    public override void AddValue(DreamValue value) {
        base.AddValue(value);
        RebuildAppearanceList();
    }

    public override void RemoveValue(DreamValue value) {
        base.RemoveValue(value);
        RebuildAppearanceList();
    }

    public override void SetValue(DreamValue key, DreamValue value, bool allowGrowth = false) {
        base.SetValue(key, value, allowGrowth);
        RebuildAppearanceList();
    }

    public override void Cut(int start = 1, int end = 0) {
        base.Cut(start, end);
        RebuildAppearanceList();
    }

    /// <summary>The list gets a copy of a list's values, or only the value when it is an overlay.</summary>
    public void ReplaceWith(DreamValue value) {
        if (value.TryGetValueAsDreamList(out var valueList)) {
            var items = new List<DreamValue>(valueList.EnumerateValues()); // The list may be this one
            base.Cut();
            foreach (var item in items)
                base.AddValue(item);
        } else {
            base.Cut();
            if (DreamOverlaysList.CreateOverlayAppearance(AtomManager, value, owner.MutableAppearance?.Icon) is { } overlay) {
                base.AddValue(new(overlay));
                overlay.Dispose();
            }
        }

        RebuildAppearanceList();
    }

    /// <summary>
    /// BYOND 516: a text in a mutable_appearance's overlays stays text until the mutable_appearance is used as an
    /// appearance; then the list holds the appearance made from it. tg reads appearance.overlays after
    /// new_appearance.appearance = appearance (build_planeed_apperance_queue).
    /// </summary>
    public void MaterializeText() {
        if (owner.MutableAppearance == null)
            return;

        var index = 0;
        foreach (var value in new List<DreamValue>(EnumerateValues())) {
            index++;
            if (!value.TryGetValueAsString(out _))
                continue;

            var overlay = DreamOverlaysList.CreateOverlayAppearance(AtomManager, value, owner.MutableAppearance.Icon);
            if (overlay == null)
                continue;

            // The list keeps the appearance: it does not go back to the pool
            base.SetValue(new DreamValue(index), new DreamValue(overlay));
        }
    }

    private void RebuildAppearanceList() {
        if (AppearanceSystem == null || owner.MutableAppearance == null)
            return;

        var appearances = isUnderlays ? owner.MutableAppearance.Underlays : owner.MutableAppearance.Overlays;
        appearances.Clear();

        foreach (var value in EnumerateValues()) {
            var overlay = DreamOverlaysList.CreateOverlayAppearance(AtomManager, value, owner.MutableAppearance.Icon);
            if (overlay == null)
                continue;

            appearances.Add(AppearanceSystem.AddAppearance(overlay));
            overlay.Dispose();
        }
    }
}
