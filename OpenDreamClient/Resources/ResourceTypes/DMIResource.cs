using System.IO;
using System.Linq;
using System.Threading.Tasks;
using OpenDreamShared;
using OpenDreamShared.Dream;
using OpenDreamShared.Resources;
using Robust.Shared.Configuration;
using Robust.Client.Graphics;
using Robust.Shared.Graphics;
using Robust.Shared.Asynchronous;
using Robust.Shared.Utility;
using Robust.Client.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace OpenDreamClient.Resources.ResourceTypes;

public sealed class DMIResource : DreamResource {
    public Texture Texture;
    public Vector2i IconSize;
    public DMIParser.ParsedDMIDescription Description;

    private readonly IClyde _clyde;
    private readonly ITaskManager _taskManager;
    private readonly int _mainThreadId;
    private Dictionary<string, State> _states;
    private Dictionary<string, State> _movementStates;

    public DMIResource(int id, byte[] data, IClyde clyde, ITaskManager taskManager, int mainThreadId)
        : this(id, data, clyde, taskManager, mainThreadId, null) {
    }

    /// <param name="decoded">The file parsed and its image decoded on a worker; null: done here</param>
    public DMIResource(int id, byte[] data, IClyde clyde, ITaskManager taskManager, int mainThreadId, Decoded? decoded)
        : base(id, data) {
        _clyde = clyde;
        _taskManager = taskManager;
        _mainThreadId = mainThreadId;
        var processedData = ProcessDMIData(decoded);
        Texture = processedData.Texture;
        IconSize = processedData.IconSize;
        Description = processedData.Description;
        _states = processedData.States;
        _movementStates = processedData.MovementStates;
    }

    public override void UpdateData(byte[] data) {
        base.UpdateData(data);
        ApplyDMIData(ProcessDMIData(null));
    }

    /// <param name="Opaque">Frames with no texel under full alpha, by state, dir and index (NoteFrames)</param>
    /// <param name="Hard">Frames with no texel between clear and opaque, the same way</param>
    /// <param name="Filled">Frames with something drawn nearly everywhere, the same way</param>
    /// <param name="Drawn">Bounds of the visible pixels in first frames that have transparent edges</param>
    public sealed record Decoded(DMIParser.ParsedDMIDescription Description, Image<Rgba32> Image,
        HashSet<(string State, AtomDirection Dir, int Index)> Opaque,
        HashSet<(string State, AtomDirection Dir, int Index)> Hard,
        HashSet<(string State, AtomDirection Dir, int Index)> Filled,
        Dictionary<(string State, AtomDirection Dir), uint> Drawn);

    /// <summary>Icon files parsed and decoded on the main thread, and on workers (test probe)</summary>
    public static long DecodesMain, DecodesWorker, DecodeMainTicks;

    /// <summary>Parses the file, decodes its image and finds its opaque frames: any thread</summary>
    public static Decoded Decode(byte[] data) {
        using Stream dmiStream = new MemoryStream(data);
        var description = DMIParser.ParseDMI(dmiStream);
        description.StillMovementOnlyStates();
        dmiStream.Seek(0, SeekOrigin.Begin);
        var image = Image.Load<Rgba32>(dmiStream);
        var (opaque, hard, filled) = FindAlphaFrames(image, description);
        return new Decoded(description, image, opaque, hard, filled, FindDrawnParts(image, description));
    }

    private static Dictionary<(string, AtomDirection), uint> FindDrawnParts(Image<Rgba32> image, DMIParser.ParsedDMIDescription description) {
        var found = new Dictionary<(string, AtomDirection), uint>();
        int w = description.Width, h = description.Height;
        if (w > byte.MaxValue || h > byte.MaxValue)
            return found;

        var pixels = image.GetPixelSpan();
        foreach (var state in description.States.Values) {
            foreach (var (dir, frames) in state.Directions) {
                if (frames.Length == 0 || frames[0].X + w > image.Width || frames[0].Y + h > image.Height)
                    continue;

                int left = w, right = 0, top = h, bottom = 0;
                for (var y = 0; y < h; y++) {
                    var row = pixels.Slice((frames[0].Y + y) * image.Width + frames[0].X, w);
                    var first = 0;
                    while (first < w && row[first].A == 0)
                        first++;
                    if (first == w)
                        continue;

                    var last = w;
                    while (row[last - 1].A == 0)
                        last--;
                    left = Math.Min(left, first);
                    right = Math.Max(right, last);
                    top = Math.Min(top, y);
                    bottom = y + 1;
                }

                if (right == 0)
                    found.Add((state.Name, dir), 0);
                else if (left > 0 || top > 0 || right < w || bottom < h)
                    found.Add((state.Name, dir), (uint)(left | h - bottom << 8 | right << 16 | h - top << 24));
            }
        }

        return found;
    }

    // A scan of all texels: on the decode worker, not in the frame of the load (PERF-44)
    private static (HashSet<(string, AtomDirection, int)>, HashSet<(string, AtomDirection, int)>, HashSet<(string, AtomDirection, int)>)
        FindAlphaFrames(Image<Rgba32> image, DMIParser.ParsedDMIDescription description) {
        var filled = new HashSet<(string, AtomDirection, int)>();
        var opaque = new HashSet<(string, AtomDirection, int)>();
        var hard = new HashSet<(string, AtomDirection, int)>();
        var pixels = image.GetPixelSpan();
        foreach (var parsedState in description.States.Values) {
            foreach (var (dir, parsedFrames) in parsedState.Directions) {
                for (var i = 0; i < parsedFrames.Length; i++) {
                    var (isOpaque, isHard) = FrameAlpha(pixels, image.Width, image.Height, parsedFrames[i].X,
                        parsedFrames[i].Y, description.Width, description.Height);
                    if (isOpaque)
                        opaque.Add((parsedState.Name, dir, i));
                    if (isHard)
                        hard.Add((parsedState.Name, dir, i));
                    // Only the first frame, it's enough to know a window or a door by
                    if (i == 0 && (isOpaque || FrameFilled(pixels, image.Width, image.Height, parsedFrames[i].X, parsedFrames[i].Y,
                            description.Width, description.Height)))
                        filled.Add((parsedState.Name, dir, i));
                }
            }
        }

        return (opaque, hard, filled);
    }

    private ProcessedDMIData ProcessDMIData(Decoded? decoded) {
        if (decoded == null) {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            decoded = Decode(Data);
            if (Environment.CurrentManagedThreadId == _mainThreadId) {
                DecodesMain++;
                DecodeMainTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
            }
        }

        return LoadTextureOnMainThread(decoded);
    }

    /// <summary>Stopwatch ticks of icon file texture uploads (main thread), for the test probe</summary>
    public static long UploadTicks, Uploads;

    private ProcessedDMIData FinalizeDMIData(Decoded decoded) {
        var image = decoded.Image;
        var description = decoded.Description;
        // Non-sRGB: the world pipeline does all math and blending on raw sRGB bytes,
        // matching BYOND's byte-space arithmetic (see docs/byond-parity-notes.md).
        // A sheet on a shared atlas page (PERF-14), or a texture of its own
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        Texture texture, source;
        var offset = Vector2i.Zero;
        if (IoCManager.Resolve<IConfigurationManager>().GetCVar(OpenDreamCVars.DmiAtlas) &&
            DmiAtlas.Place(_clyde, image) is { } placed) {
            source = placed.Page;
            offset = placed.TopLeft;
            texture = new AtlasTexture(source, UIBox2.FromDimensions(offset, new Vector2i(image.Width, image.Height)));
        } else {
            texture = source = _clyde.LoadTextureFromImage(image, name: $"DMI Resource #{Id}",
                loadParams: new TextureLoadParameters { Srgb = false });
        }

        UploadTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
        Uploads++;

        var iconSize = new Vector2i(description.Width, description.Height);
        var states = new Dictionary<string, State>();
        foreach (DMIParser.ParsedDMIState parsedState in description.States.Values) {
            State state = new State(source, offset, parsedState, description.Width, description.Height);

            states.Add(parsedState.Name, state);
        }

        var movementStates = new Dictionary<string, State>();
        foreach (var (name, parsedState) in description.MovementStates)
            movementStates.Add(name, new State(source, offset, parsedState, description.Width, description.Height));

        NoteFrames(decoded.Opaque, states, OpaqueFrames);
        NoteFrames(decoded.Hard, states, HardFrames);
        NoteFrames(decoded.Filled, states, FilledFrames);
        foreach (var ((name, dir), part) in decoded.Drawn) {
            if (states.TryGetValue(name, out var state) && state.Frames.TryGetValue(dir, out var frames))
                DrawnParts[frames[0]] = part;
        }

        return new ProcessedDMIData(texture, iconSize, description, states, movementStates);
    }

    /// <summary>
    /// Frames with no texel under full alpha. The map leaves out a sprite that such frames hide (cover cull). Kept by
    /// reference: each frame object belongs to one load of one file.
    /// </summary>
    public static readonly HashSet<AtlasTexture> OpaqueFrames = new();

    /// <summary>Frames whose texels are all clear or all opaque, none in between (turf chunk images, DEV-51)</summary>
    public static readonly HashSet<AtlasTexture> HardFrames = new();

    /// <summary>First frames with something drawn on at least 4/5 of them, like a window or a closed door</summary>
    public static readonly HashSet<AtlasTexture> FilledFrames = new();

    /// <summary>Left, bottom, right and top of the visible pixels, for first frames with transparent edges</summary>
    private static readonly Dictionary<AtlasTexture, uint> DrawnParts = new();

    /// <summary>Bounds of the visible pixels in a state's first frame, from its bottom left</summary>
    public static Box2 DrawnPart(AtlasTexture frame) => DrawnParts.TryGetValue(frame, out var part)
        ? new Box2(part & 255, part >> 8 & 255, part >> 16 & 255, part >> 24)
        : new Box2(0, 0, frame.Width, frame.Height);

    private static void NoteFrames(HashSet<(string State, AtomDirection Dir, int Index)> found,
        Dictionary<string, State> states, HashSet<AtlasTexture> into) {
        foreach (var (name, dir, index) in found) {
            if (states.TryGetValue(name, out var state) && state.Frames.TryGetValue(dir, out var frames) &&
                index < frames.Length)
                into.Add(frames[index]);
        }
    }

    // Opaque: no texel under full alpha. Hard: each texel clear or opaque.
    private static (bool Opaque, bool Hard) FrameAlpha(Span<Rgba32> pixels, int width, int height, int x0, int y0, int w,
        int h) {
        if (x0 < 0 || y0 < 0 || x0 + w > width || y0 + h > height)
            return (false, false);

        var opaque = true;
        for (var y = y0; y < y0 + h; y++) {
            var row = y * width;
            for (var x = x0; x < x0 + w; x++) {
                var a = pixels[row + x].A;
                if (a == 255)
                    continue;
                opaque = false;
                if (a != 0)
                    return (false, false);
            }
        }

        return (opaque, true);
    }

    private static bool FrameFilled(Span<Rgba32> pixels, int width, int height, int x0, int y0, int w, int h) {
        if (x0 < 0 || y0 < 0 || x0 + w > width || y0 + h > height)
            return false;

        var clearLeft = w * h / 5;
        for (var y = y0; y < y0 + h; y++) {
            foreach (var pixel in pixels.Slice(y * width + x0, w)) {
                if (pixel.A == 0 && --clearLeft < 0)
                    return false;
            }
        }

        return true;
    }

    private ProcessedDMIData LoadTextureOnMainThread(Decoded decoded) {
        if (Environment.CurrentManagedThreadId == _mainThreadId) {
            return FinalizeDMIData(decoded);
        }

        TaskCompletionSource<ProcessedDMIData> finished = new();

        _taskManager.RunOnMainThread(() => {
            try {
                finished.SetResult(FinalizeDMIData(decoded));
            } catch (Exception e) {
                finished.SetException(e);
            }
        });

        return finished.Task.GetAwaiter().GetResult();
    }

    private void ApplyDMIData(ProcessedDMIData data) {
        Texture = data.Texture;
        IconSize = data.IconSize;
        Description = data.Description;
        _states = data.States;
        _movementStates = data.MovementStates;
    }

    private sealed record ProcessedDMIData(Texture Texture, Vector2i IconSize, DMIParser.ParsedDMIDescription Description, Dictionary<string, State> States, Dictionary<string, State> MovementStates);

    /// <summary>The movement version of a state (drawn while the atom glides), or null</summary>
    public State? GetMovementState(string? stateName) =>
        stateName != null && _movementStates.TryGetValue(stateName, out var state) ? state : null;

    public State? GetState(string? stateName) {
        if (stateName == null || !_states.ContainsKey(stateName))
            return _states.TryGetValue(string.Empty, out var state) ? state : null; // Default state, if one exists

        return _states[stateName];
    }

    public ICursor? GetStateAsImage(IClyde clyde, string? stateName) => GetStateAsImage(clyde, stateName, out _);

    /// <summary>The state as a mouse pointer; hotspot: its tip in image pixels from the top left</summary>
    public ICursor? GetStateAsImage(IClyde clyde, string? stateName, out Vector2i hotspot) {
        hotspot = default;
        using var dmiStream = new MemoryStream(Data);
        var description = DMIParser.ParseDMI(dmiStream);

        dmiStream.Seek(0, SeekOrigin.Begin);

        Image<Rgba32> image = Image.Load<Rgba32>(dmiStream);
        var state = description.GetStateOrDefault(stateName);
        if (!(state?.Directions.TryGetValue(AtomDirection.South, out var frames) ?? false))
            return null;

        var stateImage = image.Clone(clone => {
            var frame = frames[0];

            clone.Crop(new Rectangle(frame.X, frame.Y, frame.X + description.Width, frame.Y + description.Height));
        });

        // BYOND: the DMI's hotspot (from the top left), else the middle of the icon
        hotspot = state.Hotspot ?? (stateImage.Width / 2, stateImage.Height / 2);
        var cursor = clyde.CreateCursor(stateImage, hotspot);
        return cursor;
    }

    public byte[]? GetStateAsPng(string? stateName, AtomDirection direction = AtomDirection.South, int frame = 0, bool movement = false) {
        using var dmiStream = new MemoryStream(Data);
        var description = DMIParser.ParseDMI(dmiStream);

        dmiStream.Seek(0, SeekOrigin.Begin);

        using var image = Image.Load<Rgba32>(dmiStream);
        var state = (movement ? description.GetMovementState(stateName) : null) ?? description.GetStateOrDefault(stateName);
        if (state == null)
            return null;

        var frames = state.GetFrames(direction);
        if (frames.Length == 0)
            return null;

        frame = Math.Clamp(frame, 0, frames.Length - 1);
        var dmiFrame = frames[frame];
        using var stateImage = image.Clone(clone => {
            clone.Crop(new Rectangle(dmiFrame.X, dmiFrame.Y, description.Width, description.Height));
        });

        using var output = new MemoryStream();
        stateImage.SaveAsPng(output);
        return output.ToArray();
    }

    public string DescribeStatesForLog(int maxStates = 12) {
        var stateNames = Description.States.Keys.Take(maxStates);
        var suffix = Description.States.Count > maxStates ? ", ..." : string.Empty;

        return string.Join(", ", stateNames) + suffix;
    }

    public struct State {
        public Dictionary<AtomDirection, AtlasTexture[]> Frames;

        /// <param name="offset">The sheet's top left in the texture (an atlas page)</param>
        public State(Texture texture, Vector2i offset, DMIParser.ParsedDMIState parsedState, int width, int height) {
            Frames = new Dictionary<AtomDirection, AtlasTexture[]>();

            foreach (KeyValuePair<AtomDirection, DMIParser.ParsedDMIFrame[]> pair in parsedState.Directions) {
                AtomDirection dir = pair.Key;
                DMIParser.ParsedDMIFrame[] parsedFrames = pair.Value;
                AtlasTexture[] frames = new AtlasTexture[parsedFrames.Length];

                for (int i = 0; i < parsedFrames.Length; i++) {
                    DMIParser.ParsedDMIFrame parsedFrame = parsedFrames[i];

                    var x = parsedFrame.X + offset.X;
                    var y = parsedFrame.Y + offset.Y;
                    frames[i] = new AtlasTexture(texture, new UIBox2(x, y, x + width, y + height));
                }

                Frames.Add(dir, frames);
            }
        }

        public AtlasTexture[] GetFrames(AtomDirection direction) {
            // Find another direction to use if this one doesn't exist
            if (!Frames.ContainsKey(direction)) {
                // The diagonal directions attempt to use east/west
                if (direction is AtomDirection.Northeast or AtomDirection.Southeast)
                    direction = AtomDirection.East;
                else if (direction is AtomDirection.Northwest or AtomDirection.Southwest)
                    direction = AtomDirection.West;

                // Use the south direction if the above still isn't valid
                if (!Frames.ContainsKey(direction))
                    direction = AtomDirection.South;
            }

            return Frames[direction];
        }
    }
}
