using System.Runtime.CompilerServices;
using Robust.Shared.Map;

namespace OpenDreamClient.Rendering;

// PERF-16 item 1, measure only (probe "keepcount on|get|off"): how many entities in view could keep their sprites
// from the last frame. Kept: seen last frame with the same looks in its whole tree (icons, under/overlays,
// vis_contents members), nothing in the tree that changes by itself (an animate(), a movement state, an icon state
// of more than one frame, a flick, particles), no glide, no client images. A place change alone keeps it.
internal sealed partial class DreamViewOverlay {
    public static readonly string[] KeepReasons = {
        "kept", "kept_moved", "new", "changed", "animate", "movement_state", "animated_state", "flick", "particles",
        "glide", "client_images"
    };

    /// <summary>Entities and their sprites (with keep-together members) by reason, since "keepcount on"</summary>
    public static readonly long[] KeepEntities = new long[11], KeepSprites = new long[11];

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
        var why = 0;
        Sig(sprite.Icon, ref hash, ref why, 0);
        var sig = hash.ToHashCode();
        _keepNow[uid] = (sig, place);

        if (why == 0) {
            if (flick)
                why = 7;
            else if (particles)
                why = 8;
            else if (_atomGlideSystem.TryGetLogicalPosition(uid, transform, out var logical) &&
                     logical != transform.LocalPosition)
                why = 9;
            else if (_imagesSystem.TryGetClientImages(uid, null, out _))
                why = 10;
            else if (!_keepLast.TryGetValue(uid, out var last))
                why = 2;
            else if (last.Sig != sig)
                why = 3;
            else
                why = last.Place == place ? 0 : 1;
        }

        KeepEntities[why]++;
        KeepSprites[why] += sprites;
    }

    /// <summary>The looks of the tree into the hash; why: the first reason it changes by itself (4-6), else 0</summary>
    private void Sig(DreamIcon icon, ref HashCode hash, ref int why, int depth) {
        var (look, animating, moving, animatedState) = icon.KeepInfo();
        if (why == 0)
            why = animating ? 4 : moving ? 5 : animatedState ? 6 : 0;

        hash.Add(look == null ? 0 : RuntimeHelpers.GetHashCode(look));
        hash.Add(icon.DMI == null ? 0 : RuntimeHelpers.GetHashCode(icon.DMI));
        hash.Add(icon.IconState);
        hash.Add((int)icon.Direction);
        hash.Add(icon.Underlays.Count);
        hash.Add(icon.Overlays.Count);
        foreach (var underlay in icon.Underlays)
            Sig(underlay, ref hash, ref why, depth);
        foreach (var overlay in icon.Overlays)
            Sig(overlay, ref hash, ref why, depth);

        if (look == null || depth > 2)
            return;

        foreach (var net in look.VisContents) {
            if (_entityManager.TryGetEntity(net, out var member) && _spriteQuery.TryGetComponent(member, out var ms))
                Sig(ms.Icon, ref hash, ref why, depth + 1);
            else
                hash.Add(net.GetHashCode());
        }
    }
}
