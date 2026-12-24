using OpenDreamShared.Dream;

namespace OpenDreamClient.Rendering;

// While nothing about the screen objects changed, their sprites only have to follow the view. The ones that change by
// themselves are still looked at every frame.
internal sealed partial class DreamViewOverlay {
    private record struct ScreenEntry(EntityUid Uid, DMISpriteComponent Sprite, Vector2 OnScreen, Vector2i Repeat, Vector2i IconSize, bool Busy);

    private readonly record struct ScreenKey(int Version, int ViewWidth, int ViewHeight, ScreenLocationBounds Bounds, int IconSize,
        sbyte SeeVis, int Epoch, ColorMatrix ClientColor, MapFormat Format, bool ScreenCache, bool Turned);

    private readonly List<ScreenEntry> _screenEntries = new();
    private readonly HashSet<EntityUid> _screenUids = new();
    private ScreenKey _screenKey;
    private bool _screenKept, _screenChanged;

    /// <summary>Frames that kept the screen objects, and the ones checked and different in check mode (test probe)</summary>
    public static long ScreenFramesKept, ScreenChecked, ScreenDiffer;
    public static string? ScreenLastDiffer;

    private ScreenKey ScreenKeyNow(sbyte seeVis) => new(_screenOverlaySystem.Version, _interfaceManager.View.Width,
        _interfaceManager.View.Height, _interfaceManager.DefaultMapBounds, IconSize, seeVis, _keptEpoch, _interfaceManager.ClientColor,
        _interfaceManager.MapFormat, _screenCacheOn, _cameraTurned || !_viewIsWorld);

    private void NoteScreenChange(EntityUid uid) {
        if (_screenKept && _screenUids.Contains(uid))
            _screenChanged = true;
    }

    /// <summary>Adds the screen objects as they were in the last frame, if nothing about them changed</summary>
    private bool TryKeptScreenObjects(sbyte seeVis, Vector2 viewOffset) {
        if (!_changesOn || !_screenKept || _screenChanged || SpriteCacheVerify || ScreenKeyNow(seeVis) != _screenKey)
            return false;

        foreach (var entry in _screenEntries) {
            if (entry.Busy && (!_spriteSystem.IsVisible(entry.Sprite, null, seeVis, null) || ScreenIconSize(entry.Sprite) != entry.IconSize))
                return false;
        }

        var bounds = _interfaceManager.DefaultMapBounds;
        viewOffset -= new Vector2(bounds.Left, bounds.Bottom);
        _screenOrigin = viewOffset;
        for (var i = 0; i < _screenEntries.Count; i++) {
            var entry = _screenEntries[i];
            var first = _spriteContainer.Count;
            var position = entry.OnScreen + viewOffset;
            if (entry.Busy || !_keptScreen.TryGetValue(entry.Uid, out var kept)) {
                var pure = entry.Sprite.Icon.TreeReadIsPure();
                var made = !AddScreenObject(entry.Uid, entry.Sprite, position, entry.OnScreen, seeVis, true);
                _screenEntries[i] = entry with { Busy = made || !pure || ScreenObjectIsBusy(entry.Sprite.Icon) };
            } else {
                kept.LastUsed = _spriteCacheFrame;
                AddKept(kept, position - kept.DrawPos, position - kept.DrawPos);
            }

            RepeatSprites(first, entry.Repeat);
        }

        ScreenFramesKept++;
        return true;
    }

    /// <returns>Whether the sprites came from the kept ones</returns>
    private bool AddScreenObject(EntityUid uid, DMISpriteComponent sprite, Vector2 position, Vector2 onScreen, sbyte seeVis, bool mainMap) {
        var firstSprite = _spriteContainer.Count;
        var cacheable = false;
        if (mainMap && TryKeptScreen(uid, sprite, position, onScreen, seeVis, out cacheable)) {
            if (SpriteCacheVerify)
                VerifyKeptScreen(uid, sprite, firstSprite, position, seeVis);
            return true;
        }

        var firstSort = _sortIndex;
        var visTurfsAt = VisTurfsDrawn;
        var tValue = 0;
        ProcessIconComponents(sprite.Icon, position, uid, true, ref tValue, _spriteContainer, seeVis);
        if (mainMap && cacheable)
            StoreKeptScreen(uid, firstSprite, firstSort, position, onScreen, seeVis, visTurfsAt);
        return false;
    }

    // Overlays and underlays tile alongside their parent
    private void RepeatSprites(int firstSprite, Vector2i repeat) {
        if (repeat.X <= 1 && repeat.Y <= 1)
            return;
        for (var i = firstSprite; i < _spriteContainer.Count; i++) {
            _spriteContainer[i].RepeatX = repeat.X;
            _spriteContainer[i].RepeatY = repeat.Y;
        }
    }

    private void StartKeptScreen() {
        _screenEntries.Clear();
        _screenUids.Clear();
        _screenKept = false;
    }

    private static bool ScreenObjectIsBusy(DreamIcon icon) =>
        icon.Appearance == null || !icon.TreeReadIsPure() || ShowsVisContents(icon);

    private Vector2i ScreenIconSize(DMISpriteComponent sprite) => sprite.Icon.DMI?.IconSize ?? new Vector2i(IconSize, IconSize);

    private void KeepScreenEntry(EntityUid uid, DMISpriteComponent sprite, Vector2 onScreen, Vector2i repeat, Vector2i iconSize) {
        _screenEntries.Add(new ScreenEntry(uid, sprite, onScreen, repeat, iconSize, true));
    }

    /// <param name="settled">Nothing is on its way, held or turned with the map</param>
    private void EndKeptScreen(sbyte seeVis, bool settled) {
        _screenKept = _changesOn && settled;
        _screenChanged = false;
        _screenKey = ScreenKeyNow(seeVis);
    }

    /// <summary>Compares the kept screen objects, from index first, to ones made again</summary>
    private void CheckKeptScreen(int first, sbyte seeVis, Vector2 viewOffset) {
        ScreenChecked++;
        var kept = _spriteContainer.GetRange(first, _spriteContainer.Count - first);
        _spriteContainer.RemoveRange(first, kept.Count);
        // The next frame starts from the ones made here, which has to go well too
        _screenKept = false;
        CollectScreenObjects(seeVis, viewOffset, null);
        string? why = null;
        var made = _spriteContainer.Count - first;
        if (made != kept.Count)
            why = $"count {kept.Count}, made {made}";
        for (var i = 0; why == null && i < made; i++) {
            var b = _spriteContainer[first + i];
            why = Differs(kept[i], b, kept[0].SortIndex, _spriteContainer[first].SortIndex);
            if (why != null)
                why = $"{i} of {made}: {why}: {SortWhat(kept[i])}, made {SortWhat(b)}";
        }

        // Draw the kept ones, so a difference can be seen as well
        _spriteContainer.RemoveRange(first, made);
        _spriteContainer.AddRange(kept);
        if (why == null)
            return;
        ScreenDiffer++;
        ScreenLastDiffer = why;
        NoteListDiffer("screen: " + why);
    }
}
