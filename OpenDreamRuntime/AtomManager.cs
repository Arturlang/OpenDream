using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using JetBrains.Annotations;
using OpenDreamRuntime.Map;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Procs.Native;
using OpenDreamRuntime.Rendering;
using OpenDreamRuntime.Resources;
using OpenDreamShared.Dream;
using Robust.Shared.Map;
using Dependency = Robust.Shared.IoC.DependencyAttribute;
namespace OpenDreamRuntime;

public sealed partial class AtomManager {
    private static readonly FrozenSet<string> AppearanceVars = new[] {
        "name",
        "desc",
        "icon",
        "icon_state",
        "dir",
        "pixel_x",
        "pixel_y",
        "pixel_w",
        "pixel_z",
        "icon_w",
        "icon_z",
        "color",
        "layer",
        "invisibility",
        "opacity",
        "mouse_opacity",
        "plane",
        "blend_mode",
        "appearance_flags",
        "alpha",
        "glide_size",
        "render_source",
        "render_target",
        "transform",
        "appearance",
        "verbs",
        "overlays",
        "underlays",
        "maptext",
        "maptext_width",
        "maptext_height",
        "maptext_x",
        "maptext_y",
        "mouse_drag_pointer",
        "mouse_drop_pointer",
        "mouse_drop_zone",
        "mouse_over_pointer",
        "vis_flags",
        "animate_movement",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Atom vars that are kept on the appearance</summary>
    public static IEnumerable<string> AppearanceVarNames => AppearanceVars;

    public int AtomCount {
        get {
            ReadOnlySpan<RefType> atomTypes = [
                RefType.DreamObjectArea,
                RefType.DreamObjectTurf,
                RefType.DreamObjectMovable,
                RefType.DreamObjectMob
            ];

            int count = 0;
            foreach (var atomType in atomTypes) {
                count += _refManager.GetCountOf(atomType);
            }

            return count;
        }
    }

    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private IEntitySystemManager _entitySystemManager = default!;
    [Dependency] private DreamObjectTree _objectTree = default!;
    [Dependency] private IDreamMapManager _dreamMapManager = default!;
    [Dependency] private DreamResourceManager _resourceManager = default!;
    [Dependency] private DreamRefManager _refManager = default!;

    private readonly Dictionary<EntityUid, DreamObjectMovable> _entityToAtom = new();
    private readonly Dictionary<DreamObjectDefinition, MutableAppearance> _definitionAppearanceCache = new();
    private readonly Dictionary<DreamObjectDefinition, UndrawnVars?> _definitionUndrawnVars = new();
    // The shared appearance of each type's default. The strong reference keeps it registered.
    private readonly Dictionary<DreamObjectDefinition, ImmutableAppearance> _definitionSharedAppearance = new();
    private readonly Dictionary<DreamObjectDefinition, AtomMouseEvents> _enabledMouseEvents = new();

    private ServerAppearanceSystem? AppearanceSystem {
        get {
            if(field is null)
                _entitySystemManager.TryGetEntitySystem(out field);
            return field;
        }
    }

    private DMISpriteSystem? DMISpriteSystem {
        get {
            if(field is null)
                _entitySystemManager.TryGetEntitySystem(out field);
            return field;
        }
    }

    private ServerScreenOverlaySystem? ScreenOverlaySystem {
        get {
            if(field is null)
                _entitySystemManager.TryGetEntitySystem(out field);
            return field;
        }
    }

    private ServerAreaSystem? AreaSystem {
        get {
            if(field is null)
                _entitySystemManager.TryGetEntitySystem(out field);
            return field;
        }
    }

    private ServerVerbSystem? VerbSystem {
        get {
            if(field is null)
                _entitySystemManager.TryGetEntitySystem(out field);
            return field;
        }
    }

    public IEnumerable<DreamObjectAtom> EnumerateAtoms(TreeEntry? filterType = null) {
        // Order of world.contents:
        //  Mobs + Other Movables + Areas + Turfs

        if (filterType == _objectTree.Atom) // Filtering by /atom is the same as no filter
            filterType = null;

        // Movables go by their ref id, lowest first, as in BYOND: oldest first, and a new atom can take the id of a
        // deleted one (scenes measured: m1..m6 made, m2 and m4 deleted, m7 and m8 made: m1 m8 m3 m7 m5 m6).
        // A /atom/movable filter also takes mobs.
        if (filterType == null || filterType.IsSubtypeOf(_objectTree.Mob) || _objectTree.Mob.IsSubtypeOf(filterType)) {
            foreach (var mob in _refManager.EnumerateType(RefType.DreamObjectMob)) {
                if (filterType == null || mob.IsSubtypeOf(filterType))
                    yield return (DreamObjectMob)mob;
            }
        }

        if (filterType?.IsSubtypeOf(_objectTree.Movable) != false) {
            foreach (var movable in _refManager.EnumerateType(RefType.DreamObjectMovable)) {
                if (filterType == null || movable.IsSubtypeOf(filterType))
                    yield return (DreamObjectMovable)movable;
            }
        }

        if (filterType?.IsSubtypeOf(_objectTree.Area) != false) {
            foreach (var area in _refManager.EnumerateType(RefType.DreamObjectArea)) {
                if (filterType == null || area.IsSubtypeOf(filterType))
                    yield return (DreamObjectArea)area;
            }
        }

        // Turfs go by z, then y, then x
        if (filterType?.IsSubtypeOf(_objectTree.Turf) != false) {
            for (int z = 1; z <= _dreamMapManager.Levels; z++) {
                for (int y = 1; y <= _dreamMapManager.Size.Y; y++) {
                    for (int x = 1; x <= _dreamMapManager.Size.X; x++) {
                        if (_dreamMapManager.TryGetTurfAt((x, y), z, out var turf) && (filterType == null || turf.IsSubtypeOf(filterType)))
                            yield return turf;
                    }
                }
            }
        }
    }

    private EntityLookupSystem? LookupSystem {
        get {
            if(field is null)
                _entitySystemManager.TryGetEntitySystem(out field);
            return field;
        }
    }

    public EntityUid CreateMovableEntity(DreamObjectMovable movable) {
        var entity = _entityManager.Spawn(null, new MapCoordinates(0, 0, MapId.Nullspace));
        // The server finds atoms through the map cells, never through the lookup trees. Moves skip the tree work.
        LookupSystem?.ExcludeFromTrees(entity, _entityManager.GetComponent<TransformComponent>(entity));

        DMISpriteComponent sprite = _entityManager.AddComponent<DMISpriteComponent>(entity);
        var def = movable.ObjectDefinition;
        // Shared: atoms of a type start with the same appearance
        if (AppearanceSystem != null) {
            if (!_definitionSharedAppearance.TryGetValue(def, out var shared)) {
                using var appearance = DefaultMovableAppearance(def);
                shared = AppearanceSystem.AddAppearance(appearance);
                _definitionSharedAppearance.Add(def, shared);
            }

            DMISpriteSystem.SetSpriteAppearance(new(entity, sprite), shared);
        } else {
            using var appearance = DefaultMovableAppearance(def);
            SetSpriteAppearance(new(entity, sprite), appearance);
        }

        _entityToAtom.Add(entity, movable);
        return entity;
    }

    public bool TryGetMovableFromEntity(EntityUid entity, [NotNullWhen(true)] out DreamObjectMovable? movable) {
        return _entityToAtom.TryGetValue(entity, out movable);
    }

    public void DeleteMovableEntity(DreamObjectMovable movable) {
        _entityToAtom.Remove(movable.Entity);
        _entityManager.DeleteEntity(movable.Entity);
    }

    public bool IsValidAppearanceVar(string name) {
        // Get/SetAppearanceVar doesn't handle filters right now
        return AppearanceVars.Contains(name);
    }

    // How BYOND 516 stores numbers set to appearance vars (parity vars suite, PARITY-11): the value is cut to a
    // whole number, then kept in its field's range. Text, null, lists and NaN are 0.
    private static double WholeOrZero(DreamValue value) =>
        value.TryGetValueAsFloat(out var f) && !float.IsNaN(f) ? Math.Truncate((double)f) : 0;

    /// <summary>pixel_x/y/w/z, icon_w/z, maptext_x/y: -32767 to 32767</summary>
    private static int Offset16(DreamValue value) => (int)Math.Clamp(WholeOrZero(value), -32767, 32767);

    /// <summary>color = list(color text): that color, alpha included (BYOND 516)</summary>
    private static bool TryListAsColorText(DreamList list, [NotNullWhen(true)] out string? color) {
        color = null;
        if (list.GetLength() != 1)
            return false;

        using var item = list.GetValue(new DreamValue(1));
        if (!item.TryGetValueAsString(out var text) || !ColorHelpers.TryParseColor(text, out _))
            return false;

        color = text;
        return true;
    }

    /// <summary>maptext_width/height: 1 to 65535; 0, under 0 or not a number is 32</summary>
    private static int MaptextSize(DreamValue value) {
        var whole = WholeOrZero(value);
        return whole < 1 ? 32 : (int)Math.Min(whole, 65535);
    }

    /// <summary>What gender, luminosity, infra_luminosity, suffix or text becomes when set to this value</summary>
    public static DreamValue StoredVar(string varName, DreamValue value) {
        switch (varName) {
            case "gender":
                if (!value.TryGetValueAsString(out var gender) || gender is not ("male" or "female" or "neuter" or "plural"))
                    throw new DMException("bad gender");

                return value;
            case "luminosity":
            case "infra_luminosity":
                return new(ClampedWhole(value, -127, 127));
            case "suffix":
            case "text":
                return value.TryGetValueAsString(out _) ? value : DreamValue.Null;
            default:
                return value;
        }
    }

    /// <summary>Clamped to [min, max]</summary>
    public static int ClampedWhole(DreamValue value, int min, int max) => (int)Math.Clamp(WholeOrZero(value), min, max);

    public void SetAppearanceVar(MutableAppearance appearance, string varName, DreamValue value) {
        switch (varName) {
            case "name":
                value.TryGetValueAsString(out var name);
                appearance.Name = name;
                break;
            case "desc":
                value.TryGetValueAsString(out var desc);
                appearance.Desc = desc;
                break;
            case "icon":
                if (_resourceManager.TryLoadIcon(value, out var icon)) {
                    appearance.Icon = icon.Id;
                } else {
                    appearance.Icon = null;
                }

                break;
            case "icon_state":
                appearance.IconState = value.TryGetValueAsString(out var iconState) && iconState.Length > 0 ? iconState : null;
                break;
            case "dir":
                value.TryGetValueAsInteger(out var dir);

                if (dir <= 0) // Ignore any sets <= 0 or non-number
                    break;

                if (dir > 0xFF) // Clamp to 1 byte
                    dir = 0xFF;

                appearance.Direction = (AtomDirection)dir;
                break;
            case "pixel_x":
                appearance.PixelOffset.X = Offset16(value);
                break;
            case "pixel_y":
                appearance.PixelOffset.Y = Offset16(value);
                break;
            case "pixel_w":
                appearance.PixelOffset2.X = Offset16(value);
                break;
            case "pixel_z":
                appearance.PixelOffset2.Y = Offset16(value);
                break;
            case "icon_w":
                appearance.IconOffset.X = Offset16(value);
                break;
            case "icon_z":
                appearance.IconOffset.Y = Offset16(value);
                break;
            case "color":
                if(value.TryGetValueAsDreamList(out var list)) {
                    if (TryListAsColorText(list, out var listColor)) {
                        appearance.SetColor(listColor);
                        break;
                    }

                    if(DreamProcNativeHelpers.TryParseColorMatrix(list, out var matrix)) {
                        appearance.SetColor(in matrix);
                        break;
                    }

                    // A list of another length is no color, not an error (BYOND 516)
                    appearance.SetColor(ColorMatrix.Identity);
                    break;
                }

                value.TryGetValueAsString(out var colorString);
                colorString ??= "white";
                appearance.SetColor(colorString);
                break;
            case "layer":
                value.TryGetValueAsFloat(out appearance.Layer);
                break;
            case "invisibility":
                value.TryGetValueAsInteger(out int vis);
                vis = Math.Clamp(vis, -127, 127); // DM ref says [0, 101]. BYOND compiler says [-127, 127]
                appearance.Invisibility = (sbyte)vis;
                break;
            case "opacity":
                // Any true value is opaque
                appearance.Opacity = value.IsTruthy();
                break;
            case "mouse_opacity": {
                // A byte (under 0 wraps, over 255 is 255), then the low 2 bits: 4 is 0, -1 is 3
                var whole = WholeOrZero(value);
                int mouseOpacity = whole < 0 ? (byte)(sbyte)Math.Max(whole, -128) : (int)Math.Min(whole, 255);
                appearance.MouseOpacity = (MouseOpacity)(mouseOpacity & 3);
                break;
            }
            case "plane":
                // A 16-bit number that wraps: 32768 is -32768, 65536 is 0; +inf is -1, -inf is 1
                if (value.TryGetValueAsFloat(out var planeFloat) && float.IsInfinity(planeFloat))
                    appearance.Plane = planeFloat > 0 ? -1 : 1;
                else
                    appearance.Plane = (short)(long)WholeOrZero(value);
                break;
            case "blend_mode":
                appearance.BlendMode = (BlendMode)ClampedWhole(value, 0, 255);
                break;
            case "appearance_flags":
                // 0 to 65535, then only the 12 flag bits and OpenDream's OD_MAP_TURN.
                // A value above 65535 gives the 12 bits only, as BYOND.
                var flagMask = ClampedWhole(value, 0, 65536) > 65535 ? 4095 : 4095 | (int)AppearanceFlags.OdMapTurn;
                appearance.AppearanceFlags = (AppearanceFlags)(ClampedWhole(value, 0, 65535) & flagMask);
                break;
            case "alpha":
                value.TryGetValueAsFloat(out float floatAlpha);
                appearance.Alpha = (byte) Math.Clamp(floatAlpha, 0, 255);
                break;
            case "glide_size":
                value.TryGetValueAsFloat(out float glideSize);
                appearance.GlideSize = glideSize;
                break;
            case "render_source":
                value.TryGetValueAsString(out appearance.RenderSource);
                break;
            case "render_target":
                value.TryGetValueAsString(out appearance.RenderTarget);
                break;
            case "transform":
                float[] transformArray = value.TryGetValueAsDreamObject<DreamObjectMatrix>(out var transform)
                    ? DreamObjectMatrix.MatrixToTransformFloatArray(transform)
                    : MutableAppearance.Default.Transform;

                appearance.Transform = transformArray;
                break;
            case "verbs":
                // Only a list or null. Anything else is an error, and the verbs stay as they are.
                if (!value.IsNull && !value.TryGetValueAsDreamList(out _))
                    throw new DMException($"Cannot set verbs to {value}");

                appearance.Verbs.Clear();

                if (value.TryGetValueAsDreamList(out var valueList)) {
                    foreach (DreamValue verbValue in valueList.EnumerateValues()) {
                        if (!verbValue.TryGetValueAsProc(out var verb))
                            continue;

                        if (!verb.VerbId.HasValue)
                            VerbSystem?.RegisterVerb(verb);
                        if (!verb.VerbId.HasValue)
                            continue;
                        if (appearance.Verbs.Contains(verb.VerbId!.Value))
                            continue;

                        appearance.Verbs.Add(verb.VerbId.Value);
                    }
                }

                break;
            case "maptext":
                if(value == DreamValue.Null)
                    appearance.Maptext = null;
                else
                    value.TryGetValueAsString(out appearance.Maptext);
                break;
            case "maptext_height":
                appearance.MaptextSize.Y = MaptextSize(value);
                break;
            case "maptext_width":
                appearance.MaptextSize.X = MaptextSize(value);
                break;
            case "maptext_x":
                appearance.MaptextOffset.X = Offset16(value);
                break;
            case "maptext_y":
                appearance.MaptextOffset.Y = Offset16(value);
                break;
            case "mouse_drag_pointer":
                value.TryGetValueAsInteger(out appearance.MouseDragPointer);
                break;
            case "mouse_drop_pointer":
                value.TryGetValueAsInteger(out appearance.MouseDropPointer);
                break;
            case "vis_flags":
                appearance.VisFlags = (VisFlags)ClampedWhole(value, 0, 65535);
                break;
            case "animate_movement": {
                // 0 to 3 (NO_STEPS .. SYNC_STEPS); anything else is 0
                var animate = WholeOrZero(value);
                appearance.AnimateMovement = animate is >= 0 and <= 3 ? (int)animate : 0;
                break;
            }
            case "mouse_drop_zone":
                appearance.MouseDropZone = value.IsTruthy();
                break;
            case "mouse_over_pointer":
                value.TryGetValueAsInteger(out appearance.MouseOverPointer);
                break;
            case "appearance":
                throw new Exception("Cannot assign the appearance var on an appearance");

            // These should be handled by the DreamObject if being accessed through that
            case "overlays":
            case "underlays":
                throw new Exception($"Cannot assign the {varName} var on an appearance");

            // TODO: filters
            //       It's handled separately by whatever is calling SetAppearanceVar currently
            default:
                throw new ArgumentException($"Invalid appearance var {varName}");
        }
    }

    /// <summary>
    /// Reads a var of an appearance with no object (overlays[i], atom.appearance), as BYOND does.
    /// False when BYOND has no such var on an appearance.
    /// </summary>
    public bool TryGetBareAppearanceVar(MutableAppearance appearance, string varName, out DreamValue value) {
        switch (varName) {
            case "type": // BYOND gives /image
                value = new(_objectTree.Image);
                return true;
            case "parent_type":
                value = new(_objectTree.Datum);
                return true;
            case "tag":
                value = DreamValue.Null;
                return true;
            case "override":
                value = appearance.Override ? DreamValue.True : DreamValue.False;
                return true;
            case "density":
                value = (appearance.UndrawnVars ?? UndrawnVars.Default).Density ? DreamValue.True : DreamValue.False;
                return true;
            case "luminosity":
                value = new((appearance.UndrawnVars ?? UndrawnVars.Default).Luminosity);
                return true;
            case "infra_luminosity":
                value = new((appearance.UndrawnVars ?? UndrawnVars.Default).InfraLuminosity);
                return true;
            case "gender":
                value = TextOrNull((appearance.UndrawnVars ?? UndrawnVars.Default).Gender);
                return true;
            case "suffix":
                value = TextOrNull(appearance.UndrawnVars?.Suffix);
                return true;
            case "text":
                value = TextOrNull(appearance.UndrawnVars?.Text);
                return true;
            case "screen_loc":
                value = TextOrNull(appearance.UndrawnVars?.ScreenLoc);
                return true;
            case "filters":
                value = new(new DreamAppearanceFilterList(_objectTree, appearance.Filters));
                return true;
            case "vis_flags": // Every appearance has it, but only atoms and mutable appearances can read it
                value = DreamValue.Null;
                return false;
        }

        if (!IsValidAppearanceVar(varName)) {
            value = DreamValue.Null;
            return false;
        }

        value = GetAppearanceVar(appearance, varName);
        return true;
    }

    /// <summary>
    /// A var of a mutable appearance. The plain vars are read here: an immutable copy for each read was most of the
    /// garbage of image var reads. The others (color, transform, lists) still go through a copy.
    /// </summary>
    [MustDisposeResource]
    public DreamValue GetAppearanceVar(MutableAppearance appearance, string varName) {
        switch (varName) {
            case "name":
                return appearance.Name != null ? new(appearance.Name) : DreamValue.Null;
            case "desc":
                return appearance.Desc != null ? new(appearance.Desc) : DreamValue.Null;
            case "icon":
                if (appearance.Icon == null || !_resourceManager.TryLoadResource(appearance.Icon.Value, out var iconResource))
                    return DreamValue.Null;
                return new(iconResource);
            case "icon_state":
                return appearance.IconState != null ? new(appearance.IconState) : DreamValue.Null;
            case "dir":
                return new((int) appearance.Direction);
            case "pixel_x":
                return new(appearance.PixelOffset.X);
            case "pixel_y":
                return new(appearance.PixelOffset.Y);
            case "pixel_w":
                return new(appearance.PixelOffset2.X);
            case "pixel_z":
                return new(appearance.PixelOffset2.Y);
            case "icon_w":
                return new(appearance.IconOffset.X);
            case "icon_z":
                return new(appearance.IconOffset.Y);
            case "layer":
                return new(appearance.Layer);
            case "invisibility":
                return new(appearance.Invisibility);
            case "opacity":
                return appearance.Opacity ? DreamValue.True : DreamValue.False;
            case "mouse_opacity":
                return new((int)appearance.MouseOpacity);
            case "plane":
                return new(appearance.Plane);
            case "blend_mode":
                return new((int) appearance.BlendMode);
            case "appearance_flags":
                return new((int) appearance.AppearanceFlags);
            case "alpha":
                return new(appearance.Alpha);
            case "glide_size":
                return new(appearance.GlideSize);
            case "render_source":
                return appearance.RenderSource != null ? new DreamValue(appearance.RenderSource) : DreamValue.Null;
            case "render_target":
                return appearance.RenderTarget != null ? new DreamValue(appearance.RenderTarget) : DreamValue.Null;
            case "maptext":
                return appearance.Maptext != null ? new DreamValue(appearance.Maptext) : DreamValue.Null;
            case "maptext_height":
                return new(appearance.MaptextSize.Y);
            case "maptext_width":
                return new(appearance.MaptextSize.X);
            case "maptext_x":
                return new(appearance.MaptextOffset.X);
            case "maptext_y":
                return new(appearance.MaptextOffset.Y);
            case "mouse_drag_pointer":
                return new(appearance.MouseDragPointer);
            case "mouse_drop_pointer":
                return new(appearance.MouseDropPointer);
            case "vis_flags":
                return new((int)appearance.VisFlags);
            case "animate_movement":
                return new(appearance.AnimateMovement);
            case "mouse_drop_zone":
                return appearance.MouseDropZone ? DreamValue.True : DreamValue.False;
            case "mouse_over_pointer":
                return new(appearance.MouseOverPointer);
            default:
                return GetAppearanceVar(new ImmutableAppearance(appearance, null), varName);
        }
    }

    [MustDisposeResource]
    public DreamValue GetAppearanceVar(ImmutableAppearance appearance, string varName) {
        switch (varName) {
            case "name":
                return appearance.Name != null ? new(appearance.Name) : DreamValue.Null;
            case "desc":
                if (appearance.Desc == null)
                    return DreamValue.Null;
                return new(appearance.Desc);
            case "icon":
                if (appearance.Icon == null)
                    return DreamValue.Null;
                if (!_resourceManager.TryLoadResource(appearance.Icon.Value, out var iconResource))
                    return DreamValue.Null;

                return new(iconResource);
            case "icon_state":
                if (appearance.IconState == null)
                    return DreamValue.Null;

                return new(appearance.IconState);
            case "dir":
                return new((int) appearance.Direction);
            case "pixel_x":
                return new(appearance.PixelOffset.X);
            case "pixel_y":
                return new(appearance.PixelOffset.Y);
            case "pixel_w":
                return new(appearance.PixelOffset2.X);
            case "pixel_z":
                return new(appearance.PixelOffset2.Y);
            case "icon_w":
                return new(appearance.IconOffset.X);
            case "icon_z":
                return new(appearance.IconOffset.Y);
            case "color":
                if(!appearance.ColorMatrix.Equals(ColorMatrix.Identity)) {
                    var matrixList = _objectTree.CreateList(20);
                    foreach (float entry in appearance.ColorMatrix.GetValues())
                        matrixList.AddValue(new DreamValue(entry));
                    return new DreamValue(matrixList);
                }

                if (appearance.Color == Color.White) {
                    return DreamValue.Null;
                }

                // No alpha part (BYOND). Each part rounds to the nearest byte: 0.5 is 0x80 (BYOND 516)
                var c = appearance.Color;
                static int Byte(float f) => Math.Clamp((int)MathF.Round(f * 255f, MidpointRounding.AwayFromZero), 0, 255);
                return new DreamValue($"#{Byte(c.R):x2}{Byte(c.G):x2}{Byte(c.B):x2}");
            case "layer":
                return new(appearance.Layer);
            case "invisibility":
                return new(appearance.Invisibility);
            case "opacity":
                return appearance.Opacity ? DreamValue.True : DreamValue.False;
            case "mouse_opacity":
                return new((int)appearance.MouseOpacity);
            case "plane":
                return new(appearance.Plane);
            case "blend_mode":
                return new((int) appearance.BlendMode);
            case "appearance_flags":
                return new((int) appearance.AppearanceFlags);
            case "alpha":
                return new(appearance.Alpha);
            case "glide_size":
                return new(appearance.GlideSize);
            case "render_source":
                return (appearance.RenderSource != null)
                    ? new DreamValue(appearance.RenderSource)
                    : DreamValue.Null;
            case "render_target":
                return (appearance.RenderTarget != null)
                    ? new DreamValue(appearance.RenderTarget)
                    : DreamValue.Null;
            case "transform":
                var transform = appearance.Transform;
                var matrix = DreamObjectMatrix.MakeMatrix(_objectTree,
                    transform[0], transform[2], transform[4],
                    transform[1], transform[3], transform[5]);

                return new(matrix);
            case "maptext":
                return (appearance.Maptext != null)
                    ? new DreamValue(appearance.Maptext)
                    : DreamValue.Null;
            case "maptext_height":
                return new(appearance.MaptextSize.Y);
            case "maptext_width":
                return new(appearance.MaptextSize.X);
            case "maptext_x":
                return new(appearance.MaptextOffset.X);
            case "maptext_y":
                return new(appearance.MaptextOffset.Y);
            case "mouse_drag_pointer":
                return new(appearance.MouseDragPointer);
            case "mouse_drop_pointer":
                return new(appearance.MouseDropPointer);
            case "vis_flags":
                return new((int)appearance.VisFlags);
            case "animate_movement":
                return new(appearance.AnimateMovement);
            case "mouse_drop_zone":
                return appearance.MouseDropZone ? DreamValue.True : DreamValue.False;
            case "mouse_over_pointer":
                return new(appearance.MouseOverPointer);
            case "appearance":
                MutableAppearance appearanceCopy = appearance.ToMutable(); // Return a copy
                return new(appearanceCopy);
            case "verbs": {
                var verbs = _objectTree.CreateList(appearance.Verbs.Length);
                if (VerbSystem != null) {
                    foreach (var verbId in appearance.Verbs) {
                        verbs.AddValue(new(VerbSystem.GetVerb(verbId)));
                    }
                }

                return new(verbs);
            }

            // These should be handled by an atom if referenced through one
            case "overlays":
            case "underlays":
                // In BYOND this just creates a new normal list
                var lays = varName == "overlays" ? appearance.Overlays : appearance.Underlays;
                var list = _objectTree.CreateList(lays.Length);

                if (AppearanceSystem != null) {
                    foreach (var lay in lays) {
                        list.AddValue(new(lay.ToMutable()));
                    }
                }

                return new(list);

            // TODO: filters
            //       It's handled separately by whatever is calling GetAppearanceVar currently
            default:
                throw new ArgumentException($"Invalid appearance var {varName}");
        }
    }

    /// <summary>
    /// Gets an atom's appearance. Will throw if the appearance system is not available.
    /// </summary>
    /// <param name="atom">The atom to find the appearance of.</param>
    public ImmutableAppearance MustGetAppearance(DreamObject atom) {
        return atom switch {
            DreamObjectArea area => area.Appearance,
            DreamObjectTurf turf => turf.Appearance,
            DreamObjectMovable movable => movable.SpriteComponent.Appearance!,
            DreamObjectImage image => image.IsMutableAppearance
                ? AppearanceSystem?.AddAppearance(image.MutableAppearance!, registerAppearance: false) ?? new ImmutableAppearance(image.MutableAppearance!, null)
                : image.Appearance!,
            DreamObjectClient client when client.GetOrCreatePixelSprite()?.Appearance is { } pixelAppearance => pixelAppearance,
            _ => throw new Exception($"Cannot get appearance of {atom}")
        };
    }

    /// <summary>
    /// Optionally looks up for an appearance. Does not try to create a new one when one is not found for this atom.
    /// </summary>
    public bool TryGetAppearance(DreamObject atom, [NotNullWhen(true)] out ImmutableAppearance? appearance) {
        appearance = atom switch {
            DreamObjectArea area => area.Appearance,
            DreamObjectTurf turf => turf.Appearance,
            DreamObjectMovable { SpriteComponent.Appearance: { } movableAppearance } => movableAppearance,
            DreamObjectImage image => image.IsMutableAppearance
                ? AppearanceSystem!.AddAppearance(image.MutableAppearance!, registerAppearance: false)
                : image.Appearance,
            _ => null
        };

        return appearance is not null;
    }

    public void UpdateAppearance(DreamObject atom, Action<MutableAppearance> update) {
        // A mutable_appearance changes its own appearance. SetMutableAppearance would make its overlays list again.
        if (atom is DreamObjectImage { IsMutableAppearance: true, MutableAppearance: { } ownAppearance }) {
            update(ownAppearance);
            return;
        }

        ImmutableAppearance immutableAppearance = MustGetAppearance(atom);
        using var appearance = immutableAppearance.ToMutable(); // Clone the appearance
        update(appearance);
        SetAtomAppearance(atom, appearance);
    }

    /// <param name="intern">Use the shared copy of the appearance. Only images use it; atoms share theirs when sent.</param>
    public void SetAtomAppearance(DreamObject atom, MutableAppearance appearance, bool intern = false) {
        if (atom is DreamObjectImage image) {
            if(image.IsMutableAppearance)
                image.SetMutableAppearance(appearance);
            else if (image.SpriteComponent != null)
                SetSpriteAppearance(new(image.Entity, image.SpriteComponent), appearance);
            else
                image.SetEntitylessAppearance(intern && AppearanceSystem != null
                    ? AppearanceSystem.AddAppearance(appearance)
                    : new ImmutableAppearance(appearance, AppearanceSystem));
            return;
        }

        appearance.EnabledMouseEvents = GetEnabledMouseEvents(atom);

        if (atom is DreamObjectTurf turf) {
            _dreamMapManager.SetTurfAppearance(turf, appearance);
        } else if (atom is DreamObjectMovable movable) {
            SetSpriteAppearance(new(movable.Entity, movable.SpriteComponent), appearance);
        } else if (atom is DreamObjectArea area) {
            _dreamMapManager.SetAreaAppearance(area, appearance);
        }
    }

    /// <summary>Registers the appearances of this tick and sends them, then the client.screen changes that use them,
    /// before PVS sends the states</summary>
    public void RegisterPendingAppearances() {
        DMISpriteSystem?.RegisterPendingAppearances();
        AppearanceSystem?.SendQueued();
        AreaSystem?.Flush();
        ScreenOverlaySystem?.SendPending();
    }

    public void SetMovableScreenLoc(DreamObjectMovable movable, ScreenLocation? screenLocation) {
        DMISpriteSystem?.SetSpriteScreenLocation(new(movable.Entity, movable.SpriteComponent), screenLocation);
    }

    public void SetMovableBounds(DreamObjectMovable movable, Vector2i boundOffset, Vector2i boundSize) {
        DMISpriteSystem?.SetSpriteBounds(new(movable.Entity, movable.SpriteComponent), boundOffset, boundSize);
    }

    /// <summary>A new image entity takes its entity-less appearance</summary>
    public void SetSpriteAppearance(Entity<DMISpriteComponent> ent, ImmutableAppearance appearance) {
        if (DMISpriteSystem != null)
            DMISpriteSystem.SetSpriteAppearanceRegistered(ent, appearance);
        else
            DMISpriteSystem.SetSpriteAppearance(ent, appearance);
    }

    public void SetSpriteAppearance(Entity<DMISpriteComponent> ent, MutableAppearance appearance) {
        if (DMISpriteSystem != null) {
            DMISpriteSystem.SetSpriteAppearance(ent, appearance);
        } else {
            DMISpriteSystem.SetSpriteAppearance(ent, new ImmutableAppearance(appearance, null));
        }
    }

    public void AnimateAppearance(DreamObject atom, TimeSpan duration, AnimationEasing easing, int loop, AnimationFlags flags, int delay, bool chainAnim, string? tag, string? command, Action<MutableAppearance> animate) {
        MutableAppearance appearance;
        EntityUid targetEntity;
        DMISpriteComponent? targetComponent = null;
        uint? turfId = null;

        if (atom is DreamObjectMovable movable) {
            targetEntity = movable.Entity;
            targetComponent = movable.SpriteComponent;
            appearance = MustGetAppearance(atom).ToMutable();
        } else if (atom is DreamObjectImage { IsMutableAppearance: false } image) {
            // An image animated before a client shows it (TGMC's order copies flash, then go into client.images):
            // the client runs the animation from now, as BYOND. So it needs its entity now.
            if (image.SpriteComponent == null && DMISpriteSystem != null)
                image.GetOrCreateEntity();

            if (image.SpriteComponent == null) {
                // No sprite system (DM unit tests): the end state
                using var endAppearance = MustGetAppearance(atom).ToMutable();
                animate(endAppearance);
                SetAtomAppearance(atom, endAppearance);
                return;
            }

            targetEntity = image.Entity;
            targetComponent = image.SpriteComponent;
            appearance = MustGetAppearance(atom).ToMutable();
        } else if (atom is DreamObjectTurf turf) {
            targetEntity = EntityUid.Invalid;
            appearance = turf.Appearance.ToMutable();
        } else if (atom is DreamObjectArea area) {
            return;
            //TODO: animate area appearance
            //area appearance should be an overlay on turfs, so could maybe get away with animating that?
        } else if (atom is DreamObjectClient client) {
            // client.pixel_x/y/w/z live in the appearance of the client's pixel entity (TGMC's scopes and binoculars)
            if (client.GetOrCreatePixelSprite() is not { Appearance: { } pixelAppearance } pixelSprite) {
                using var endAppearance = MutableAppearance.Get();
                animate(endAppearance);
                return;
            }

            targetEntity = client.PixelEntity;
            targetComponent = pixelSprite;
            appearance = pixelAppearance.ToMutable();
        } else if (atom is DreamObjectFilter filter) {
            return;
            //TODO: animate filters
        } else
            throw new ArgumentException($"Cannot animate appearance of {atom}");

        // The first step starts from the vars as they are now, also those set in this tick that no client has yet.
        // A parallel animate() starts a new sequence too.
        uint? startAppearanceId = null;
        var newSequence = !chainAnim || (flags & AnimationFlags.AnimationParallel) != 0;
        // A sprite's new appearance is registered at the end of the tick; register this one now to send its id
        if (newSequence && targetComponent is not null && AppearanceSystem?.AddAppearance(MustGetAppearance(atom)).TryGetId(out var startId) is true)
            startAppearanceId = startId;
        else if (newSequence && atom is DreamObjectTurf startTurf && startTurf.Appearance.TryGetId(out var turfStartId))
            startAppearanceId = turfStartId;

        animate(appearance);

        if(targetComponent is not null) {
            // Don't send the updated appearance to clients, they will animate it
            if (DMISpriteSystem != null)
                DMISpriteSystem.SetSpriteAppearance(new(targetEntity, targetComponent), appearance, dirty: false);
            else // No sprite system (DM unit tests): the end state still holds on the server
                SetSpriteAppearance(new(targetEntity, targetComponent), appearance);
        } else if (atom is DreamObjectTurf turf) {
            // The turf holds the end look; the client animates that turf only, found by its place (T76)
            _dreamMapManager.SetTurfAppearance(turf, appearance);
            turfId = turf.Appearance.MustGetId();
        }

        (int X, int Y, int Z)? turfPos = atom is DreamObjectTurf placed ? (placed.X, placed.Y, placed.Z) : null;

        string? atomRef = null;
        if (command is not null) {
            using var atomValue = new DreamValue(atom);
            atomRef = _refManager.GetRefString(atomValue);
        }

        // Pass the EntityUid so ServerAppearanceSystem can PVS-filter the event.
        AppearanceSystem?.Animate(targetEntity, appearance, duration, easing, loop, flags, delay, chainAnim, turfId, tag, command, atomRef, startAppearanceId, turfPos);
        // Nothing keeps the copy (each use above makes an immutable one): back to the pool
        appearance.Dispose();
    }

    public void StopAppearanceAnimation(DreamObject atom, string? tag) {
        EntityUid entity = EntityUid.Invalid;
        uint? turfId = null;
        (int X, int Y, int Z)? turfPos = null;

        if (atom is DreamObjectMovable movable) {
            entity = movable.Entity;
        } else if (atom is DreamObjectImage { IsMutableAppearance: false } image) {
            if (image.Entity == EntityUid.Invalid)
                return; // Entity-less images have no client-side animations to stop
            entity = image.Entity;
        } else if (atom is DreamObjectTurf turf) {
            turfId = turf.Appearance.MustGetId();
            turfPos = (turf.X, turf.Y, turf.Z);
        } else if (atom is DreamObjectClient { PixelEntity: var pixelEntity }) {
            if (pixelEntity == EntityUid.Invalid)
                return;
            entity = pixelEntity;
        } else if (atom is DreamObjectArea or DreamObjectFilter) {
            return;
        } else {
            throw new ArgumentException($"Cannot stop appearance animation of {atom}");
        }

        AppearanceSystem?.StopAnimation(entity, turfId, tag, turfPos);
    }

    private static DreamValue TextOrNull(string? text) => text != null ? new(text) : DreamValue.Null;

    /// <summary>The atom or image's density, gender and so on. Null if they're all default.</summary>
    public UndrawnVars? GetUndrawnVars(DreamObject atom) {
        var typeVars = GetUndrawnVars(atom.ObjectDefinition);
        var (density, luminosity, infraLuminosity, gender, suffix, text, screenLoc) = typeVars ?? UndrawnVars.Default;

        if (atom.TryGetVariable("density", out var densityVar))
            density = densityVar.IsTruthy();
        if (atom.TryGetVariable("luminosity", out var luminosityVar))
            luminosityVar.TryGetValueAsFloat(out luminosity);
        if (atom.TryGetVariable("infra_luminosity", out var infraVar))
            infraVar.TryGetValueAsFloat(out infraLuminosity);
        if (atom.TryGetVariable("gender", out var genderVar))
            genderVar.TryGetValueAsString(out gender);
        if (atom.TryGetVariable("suffix", out var suffixVar))
            suffixVar.TryGetValueAsString(out suffix);
        if (atom.TryGetVariable("text", out var textVar))
            textVar.TryGetValueAsString(out text);
        if (atom.TryGetVariable("screen_loc", out var screenLocVar))
            screenLocVar.TryGetValueAsString(out screenLoc);

        // Most still have their type's values
        var vars = typeVars ?? UndrawnVars.Default;
        if (vars.Density == density && vars.Luminosity.Equals(luminosity) && vars.InfraLuminosity.Equals(infraLuminosity) &&
            vars.Gender == gender && vars.Suffix == suffix && vars.Text == text && vars.ScreenLoc == screenLoc)
            return typeVars;

        vars = new(density, luminosity, infraLuminosity, gender, suffix, text, screenLoc);
        return vars == UndrawnVars.Default ? null : vars;
    }

    private UndrawnVars? GetUndrawnVars(DreamObjectDefinition def) {
        if (_definitionUndrawnVars.TryGetValue(def, out var vars))
            return vars;

        def.TryGetVariable("density", out var density);
        def.TryGetVariable("luminosity", out var luminosityVar);
        def.TryGetVariable("infra_luminosity", out var infraVar);
        def.TryGetVariable("gender", out var genderVar);
        def.TryGetVariable("suffix", out var suffixVar);
        def.TryGetVariable("text", out var textVar);
        def.TryGetVariable("screen_loc", out var screenLocVar);
        luminosityVar.TryGetValueAsFloat(out var luminosity);
        infraVar.TryGetValueAsFloat(out var infraLuminosity);
        genderVar.TryGetValueAsString(out var gender);
        suffixVar.TryGetValueAsString(out var suffix);
        textVar.TryGetValueAsString(out var text);
        screenLocVar.TryGetValueAsString(out var screenLoc);

        vars = new(density.IsTruthy(), luminosity, infraLuminosity, gender, suffix, text, screenLoc);
        if (vars == UndrawnVars.Default)
            vars = null;
        _definitionUndrawnVars.Add(def, vars);
        return vars;
    }

    /// <summary>
    /// Applies an appearance's density, gender and so on to an atom or image. Atoms only get density and screen_loc
    /// from a /mutable_appearance object, while images get screen_loc from anything.
    /// </summary>
    public void TakeUndrawnVars(DreamObject atom, DreamValue from, MutableAppearance appearance, bool all = false) {
        var vars = appearance.UndrawnVars;
        appearance.UndrawnVars = null; // The object's own vars hold these now

        var old = GetUndrawnVars(atom);
        if (vars == old)
            return;

        vars ??= UndrawnVars.Default;
        old ??= UndrawnVars.Default;
        var image = atom as DreamObjectImage;
        var takesAll = all || image is { IsMutableAppearance: true } ||
                       (from.TryGetValueAsDreamObject<DreamObjectImage>(out var source) && source.IsMutableAppearance);

        if (takesAll && vars.Density != old.Density)
            atom.SetVariable("density", vars.Density ? DreamValue.True : DreamValue.False);
        if ((takesAll || image != null) && vars.ScreenLoc != old.ScreenLoc && atom is DreamObjectImage or DreamObjectMovable)
            atom.SetVariable("screen_loc", TextOrNull(vars.ScreenLoc));
        if (!vars.Luminosity.Equals(old.Luminosity))
            atom.SetVariable("luminosity", new(vars.Luminosity));
        if (!vars.InfraLuminosity.Equals(old.InfraLuminosity))
            atom.SetVariable("infra_luminosity", new(vars.InfraLuminosity));
        if (vars.Gender != old.Gender)
            atom.SetVariable("gender", TextOrNull(vars.Gender));
        if (vars.Suffix != old.Suffix)
            atom.SetVariable("suffix", TextOrNull(vars.Suffix));
        if (vars.Text != old.Text)
            atom.SetVariable("text", TextOrNull(vars.Text));
    }

    public bool TryCreateAppearanceFrom(DreamValue value, [NotNullWhen(true)] out MutableAppearance? appearance) {
        if (value.TryGetValueAsAppearance(out var copyFromAppearance)) {
            appearance = MutableAppearance.GetCopy(copyFromAppearance);
            return true;
        }

        if (value.TryGetValueAsDreamObject<DreamObjectImage>(out var copyFromImage)) {
            if (copyFromImage.IsMutableAppearance)
                copyFromImage.MaterializeOverlayTexts();

            // A /mutable_appearance is copied as is: the round trip through an immutable appearance lost DirAssigned
            appearance = copyFromImage is { IsMutableAppearance: true, MutableAppearance: { } mutable }
                ? MutableAppearance.GetCopy(mutable)
                : MustGetAppearance(copyFromImage).ToMutable();
            appearance.UndrawnVars = GetUndrawnVars(copyFromImage);
            return true;
        }

        if (value.TryGetValueAsType(out var copyFromType)) {
            appearance = MutableAppearance.GetCopy(GetAppearanceFromDefinition(copyFromType.ObjectDefinition));
            appearance.UndrawnVars = GetUndrawnVars(copyFromType.ObjectDefinition);
            return true;
        }

        if (value.TryGetValueAsDreamObject<DreamObjectAtom>(out var copyFromAtom)) {
            appearance = MustGetAppearance(copyFromAtom).ToMutable();
            appearance.UndrawnVars = GetUndrawnVars(copyFromAtom);
            return true;
        }

        if (_resourceManager.TryLoadIcon(value, out var iconResource)) {
            appearance = MutableAppearance.Get();
            appearance.Icon = iconResource.Id;

            return true;
        }

        appearance = null;
        return false;
    }

    /// <summary>Creates the appearance the atom or image has after setting its appearance to this value</summary>
    public bool TryCreateAppearanceFor(DreamObject atom, DreamValue value, [NotNullWhen(true)] out MutableAppearance? appearance) {
        if (value.TryGetValueAsString(out var iconState)) { // Text is the icon_state, as for an overlay
            appearance = MutableAppearance.Get();
            appearance.IconState = iconState;
        } else if (!TryCreateAppearanceFrom(value, out appearance)) {
            if (atom is not DreamObjectImage { IsMutableAppearance: true })
                return false;

            // Anything else resets it to a blank /mutable_appearance
            appearance = MutableAppearance.Get();
            appearance.Plane = 0;
        }

        appearance.VisContents.Clear();
        if (atom is DreamObjectImage { IsMutableAppearance: true }) // The dir is copied too
            return true;

        // It keeps its own vis_contents
        var old = MustGetAppearance(atom);
        appearance.VisContents.AddRange(old.VisContents);

        // BYOND 516 keeps the dir and verbs unless it's set from a /mutable_appearance object
        if (value.TryGetValueAsDreamObject<DreamObjectImage>(out var source) && source.IsMutableAppearance)
            return true;

        appearance.Direction = old.Direction;
        appearance.Verbs.Clear();
        appearance.Verbs.AddRange(old.Verbs);
        return true;
    }

    // TODO: This should probably return an ImmutableAppearance so they don't have to be sent through ServerAppearanceSystem.AddAppearance()
    public MutableAppearance GetAppearanceFromDefinition(DreamObjectDefinition def) {
        if (_definitionAppearanceCache.TryGetValue(def, out var appearance))
            return appearance;

        def.TryGetVariable("name", out var nameVar);
        def.TryGetVariable("desc", out var descVar);
        def.TryGetVariable("icon", out var iconVar);
        def.TryGetVariable("icon_state", out var stateVar);
        def.TryGetVariable("color", out var colorVar);
        def.TryGetVariable("alpha", out var alphaVar);
        def.TryGetVariable("glide_size", out var glideSizeVar);
        def.TryGetVariable("dir", out var dirVar);
        def.TryGetVariable("invisibility", out var invisibilityVar);
        def.TryGetVariable("opacity", out var opacityVar);
        def.TryGetVariable("mouse_opacity", out var mouseVar);
        def.TryGetVariable("pixel_x", out var xVar);
        def.TryGetVariable("pixel_y", out var yVar);
        def.TryGetVariable("pixel_w", out var wVar);
        def.TryGetVariable("pixel_z", out var zVar);
        def.TryGetVariable("layer", out var layerVar);
        def.TryGetVariable("plane", out var planeVar);
        def.TryGetVariable("render_source", out var renderSourceVar);
        def.TryGetVariable("render_target", out var renderTargetVar);
        def.TryGetVariable("blend_mode", out var blendModeVar);
        def.TryGetVariable("appearance_flags", out var appearanceFlagsVar);
        def.TryGetVariable("maptext", out var maptextVar);
        def.TryGetVariable("maptext_width", out var maptextWidthVar);
        def.TryGetVariable("maptext_height", out var maptextHeightVar);
        def.TryGetVariable("maptext_x", out var maptextXVar);
        def.TryGetVariable("maptext_y", out var maptextYVar);
        def.TryGetVariable("mouse_over_pointer", out var mouseOverPointer);
	    def.TryGetVariable("mouse_drag_pointer", out var mouseDragPointer);
	    def.TryGetVariable("mouse_drop_pointer", out var mouseDropPointer);
	    def.TryGetVariable("mouse_drop_zone", out var mouseDropZone);
        def.TryGetVariable("vis_flags", out var visFlagsVar);

        appearance = MutableAppearance.Get();
        SetAppearanceVar(appearance, "name", nameVar);
        SetAppearanceVar(appearance, "desc", descVar);
        SetAppearanceVar(appearance, "icon", iconVar);
        SetAppearanceVar(appearance, "icon_state", stateVar);
        SetAppearanceVar(appearance, "color", colorVar);
        SetAppearanceVar(appearance, "alpha", alphaVar);
        SetAppearanceVar(appearance, "glide_size", glideSizeVar);
        SetAppearanceVar(appearance, "dir", dirVar);
        SetAppearanceVar(appearance, "invisibility", invisibilityVar);
        SetAppearanceVar(appearance, "opacity", opacityVar);
        SetAppearanceVar(appearance, "mouse_opacity", mouseVar);
        SetAppearanceVar(appearance, "pixel_x", xVar);
        SetAppearanceVar(appearance, "pixel_y", yVar);
        // Types set these as defaults too: TGMC's busy icon sits a tile above its owner with pixel_z = 32
        SetAppearanceVar(appearance, "pixel_w", wVar);
        SetAppearanceVar(appearance, "pixel_z", zVar);
        SetAppearanceVar(appearance, "layer", layerVar);
        SetAppearanceVar(appearance, "plane", planeVar);
        SetAppearanceVar(appearance, "render_source", renderSourceVar);
        SetAppearanceVar(appearance, "render_target", renderTargetVar);
        SetAppearanceVar(appearance, "blend_mode", blendModeVar);
        SetAppearanceVar(appearance, "appearance_flags", appearanceFlagsVar);
        SetAppearanceVar(appearance, "maptext", maptextVar);
        SetAppearanceVar(appearance, "maptext_width", maptextWidthVar);
        SetAppearanceVar(appearance, "maptext_height", maptextHeightVar);
        SetAppearanceVar(appearance, "maptext_x", maptextXVar);
        SetAppearanceVar(appearance, "maptext_y", maptextYVar);
        SetAppearanceVar(appearance, "mouse_over_pointer", mouseOverPointer);
	    SetAppearanceVar(appearance, "mouse_drag_pointer", mouseDragPointer);
	    SetAppearanceVar(appearance, "mouse_drop_pointer", mouseDropPointer);
	    SetAppearanceVar(appearance, "mouse_drop_zone", mouseDropZone);
        SetAppearanceVar(appearance, "vis_flags", visFlagsVar);
        if (def.TryGetVariable("animate_movement", out var animateMovementVar)) // movables only
            SetAppearanceVar(appearance, "animate_movement", animateMovementVar);

        if (def.TryGetVariable("transform", out var transformVar) && transformVar.TryGetValueAsDreamObject<DreamObjectMatrix>(out var transformMatrix)) {
            appearance.Transform = DreamObjectMatrix.MatrixToTransformFloatArray(transformMatrix);
        }

        if (def.Verbs != null) {
            foreach (var verb in def.Verbs) {
                var verbProc = _objectTree.Procs[verb.Value];

                appearance.Verbs.Add(verbProc.VerbId!.Value);
            }
        }

        _definitionAppearanceCache.Add(def, appearance);
        nameVar.Dispose();
        descVar.Dispose();
        iconVar.Dispose();
        stateVar.Dispose();
        colorVar.Dispose();
        alphaVar.Dispose();
        glideSizeVar.Dispose();
        dirVar.Dispose();
        invisibilityVar.Dispose();
        opacityVar.Dispose();
        mouseVar.Dispose();
        xVar.Dispose();
        yVar.Dispose();
        layerVar.Dispose();
        planeVar.Dispose();
        renderSourceVar.Dispose();
        renderTargetVar.Dispose();
        blendModeVar.Dispose();
        appearanceFlagsVar.Dispose();
        maptextVar.Dispose();
        maptextWidthVar.Dispose();
        maptextHeightVar.Dispose();
        maptextXVar.Dispose();
        maptextYVar.Dispose();
        mouseOverPointer.Dispose();
        mouseDragPointer.Dispose();
        mouseDropPointer.Dispose();
        mouseDropZone.Dispose();
        return appearance;
    }

    // The type's appearance with its mouse events. Without them the client sends no MouseEntered() etc. for an atom
    // that never changes its appearance.
    private MutableAppearance DefaultMovableAppearance(DreamObjectDefinition def) {
        var appearance = MutableAppearance.GetCopy(GetAppearanceFromDefinition(def));
        appearance.EnabledMouseEvents = GetEnabledMouseEvents(def);
        return appearance;
    }

    public AtomMouseEvents GetEnabledMouseEvents(DreamObject atom) => GetEnabledMouseEvents(atom.ObjectDefinition);

    private static readonly (string Proc, AtomMouseEvents Event)[] MouseProcs = [
        ("MouseDown", AtomMouseEvents.Down), ("MouseUp", AtomMouseEvents.Up), ("MouseDrag", AtomMouseEvents.Drag),
        ("MouseEntered", AtomMouseEvents.Enter), ("MouseExited", AtomMouseEvents.Exit),
        ("MouseMove", AtomMouseEvents.Move), ("MouseWheel", AtomMouseEvents.Wheel)
    ];

    private AtomMouseEvents? _clientMouseEvents;

    /// <summary>
    /// The mouse procs that game code overrides on /client. BYOND then calls them for every atom, so every atom sends
    /// those events (TGMC guns fire from client/MouseDown()). DMStandard's own client procs only call the atom's.
    /// </summary>
    private AtomMouseEvents ClientMouseEvents {
        get {
            if (_clientMouseEvents is { } known)
                return known;

            AtomMouseEvents events = 0;
            foreach (var (procName, mouseEvent) in MouseProcs) {
                if (_objectTree.Client.ObjectDefinition.TryGetProc(procName, out var proc) && proc.SuperProc != null)
                    events |= mouseEvent;
            }

            _clientMouseEvents = events;
            return events;
        }
    }

    /// <summary>A hot reload changed procs or var defaults: what is kept per type is worked out again</summary>
    public void HotReloadClearCaches() {
        _enabledMouseEvents.Clear();
        _definitionAppearanceCache.Clear();
        _definitionUndrawnVars.Clear();
    }

    public AtomMouseEvents GetEnabledMouseEvents(DreamObjectDefinition def) {
        if (!_enabledMouseEvents.TryGetValue(def, out var mouseEvents)) {
            mouseEvents = ClientMouseEvents;

            if (def.TryGetProc("MouseDown", out var mouseDownProc) && mouseDownProc is DMProc {Bytecode.Length: > 0})
                mouseEvents |= AtomMouseEvents.Down;
            if (def.TryGetProc("MouseUp", out var mouseUpProc) && mouseUpProc is DMProc {Bytecode.Length: > 0})
                mouseEvents |= AtomMouseEvents.Up;
            if (def.TryGetProc("MouseDrag", out var mouseDragProc) && mouseDragProc is DMProc {Bytecode.Length: > 0})
                mouseEvents |= AtomMouseEvents.Drag;
            if (def.TryGetProc("MouseEntered", out var mouseEnterProc) && mouseEnterProc is DMProc {Bytecode.Length: > 0})
                mouseEvents |= AtomMouseEvents.Enter;
            if (def.TryGetProc("MouseExited", out var mouseExitProc) && mouseExitProc is DMProc {Bytecode.Length: > 0})
                mouseEvents |= AtomMouseEvents.Exit;
            if (def.TryGetProc("MouseMove", out var mouseMoveProc) && mouseMoveProc is DMProc {Bytecode.Length: > 0})
                mouseEvents |= AtomMouseEvents.Move;
            if (def.TryGetProc("MouseWheel", out var mouseWheelProc) && mouseWheelProc is DMProc {Bytecode.Length: > 0})
                mouseEvents |= AtomMouseEvents.Wheel;

            _enabledMouseEvents.Add(def, mouseEvents);
        }

        return mouseEvents;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public (int X, int Y, int Z) GetAtomPosition(DreamObjectAtom atom) {
        return atom switch {
            DreamObjectMovable { Position: var pos, Z: var z } => (pos.X, pos.Y, z),
            DreamObjectTurf turf => (turf.X, turf.Y, turf.Z),
            DreamObjectArea area => (area.X, area.Y, area.Z),
            _ => ThrowCantGetPosition(atom)
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int X, int Y, int) ThrowCantGetPosition(DreamObjectAtom atom) {
        throw new Exception($"Cannot get the position of {atom}");
    }
}
