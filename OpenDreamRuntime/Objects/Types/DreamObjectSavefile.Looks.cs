using System.Linq;
using OpenDreamShared.Dream;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>Saves and loads appearances and filters</summary>
public sealed partial class DreamObjectSavefile {
    /// <summary>The vars stored for an appearance, in BYOND's order</summary>
    private static readonly string[] LookVars = {
        "name", "icon", "icon_state", "overlays", "underlays", "text", "suffix", "desc", "dir", "screen_loc", "luminosity",
        "layer", "mouse_over_pointer", "mouse_drag_pointer", "mouse_drop_pointer", "opacity", "density", "gender",
        "mouse_drop_zone", "mouse_opacity", "override", "appearance_flags", "pixel_x", "pixel_y", "pixel_z", "pixel_w",
        "glide_size", "invisibility", "infra_luminosity", "maptext", "maptext_width", "maptext_height", "transform",
        "color", "alpha", "blend_mode", "maptext_x", "maptext_y", "plane", "filters", "render_source", "render_target",
        "vis_flags", "icon_w", "icon_z"
    };

    /// <summary>BYOND's order for an atom's built-in vars. They come after the game's own vars.</summary>
    private static readonly string[] BuiltInOrder = {
        "screen_loc", "step_x", "step_y", "step_size", "glide_size", "vis_contents", "vis_flags", "tag", "name", "desc",
        "suffix", "text", "icon", "icon_state", "overlays", "underlays", "dir", "luminosity", "opacity", "density", "layer",
        "gender", "mouse_drop_zone", "contents", "invisibility", "infra_luminosity", "pixel_x", "pixel_y", "pixel_z",
        "maptext", "maptext_width", "maptext_height", "transform", "alpha", "color", "blend_mode", "maptext_x", "maptext_y",
        "plane", "appearance_flags", "pixel_w", "filters", "render_source", "render_target", "icon_w", "icon_z", "sight",
        "see_in_dark", "see_invisible", "see_infrared"
    };

    /// <summary>A blank /mutable_appearance. BYOND doesn't store vars that are the same as this.</summary>
    private static MutableAppearance BlankLook() {
        var blank = MutableAppearance.Get();
        blank.Plane = 0;
        return blank;
    }

    private SaveValue WriteAppearance(SaveNode holder, string holderPath, MutableAppearance look) {
        if (WrittenBefore(look, holderPath) is { } reference)
            return reference;

        var vars = new List<(string, SaveValue)>();
        var saved = new SaveAppearance(vars);
        _written![look] = (holderPath, saved);

        // The appearance of an image has no desc, but one made from an icon or text has an empty desc
        MutableAppearance start;
        if (look.Desc == null && AtomManager.TryCreateAppearanceFrom(new DreamValue(ObjectTree.Image), out var imageLook)) {
            start = imageLook;
            vars.Add(("appearance", new SaveType(ObjectTree.Image.Path)));
        } else {
            start = BlankLook();
        }

        foreach (string name in LookVars) {
            if (SameLookVar(look, start, name))
                continue;

            using var value = GetLookVar(look, name);
            vars.Add((name, WriteValue(holder, holderPath, value, false)));
        }

        start.Dispose();
        return saved;
    }

    private DreamValue GetLookVar(MutableAppearance look, string name) {
        if (name == "vis_flags")
            return new DreamValue((int)look.VisFlags);
        AtomManager.TryGetBareAppearanceVar(look, name, out var value);
        return value;
    }

    private bool SameLookVar(MutableAppearance look, MutableAppearance other, string name) {
        switch (name) {
            case "overlays":
                return look.Overlays.SequenceEqual(other.Overlays);
            case "underlays":
                return look.Underlays.SequenceEqual(other.Underlays);
            case "filters":
                return look.Filters.SequenceEqual(other.Filters);
            case "transform":
                return look.Transform.AsSpan().SequenceEqual(other.Transform);
            case "color":
                return look.Color == other.Color && look.ColorMatrix.Equals(other.ColorMatrix);
            default: {
                using var value = GetLookVar(look, name);
                using var otherValue = GetLookVar(other, name);
                return value.Equals(otherValue);
            }
        }
    }

    private MutableAppearance ReadAppearance(string holderPath, SaveAppearance saved) {
        MutableAppearance? look = null;
        if (saved.Vars.Find(v => v.Name == "appearance").Value is SaveType type && ObjectTree.TryGetTreeEntry(type.Path, out var treeEntry))
            AtomManager.TryCreateAppearanceFrom(new DreamValue(treeEntry), out look);
        else if (saved.OldForm)
            look = MutableAppearance.Get(); // On FLOAT_PLANE, like an image
        look ??= BlankLook();

        foreach (var (name, savedValue) in saved.Vars) {
            if (!LookVars.Contains(name)) // Like visibility, which BYOND only uses internally
                continue;

            using var value = ReadValue(holderPath, savedValue);
            SetLookVar(look, name, value);
        }

        return look;
    }

    private void SetLookVar(MutableAppearance look, string name, DreamValue value) {
        switch (name) {
            case "dir":
                value.TryGetValueAsInteger(out var dir);
                look.Direction = (AtomDirection)Math.Clamp(dir, 0, 0xFF);
                break;
            case "overlays":
                SetOverlays(look.Overlays, value);
                break;
            case "underlays":
                SetOverlays(look.Underlays, value);
                break;
            case "filters":
                look.Filters.Clear();
                if (!value.TryGetValueAsDreamList(out var filters))
                    break;
                foreach (var item in filters.EnumerateValues()) {
                    if (item.TryGetValueAsDreamList(out var filterVars) && DreamObjectFilter.TryCreateFilter(ObjectTree, filterVars) is { } filter) {
                        look.Filters.Add(filter.Filter);
                        filter.DecRef();
                    }
                }

                break;
            case "override":
                look.Override = value.IsTruthy();
                break;
            case "density":
                look.UndrawnVars = (look.UndrawnVars ?? UndrawnVars.Default) with { Density = value.IsTruthy() };
                break;
            case "luminosity":
                look.UndrawnVars = (look.UndrawnVars ?? UndrawnVars.Default) with { Luminosity = AtomManager.ClampedWhole(value, -127, 127) };
                break;
            case "infra_luminosity":
                look.UndrawnVars = (look.UndrawnVars ?? UndrawnVars.Default) with { InfraLuminosity = AtomManager.ClampedWhole(value, -127, 127) };
                break;
            case "gender" or "suffix" or "text" or "screen_loc": {
                value.TryGetValueAsString(out var text);
                var undrawn = look.UndrawnVars ?? UndrawnVars.Default;
                look.UndrawnVars = name switch {
                    "gender" => undrawn with { Gender = text },
                    "suffix" => undrawn with { Suffix = text },
                    "text" => undrawn with { Text = text },
                    _ => undrawn with { ScreenLoc = text }
                };
                break;
            }
            default:
                AtomManager.SetAppearanceVar(look, name, value);
                break;
        }
    }

    private void SetOverlays(List<ImmutableAppearance> overlays, DreamValue value) {
        overlays.Clear();
        if (AppearanceSystem == null || !value.TryGetValueAsDreamList(out var list))
            return;

        foreach (var item in list.EnumerateValues()) {
            var overlay = DreamOverlaysList.CreateOverlayAppearance(AtomManager, item, null);
            if (overlay == null)
                continue;
            overlays.Add(AppearanceSystem.AddAppearance(overlay));
            overlay.Dispose();
        }
    }

    /// <summary>A filter is stored as a list of the vars it was created with</summary>
    private SaveList WriteFilter(SaveNode holder, string holderPath, DreamFilter filter) {
        var items = new List<(SaveValue, SaveValue?)>();
        foreach (string name in DreamFilterHelpers.GivenVars(filter)) {
            using var value = DreamFilterHelpers.GetVar(filter, name, ObjectTree);
            items.Add((new SaveText(name), WriteValue(holder, holderPath, value, false)));
        }

        return new SaveList(items);
    }
}
