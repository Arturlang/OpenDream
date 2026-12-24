using OpenDreamShared.Dream;

namespace OpenDreamClient.Rendering;

// Test probe "holdwhy": compares every sprite of a frame to the last frame, apart from the hold's own check, and counts
// what kept the frame from being held.
internal sealed partial class DreamViewOverlay {
    public static bool HoldWhyOn;
    public static int HoldWhyFrames, HoldWhyHeld;
    /// <summary>Frames with this kind of change, frames where it was the only kind, and frames by all their kinds</summary>
    public static readonly Dictionary<string, int> HoldWhyKinds = new(), HoldWhyAlone = new(), HoldWhySets = new();
    /// <summary>Frames in which this sprite changed, by kind and icon state</summary>
    public static readonly Dictionary<string, int> HoldWhyWhat = new();

    private static readonly HashSet<string> RedrawAskers = new();

    private readonly SortedSet<string> _whyKinds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _whyWhat = new();
    private readonly Dictionary<DreamIcon, Queue<int>> _whyOld = new();
    private KeyBuffer _whyKeys = new(), _whyKeysLast = new();
    private ViewKey? _whyView;
    private bool _whyListChanged, _whyNoted;
    private readonly HashSet<string> _whyListed = new();

    public static void ResetHoldWhy() {
        HoldWhyFrames = HoldWhyHeld = 0;
        HoldWhyKinds.Clear();
        HoldWhyAlone.Clear();
        HoldWhySets.Clear();
        HoldWhyWhat.Clear();
    }

    private void WhyBeforeHold() {
        _whyListChanged = _holdListVersion != _listVersion;
        _whyNoted = _changeNoted;
        _whyListed.Clear();
        foreach (var sprite in _listNew)
            _whyListed.Add($"put in the list: {sprite.MainIcon?.Appearance?.Name}|{sprite.MainIcon?.IconState}");
    }

    private void NoteHoldWhy(Box2 worldAABB) {
        _whyKinds.Clear();
        _whyWhat.Clear();
        var first = _whyView == null;
        var moved = NoteWhyView();
        (_whyKeysLast, _whyKeys) = (_whyKeys, _whyKeysLast);
        var all = _frameKeys;
        _frameKeys = _whyKeys;
        _frameKeys.Count = 0;
        foreach (var sprite in _spriteContainer) {
            AddKey(sprite, false);
            NoteWhyMoving(sprite);
            if (sprite.KeepTogetherGroup == null)
                continue;
            foreach (var member in sprite.KeepTogetherGroup) {
                AddKey(member, true);
                NoteWhyMoving(member);
            }
        }

        _frameKeys = all;
        if (first)
            return;

        CompareWhyKeys(moved, worldAABB);
        HoldWhyFrames++;
        if (_heldThisFrame) {
            HoldWhyHeld++;
            if (_whyKinds.Count > 0)
                Count(HoldWhySets, "HELD " + string.Join(", ", _whyKinds));
            return;
        }

        if (_whyKinds.Count == 0) {
            var why = _gameTiming.RealTime - _lastFullDraw >= MaxHold ? "nothing, 1 s over" : "nothing";
            _whyKinds.Add(why);
            _whyWhat.Add($"{why}: list {_whyListChanged} noted {_whyNoted} change hold {ChangeHoldOn}");
            _whyWhat.UnionWith(_whyListed);
        }

        foreach (var kind in _whyKinds)
            Count(HoldWhyKinds, kind);
        foreach (var what in _whyWhat)
            Count(HoldWhyWhat, what);
        Count(HoldWhySets, string.Join(", ", _whyKinds));
        if (_whyKinds.Count == 1)
            Count(HoldWhyAlone, _whyKinds.Min!);
    }

    private static void Count(Dictionary<string, int> counts, string key) => counts[key] = counts.GetValueOrDefault(key) + 1;

    /// <returns>Whether the view moved</returns>
    private bool NoteWhyView() {
        var last = _whyView;
        _whyView = _lastView;
        if (last is not { } a || _lastView is not { } b || a == b) {
            RedrawAskers.Clear();
            return false;
        }

        if (a.WorldAABB != b.WorldAABB)
            _whyKinds.Add("view moved");
        if (a.EyePoint != b.EyePoint)
            _whyKinds.Add("sight eye");
        if (a.SightArea != b.SightArea)
            _whyKinds.Add("sight area");
        if (a.Epoch != b.Epoch) {
            foreach (var asker in RedrawAskers)
                _whyKinds.Add("redraw: " + asker);
        }

        if (_whyKinds.Count == 0)
            _whyKinds.Add("view, other");
        RedrawAskers.Clear();
        return a.WorldAABB != b.WorldAABB;
    }

    private void NoteWhyMoving(RendererMetaData sprite) {
        if (sprite.Particles != null)
            NoteWhy("particles", sprite.MainIcon, null);
        if (sprite.Flick != null)
            NoteWhy("flick", sprite.MainIcon, sprite.Flick.IconState);
    }

    private void NoteWhy(string kind, DreamIcon? icon, string? state) {
        _whyKinds.Add(kind);
        _whyWhat.Add($"{kind}: {icon?.Appearance?.Name}|{state ?? icon?.IconState}");
    }

    private void CompareWhyKeys(bool viewMoved, Box2 view) {
        var (now, last) = (_whyKeys, _whyKeysLast);
        var misplaced = now.Count != last.Count;
        for (var i = 0; !misplaced && i < now.Count; i++)
            misplaced = !ReferenceEquals(now.Items[i].Icon, last.Items[i].Icon);
        if (!misplaced) {
            for (var i = 0; i < now.Count; i++)
                CompareWhyKey(last.Items[i], now.Items[i], viewMoved, view);
            return;
        }

        _whyOld.Clear();
        for (var i = 0; i < last.Count; i++) {
            if (last.Items[i].Icon is not { } icon)
                continue;
            if (!_whyOld.TryGetValue(icon, out var places)) {
                places = new Queue<int>();
                _whyOld.Add(icon, places);
            }

            places.Enqueue(i);
        }

        var any = false;
        for (var i = 0; i < now.Count; i++) {
            if (now.Items[i].Icon is not { } icon)
                continue;
            if (_whyOld.TryGetValue(icon, out var places) && places.TryDequeue(out var at)) {
                CompareWhyKey(last.Items[at], now.Items[i], viewMoved, view);
                continue;
            }

            any = true;
            NoteWhy("sprite came", icon, null);
        }

        foreach (var (icon, places) in _whyOld) {
            if (places.Count == 0)
                continue;
            any = true;
            NoteWhy("sprite went", icon, null);
        }

        if (!any)
            _whyKinds.Add("order");
    }

    private void CompareWhyKey(in SpriteKey a, in SpriteKey b, bool viewMoved, Box2 view) {
        if (a.Same(in b))
            return;

        var icon = b.Icon;
        var where = "";
        if (!b.IsScreen && !view.Enlarged(1).Contains(b.Position))
            where = ", off screen";
        var any = false;
        if (a.Frame != b.Frame) {
            any = true;
            NoteWhy("icon frame" + where, icon, null);
        }

        var animates = icon?.LookAnimates == true;
        var by = animates ? "animate() " : "set ";
        if (!ReferenceEquals(a.Appearance, b.Appearance) && a.Appearance != null && b.Appearance != null) {
            any = true;
            var (x, y) = (a.Appearance, b.Appearance);
            var before = _whyWhat.Count;
            if (x.PixelOffset != y.PixelOffset || x.PixelOffset2 != y.PixelOffset2)
                NoteWhy(by + "pixel offset" + where, icon, null);
            if (!x.Transform.AsSpan().SequenceEqual(y.Transform))
                NoteWhy(by + "transform" + where, icon, null);
            if (x.Alpha != y.Alpha)
                NoteWhy(by + "alpha" + where, icon, null);
            if (x.Color != y.Color || !x.ColorMatrix.Equals(in y.ColorMatrix))
                NoteWhy(by + "colour" + where, icon, null);
            if (!SpriteKey.SameFilters(x.Filters, y.Filters))
                NoteWhy(by + "filters" + where, icon, null);
            if (x.Maptext != y.Maptext)
                NoteWhy(by + "maptext" + where, icon, null);
            if (_whyWhat.Count == before && !_whyWhat.Contains($"{by}same values{where}: {y.Name}|{icon!.IconState}"))
                NoteWhy(by + "same values" + where, icon, null);
        }

        if (any)
            return;
        if (a.Position != b.Position && b.IsScreen && viewMoved)
            return;

        string kind;
        if (a.Position != b.Position)
            kind = "moved";
        else if (a.Transform != b.Transform)
            kind = "transform of its parent";
        else if (!a.Alpha.Equals(b.Alpha) || a.Color != b.Color || !a.Matrix.Equals(in b.Matrix))
            kind = "colour or alpha of its parent";
        else if (a.Sources != b.Sources)
            kind = "group drawn again";
        else if (!ReferenceEquals(a.TextureOverride, b.TextureOverride))
            kind = "texture";
        else
            kind = "other field";
        NoteWhy(kind + where, icon, null);
    }

    /// <summary>The icons in view with more than one frame: how many show each state, and the state's delays in ms</summary>
    public Dictionary<string, int> AnimatedStates() {
        var states = new Dictionary<string, int>();
        foreach (var sprite in _spriteContainer) {
            NoteAnimatedState(sprite, states);
            if (sprite.KeepTogetherGroup == null)
                continue;
            foreach (var member in sprite.KeepTogetherGroup)
                NoteAnimatedState(member, states);
        }

        return states;
    }

    private static void NoteAnimatedState(RendererMetaData sprite, Dictionary<string, int> states) {
        if (sprite.MainIcon is not { StateFrames: > 1 } icon)
            return;
        var delays = "";
        foreach (var delay in icon.StateDelays())
            delays += $"{delay.TotalMilliseconds:0} ";
        Count(states, $"{icon.Appearance?.Name}|{icon.IconState} {delays}");
    }
}
