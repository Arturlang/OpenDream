using Robust.Shared.Map;

namespace OpenDreamClient.Rendering;

// PERF-16 item 1, measure only (probe "keepcount on|get|off"): how many entities in view could keep their sprite list
// from the last frame. The list's STRUCTURE (which sprites, their icon file, icon_state, plane, flags, render
// target/source, filters, maptext, invisibility, vis_contents) is compared; VALUES (pixel offsets, colour, alpha,
// transform, dir, layer, the animation frame, the place) may change: they would be worked out at draw time.
//   kept            same structure, nothing changes
//   kept_moved      same structure, the place changed (a glide or a step)
//   kept_values     same structure, values animate: animate() of value vars, an icon state of more than one frame
//   new / changed   not in view last frame / another structure
//   animate_struct  an animate() of icon, icon_state, invisibility, maptext or filters is running
//   movement_state  the movement state shows (the icon state changes at a glide's start and end)
//   flick, particles, client_images
internal sealed partial class DreamViewOverlay {
    public static readonly string[] KeepReasons = {
        "kept", "kept_moved", "kept_values", "new", "changed", "animate_struct", "movement_state", "flick", "particles",
        "client_images"
    };

    /// <summary>Entities and their sprites (with keep-together members) by reason, since "keepcount on"</summary>
    public static readonly long[] KeepEntities = new long[10], KeepSprites = new long[10];

    public static bool KeepCountOn;

    private Dictionary<EntityUid, (int Sig, Vector2 Place)> _keepLast = new(), _keepNow = new();

    public static void KeepReset() {
        Array.Clear(KeepEntities);
        Array.Clear(KeepSprites);
    }

    /// <summary>Call once a frame of the main map, before its entities are counted</summary>
    private void KeepFrameStart() {
        if (!KeepCountOn)
            return;

        (_keepLast, _keepNow) = (_keepNow, _keepLast);
        _keepNow.Clear();
    }

    private void KeepCount(EntityUid uid, DMISpriteComponent sprite, TransformComponent transform, int firstSprite,
        Vector2 place) {
        var sprites = 0;
        var flick = false;
        var particles = false;
        for (var i = firstSprite; i < _spriteContainer.Count; i++) {
            var item = _spriteContainer[i];
            sprites++;
            flick |= item.Flick != null;
            particles |= item.Particles != null;
            if (item.KeepTogetherGroup == null)
                continue;

            sprites += item.KeepTogetherGroup.Count;
            foreach (var member in item.KeepTogetherGroup) {
                flick |= member.Flick != null;
                particles |= member.Particles != null;
            }
        }

        var hash = new HashCode();
        var info = new TreeInfo();
        Sig(sprite.Icon, ref hash, ref info, 0);
        var sig = hash.ToHashCode();
        _keepNow[uid] = (sig, place);

        int why;
        if (flick)
            why = 7;
        else if (particles)
            why = 8;
        else if (info.StructureAnimates)
            why = 5;
        else if (info.Moving)
            why = 6;
        else if (_imagesSystem.TryGetClientImages(uid, null, out _))
            why = 9;
        else if (!_keepLast.TryGetValue(uid, out var last))
            why = 3;
        else if (last.Sig != sig)
            why = 4;
        else if (info.ValuesAnimate)
            why = 2;
        else
            why = last.Place == place ? 0 : 1;

        KeepEntities[why]++;
        KeepSprites[why] += sprites;
    }

    private struct TreeInfo {
        public bool StructureAnimates, Moving, ValuesAnimate;
    }

    /// <summary>The structure of the tree into the hash</summary>
    private void Sig(DreamIcon icon, ref HashCode hash, ref TreeInfo info, int depth) {
        var (look, animating, structure, moving, animatedState) = icon.KeepInfo();
        info.StructureAnimates |= structure;
        info.Moving |= moving;
        info.ValuesAnimate |= animating || animatedState;

        hash.Add(icon.DMI);
        hash.Add(icon.IconState);
        hash.Add(icon.Underlays.Count);
        hash.Add(icon.Overlays.Count);
        if (look != null) {
            hash.Add(look.Icon);
            hash.Add(look.IconState);
            hash.Add(look.Plane);
            hash.Add(look.Invisibility);
            hash.Add(look.AppearanceFlags);
            hash.Add(look.BlendMode);
            hash.Add(look.RenderTarget);
            hash.Add(look.RenderSource);
            hash.Add(look.MouseOpacity);
            hash.Add(look.Filters.Length);
            hash.Add(look.Overlays.Length);
            hash.Add(look.Underlays.Length);
            hash.Add(look.VisContents.Length);
        }

        foreach (var underlay in icon.Underlays)
            Sig(underlay, ref hash, ref info, depth);
        foreach (var overlay in icon.Overlays)
            Sig(overlay, ref hash, ref info, depth);

        if (look == null || depth > 2)
            return;

        foreach (var net in look.VisContents) {
            if (_entityManager.TryGetEntity(net, out var member) && _spriteQuery.TryGetComponent(member, out var ms))
                Sig(ms.Icon, ref hash, ref info, depth + 1);
            else
                hash.Add(net);
        }
    }
}
