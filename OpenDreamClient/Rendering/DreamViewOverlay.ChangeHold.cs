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

    private bool ChangeHoldOn => _changesOn && !HoldMissWanted && !PlaneReuseWanted &&
                                 !_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.PlaneHold) &&
                                 !_configManager.GetCVar(OpenDreamShared.OpenDreamCVars.PlaneHoldVerify);

    /// <summary>Whether every sprite would be drawn like in the last frame</summary>
    private bool SameAsLastFrame() {
        ChangeHoldChecks++;
        var same = _holdReady && _holdListVersion == _listVersion;
        (_looseKeysLast, _looseKeys) = (_looseKeys, _looseKeysLast);
        _looseAtLast.Clear();
        _looseAtLast.AddRange(_looseAt);
        _looseAt.Clear();
        var all = _frameKeys;
        _frameKeys = _looseKeys;
        _frameKeys.Count = 0;
        for (var i = 0; i < _spriteContainer.Count; i++) {
            var sprite = _spriteContainer[i];
            if (sprite.InList)
                continue;
            _looseAt.Add(i);
            same &= AddKey(sprite, false);
            if (sprite.KeepTogetherGroup == null)
                continue;
            foreach (var member in sprite.KeepTogetherGroup)
                same &= AddKey(member, true);
        }

        _frameKeys = all;
        same = same && _looseAt.Count == _looseAtLast.Count && SameKeys(_looseKeys, _looseKeysLast);
        for (var i = 0; same && i < _looseAt.Count; i++)
            same = _looseAt[i] == _looseAtLast[i];

        if (!_holdReady || _changeNoted) {
            same &= MarkList();
        } else {
            if (_holdListVersion != _listVersion)
                _listClocks.RemoveAll(static sprite => sprite.Gone);
            foreach (var sprite in _listClocks)
                same &= Mark(sprite);
            foreach (var sprite in _listNew) {
                if (sprite.Gone)
                    continue;
                Mark(sprite);
                if (sprite.MainIcon is { StateFrames: > 1 })
                    _listClocks.Add(sprite);
            }
        }

        _listNew.Clear();

        _holdReady = true;
        _holdListVersion = _listVersion;
        return same;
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
            same &= Mark(sprite);
            if (sprite.MainIcon is { StateFrames: > 1 })
                _listClocks.Add(sprite);
        }

        return same;
    }
}
