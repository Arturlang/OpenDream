namespace OpenDreamClient.Rendering;

// Decides if a frame can show the last image again without comparing every sprite. The sprites in the kept list only
// change with the list, with a change we were told about, or with the frames of their icon.
internal sealed partial class DreamViewOverlay {
    internal readonly record struct ListMark(DreamIcon? Icon, object? Dmi, int Frame, bool Moving);

    private KeyBuffer _looseKeys = new(), _looseKeysLast = new();
    private readonly List<int> _looseAt = new(), _looseAtLast = new();
    /// <summary>The sprites in the list whose icon has more than one frame</summary>
    private readonly List<RendererMetaData> _listClocks = new();
    /// <summary>Sprites put in the list since the last check</summary>
    private readonly List<RendererMetaData> _listNew = new();
    private int _listVersion, _holdListVersion;
    /// <summary>Something in view may have changed in a way that the kept list doesn't show, like a loaded icon file</summary>
    private bool _changeNoted;
    private bool _holdReady;

    /// <summary>Frames decided this way (test probe)</summary>
    public static long ChangeHoldChecks, ChangeHolds;

    private bool ChangeHoldOn => _changesOn && !HoldMissWanted && !PlaneReuseWanted;

    /// <summary>Planes with sprites that changed since the last frame. Not filled if _allPlanesChanged is set</summary>
    private readonly HashSet<int> _planesChanged = new();
    /// <summary>Planes with particles or a flick on them</summary>
    private HashSet<int> _planesMoving = new(), _planesMovingLast = new();
    private bool _allPlanesChanged = true;

    /// <summary>The plane a sprite is drawn on, or int.MinValue if it's only drawn into a render target</summary>
    private static int DrawPlaneOf(RendererMetaData sprite) =>
        sprite.IsPlaneMaster || string.IsNullOrEmpty(sprite.RenderTarget) ? sprite.Plane : int.MinValue;

    /// <summary>Whether every sprite would be drawn like in the last frame</summary>
    private bool SameAsLastFrame() {
        ChangeHoldChecks++;
        _allPlanesChanged = !_holdReady;
        _planesChanged.Clear();
        (_planesMovingLast, _planesMoving) = (_planesMoving, _planesMovingLast);
        _planesMoving.Clear();
        var same = _holdReady && _holdListVersion == _listVersion;
        (_looseKeysLast, _looseKeys) = (_looseKeys, _looseKeysLast);
        _looseAtLast.Clear();
        _looseAtLast.AddRange(_looseAt);
        _looseAt.Clear();
        var all = _frameKeys;
        _frameKeys = _looseKeys;
        _frameKeys.Count = 0;
        int runPlane = 0, runStart = -1;
        for (var i = 0; i < _spriteContainer.Count; i++) {
            var sprite = _spriteContainer[i];
            // Sprites with a render target come first, the rest are sorted by plane
            var hasTarget = !string.IsNullOrEmpty(sprite.RenderTarget);
            if (!hasTarget && (runStart < 0 || sprite.Plane != runPlane)) {
                runPlane = sprite.Plane;
                runStart = i;
            }

            if (sprite.InList)
                continue;
            _looseAt.Add(i);
            var first = _frameKeys.Count;
            var still = AddKey(sprite, false);
            if (sprite.KeepTogetherGroup != null) {
                foreach (var member in sprite.KeepTogetherGroup)
                    still &= AddKey(member, true);
            }

            var plane = DrawPlaneOf(sprite);
            for (var k = first; k < _frameKeys.Count; k++) {
                _frameKeys.Items[k].DrawPlane = plane;
                _frameKeys.Items[k].At = hasTarget ? 0 : i - runStart;
            }

            same &= still;
            if (!still)
                _planesMoving.Add(plane);
        }

        _frameKeys = all;
        var looseSame = _looseAt.Count == _looseAtLast.Count && SameKeys(_looseKeys, _looseKeysLast);
        for (var i = 0; looseSame && i < _looseAt.Count; i++)
            looseSame = _looseAt[i] == _looseAtLast[i];
        // The keys don't have the flick, so its end has to be drawn too
        same &= looseSame && _planesMovingLast.Count == 0;
        if (_planeHoldOn && !_allPlanesChanged) {
            if (!looseSame)
                FindChangedLoose();
            _planesChanged.UnionWith(_planesMoving);
            _planesChanged.UnionWith(_planesMovingLast);
        }

        if (!_holdReady || _changeNoted) {
            same &= MarkList();
        } else {
            if (_holdListVersion != _listVersion)
                _listClocks.RemoveAll(static sprite => sprite.Gone);
            foreach (var sprite in _listClocks) {
                if (Mark(sprite))
                    continue;
                same = false;
                _planesChanged.Add(sprite.Plane);
            }

            foreach (var sprite in _listNew) {
                if (sprite.Gone)
                    continue;
                Mark(sprite);
                if (sprite.MainIcon is { StateFrames: > 1 })
                    _listClocks.Add(sprite);
            }
        }

        _listNew.Clear();
        _planesChanged.UnionWith(_planesPatched);
        _planesPatched.Clear();

        _holdReady = true;
        _holdListVersion = _listVersion;
        return same;
    }

    /// <summary>Planes with sprites added to or removed from the kept list since the last check</summary>
    private readonly HashSet<int> _planesPatched = new();

    /// <summary>Finds the planes whose sprites outside the kept list changed</summary>
    private void FindChangedLoose() {
        IndexPlaneKeys(_looseKeys, _looseKeysLast);
        foreach (var (plane, (now, last)) in _planeKeyRuns) {
            var same = now.Count == last.Count;
            for (var i = 0; same && i < now.Count; i++) {
                ref var a = ref _looseKeys.Items[now[i]];
                ref var b = ref _looseKeysLast.Items[last[i]];
                same = a.At == b.At && a.Same(in b);
            }

            if (!same)
                _planesChanged.Add(plane);
        }

        _planeKeyIndex = false; // These runs don't cover the whole frame
    }

    private static ListMark MarkOf(RendererMetaData sprite) => sprite.MainIcon is { } icon
        ? new ListMark(icon, icon.DMI, icon.AnimationFrame, icon.ShowsMovementState)
        : default;

    /// <returns>Whether the sprite looks like it did the last time</returns>
    private static bool Mark(RendererMetaData sprite) {
        var mark = MarkOf(sprite);
        if (mark == sprite.HoldMark)
            return true;
        sprite.HoldMark = mark;
        return false;
    }

    /// <returns>Whether the whole list looks like it did the last time</returns>
    private bool MarkList() {
        var same = true;
        _listClocks.Clear();
        foreach (var sprite in _listAll) {
            if (!Mark(sprite)) {
                same = false;
                _planesChanged.Add(sprite.Plane);
            }

            if (sprite.MainIcon is { StateFrames: > 1 })
                _listClocks.Add(sprite);
        }

        return same;
    }
}
