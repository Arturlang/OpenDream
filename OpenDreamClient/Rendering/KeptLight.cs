namespace OpenDreamClient.Rendering;

/// <summary>A static light of the Cast shadows look, in the view's tiles</summary>
public readonly record struct StaticLight(Vector2 Center, Vector2 Origin, float Range, float Height, float Cone, float DirAngle,
    Color Color, bool Negative, bool WallFade) {
    /// <summary>Must match falloffRing in engine_light14_body.swsl</summary>
    public const float Ring = 0.6f;
}

/// <summary>
/// Tracks which cells of the kept static light picture need drawing. A cell is a tile in size, and the picture wraps
/// around at its edges, so nothing moves in it when the view does.
/// </summary>
public sealed class KeptLightCells {
    /// <summary>The picture's size in cells</summary>
    public Vector2i Size { get; private set; }

    /// <summary>The cells the picture holds, right and top exclusive</summary>
    public Box2i Area { get; private set; }

    private bool[] _good = Array.Empty<bool>();

    public void Reset(Vector2i size) {
        Size = size;
        _good = new bool[size.X * size.Y];
        Area = default;
    }

    public static int Wrap(int v, int size) {
        var m = v % size;
        return m < 0 ? m + size : m;
    }

    private int Index(int x, int y) => Wrap(y, Size.Y) * Size.X + Wrap(x, Size.X);

    /// <summary>Moves the held area with the view. Cells that weren't in the old one have to be drawn.</summary>
    public void Move(Box2i area) {
        if (area == Area)
            return;
        for (var y = area.Bottom; y < area.Top; y++) {
            for (var x = area.Left; x < area.Right; x++) {
                if (x < Area.Left || x >= Area.Right || y < Area.Bottom || y >= Area.Top)
                    _good[Index(x, y)] = false;
            }
        }

        Area = area;
    }

    public void DropAll() => Array.Clear(_good);

    /// <summary>Redraw every cell the box touches</summary>
    public void Drop(Box2 box) {
        var left = Math.Max(Area.Left, (int)MathF.Floor(box.Left));
        var bottom = Math.Max(Area.Bottom, (int)MathF.Floor(box.Bottom));
        var right = Math.Min(Area.Right, (int)MathF.Floor(box.Right) + 1);
        var top = Math.Min(Area.Top, (int)MathF.Floor(box.Top) + 1);
        for (var y = bottom; y < top; y++) {
            for (var x = left; x < right; x++)
                _good[Index(x, y)] = false;
        }
    }

    /// <summary>Collects the cells to draw as boxes that don't overlap, and marks them drawn</summary>
    public void TakeBad(List<Box2i> into) {
        into.Clear();
        for (var y = Area.Bottom; y < Area.Top; y++) {
            for (var x = Area.Left; x < Area.Right; x++) {
                if (_good[Index(x, y)])
                    continue;
                var right = x + 1;
                while (right < Area.Right && !_good[Index(right, y)])
                    right++;
                var top = y + 1;
                while (top < Area.Top && RowBad(x, right, top))
                    top++;
                for (var yy = y; yy < top; yy++) {
                    for (var xx = x; xx < right; xx++)
                        _good[Index(xx, yy)] = true;
                }

                into.Add(new Box2i(x, y, right, top));
                x = right - 1;
            }
        }
    }

    private bool RowBad(int left, int right, int y) {
        for (var x = left; x < right; x++) {
            if (_good[Index(x, y)])
                return false;
        }

        return true;
    }

    /// <summary>Splits a box where the picture wraps. At is the piece's first cell in the picture.</summary>
    public void Split(Box2i box, List<(Box2i Cells, Vector2i At)> into) {
        for (var y = box.Bottom; y < box.Top;) {
            var atY = Wrap(y, Size.Y);
            var top = Math.Min(box.Top, y + Size.Y - atY);
            for (var x = box.Left; x < box.Right;) {
                var atX = Wrap(x, Size.X);
                var right = Math.Min(box.Right, x + Size.X - atX);
                into.Add((new Box2i(x, y, right, top), new Vector2i(atX, atY)));
                x = right;
            }

            y = top;
        }
    }
}

/// <summary>
/// Decides which static lights go in the kept picture. One that keeps changing, such as a flickering or moving light,
/// is drawn every frame instead until it settles.
/// </summary>
public sealed class KeptLightSources {
    /// <summary>How long a light has to stay the same to be kept again, in seconds</summary>
    public const double SettleTime = 0.5;

    private sealed class Entry {
        public StaticLight Light;
        public bool Kept;
        public double ChangedAt;
        public int Seen;
    }

    private readonly Dictionary<EntityUid, Entry> _entries = new();
    private readonly List<EntityUid> _gone = new();
    private int _round;

    /// <summary>Indices of the lights in and out of the kept picture, from the last update</summary>
    public readonly List<int> Kept = new(), Live = new();

    /// <summary>Test probe: miss changes to kept lights</summary>
    public static bool Break;

    public static Box2 BoxOf(in StaticLight light) =>
        Box2.CenteredAround(light.Center, new Vector2(2 * (light.Range + StaticLight.Ring)));

    /// <summary>Compares the lights to the ones already in the picture, and drops the cells of any that changed</summary>
    public void Update(List<StaticLight> lights, List<(EntityUid Uid, bool Animated)> infos, double now,
        KeptLightCells cells) {
        _round++;
        Kept.Clear();
        Live.Clear();
        for (var i = 0; i < lights.Count; i++) {
            var light = lights[i];
            var (uid, animated) = infos[i];
            if (!_entries.TryGetValue(uid, out var entry)) {
                entry = new Entry { Light = light, Kept = !animated, ChangedAt = double.NegativeInfinity };
                _entries.Add(uid, entry);
                if (entry.Kept)
                    Drop(cells, light);
            } else {
                var changed = entry.Light != light;
                var keep = !animated && (entry.Kept ? !changed || now - entry.ChangedAt >= SettleTime
                    : !changed && now - entry.ChangedAt >= SettleTime);
                if (entry.Kept && (changed || !keep))
                    Drop(cells, entry.Light);
                if (keep && (changed || !entry.Kept))
                    Drop(cells, light);
                if (changed)
                    entry.ChangedAt = now;
                entry.Light = light;
                entry.Kept = keep;
            }

            entry.Seen = _round;
            (entry.Kept ? Kept : Live).Add(i);
        }

        if (_entries.Count == lights.Count)
            return;
        _gone.Clear();
        foreach (var (uid, entry) in _entries) {
            if (entry.Seen == _round)
                continue;
            if (entry.Kept)
                Drop(cells, entry.Light);
            _gone.Add(uid);
        }

        foreach (var uid in _gone)
            _entries.Remove(uid);
    }

    private static void Drop(KeptLightCells cells, in StaticLight light) {
        if (!Break)
            cells.Drop(BoxOf(light));
    }
}

/// <summary>The walls the kept light picture was drawn with</summary>
public sealed class KeptLightWalls {
    /// <summary>A wall changes light this many tiles outside of the line between a light and a pixel (soft edges)</summary>
    private const float Reach = 3;

    private bool[] _walls = Array.Empty<bool>();
    private Box2i _box;
    private readonly List<Vector2i> _changed = new();

    /// <summary>Test probe: miss changed walls</summary>
    public static bool Break;

    /// <summary>
    /// Compares the walls to the last ones and drops the cells of every light a changed wall is in reach of
    /// </summary>
    /// <param name="walls">Wall or not, by row from the south-west of the box</param>
    /// <param name="box">The tiles, right and top exclusive. There are no walls outside of it.</param>
    public void Update(bool[] walls, Box2i box, List<StaticLight> lights, KeptLightCells cells) {
        _changed.Clear();
        for (var y = Math.Min(box.Bottom, _box.Bottom); y < Math.Max(box.Top, _box.Top); y++) {
            for (var x = Math.Min(box.Left, _box.Left); x < Math.Max(box.Right, _box.Right); x++) {
                if (At(walls, box, x, y) != At(_walls, _box, x, y))
                    _changed.Add(new Vector2i(x, y));
            }
        }

        var count = box.Width * box.Height;
        if (_walls.Length < count)
            _walls = new bool[count];
        Array.Copy(walls, _walls, count);
        _box = box;
        if (_changed.Count == 0 || Break)
            return;

        foreach (var light in lights) {
            var lightBox = KeptLightSources.BoxOf(light);
            var reach = lightBox.Enlarged(Reach);
            foreach (var tile in _changed) {
                if (!reach.Contains(tile))
                    continue;
                cells.Drop(lightBox);
                break;
            }
        }
    }

    private static bool At(bool[] walls, Box2i box, int x, int y) =>
        x >= box.Left && x < box.Right && y >= box.Bottom && y < box.Top &&
        walls[(y - box.Bottom) * box.Width + x - box.Left];
}
