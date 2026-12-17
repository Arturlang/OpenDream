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

    public sealed record Decoded(DMIParser.ParsedDMIDescription Description, Image<Rgba32> Image);

    /// <summary>Icon files parsed and decoded on the main thread, and on workers (test probe)</summary>
    public static long DecodesMain, DecodesWorker, DecodeMainTicks;

    /// <summary>Parses the file and decodes its image: any thread</summary>
    public static Decoded Decode(byte[] data) {
        using Stream dmiStream = new MemoryStream(data);
        var description = DMIParser.ParseDMI(dmiStream);
        dmiStream.Seek(0, SeekOrigin.Begin);
        return new Decoded(description, Image.Load<Rgba32>(dmiStream));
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

        return LoadTextureOnMainThread(decoded.Image, decoded.Description);
    }

    /// <summary>Stopwatch ticks of icon file texture uploads (main thread), for the test probe</summary>
    public static long UploadTicks, Uploads;

    private ProcessedDMIData FinalizeDMIData(Image<Rgba32> image, DMIParser.ParsedDMIDescription description) {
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

        NoteOpaqueFrames(image, description, states);
        return new ProcessedDMIData(texture, iconSize, description, states, movementStates);
    }

    /// <summary>
    /// Frames with no texel under full alpha. The map leaves out a sprite that such frames hide (cover cull). Kept by
    /// reference: each frame object belongs to one load of one file.
    /// </summary>
    public static readonly HashSet<AtlasTexture> OpaqueFrames = new();

    private static void NoteOpaqueFrames(Image<Rgba32> image, DMIParser.ParsedDMIDescription description,
        Dictionary<string, State> states) {
        var pixels = ImageOps.GetPixelSpan(image);
        foreach (var parsedState in description.States.Values) {
            if (!states.TryGetValue(parsedState.Name, out var state))
                continue;

            foreach (var (dir, parsedFrames) in parsedState.Directions) {
                if (!state.Frames.TryGetValue(dir, out var frames))
                    continue;

                for (var i = 0; i < parsedFrames.Length && i < frames.Length; i++) {
                    if (FrameOpaque(pixels, image.Width, image.Height, parsedFrames[i].X, parsedFrames[i].Y,
                            description.Width, description.Height))
                        OpaqueFrames.Add(frames[i]);
                }
            }
        }
    }

    private static bool FrameOpaque(Span<Rgba32> pixels, int width, int height, int x0, int y0, int w, int h) {
        if (x0 < 0 || y0 < 0 || x0 + w > width || y0 + h > height)
            return false;

        for (var y = y0; y < y0 + h; y++) {
            var row = y * width;
            for (var x = x0; x < x0 + w; x++) {
                if (pixels[row + x].A != 255)
                    return false;
            }
        }

        return true;
    }

    private ProcessedDMIData LoadTextureOnMainThread(Image<Rgba32> image, DMIParser.ParsedDMIDescription description) {
        if (Environment.CurrentManagedThreadId == _mainThreadId) {
            return FinalizeDMIData(image, description);
        }

        TaskCompletionSource<ProcessedDMIData> finished = new();

        _taskManager.RunOnMainThread(() => {
            try {
                finished.SetResult(FinalizeDMIData(image, description));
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

    public ICursor? GetStateAsImage(IClyde clyde, string? stateName) {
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

        var hotspot = state.Hotspot ?? (0, stateImage.Height - 1); // Default to the top-left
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
