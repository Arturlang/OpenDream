using System.Globalization;
using System.Text;
using OpenDreamClient.Interface.Controls.UI;
using OpenDreamClient.Rendering;
using OpenDreamShared;
using Robust.Client;
using Robust.Client.GameStates;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.ResourceManagement;
using Robust.Shared.Configuration;
using Robust.Shared.Input;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace OpenDreamClient.Interface;

/// <summary>
/// MISC-51: performance numbers drawn over the main map's top left corner (cvar opendream.perf_display: 0 off,
/// 1 small, 2 full). Not a control: no layout change, no mouse input. The numbers are made a few times a second;
/// a frame only draws the last text and the frame time graph (no allocations).
/// Ctrl+Shift+F10 goes to the next level (a game macro on the key wins). Menu entry opendream_perf.
/// </summary>
internal sealed class PerfDisplay {
    public static PerfDisplay? Instance { get; private set; }

    /// <summary>The display is on: ScalingViewport times the main map and calls <see cref="MapDrawn"/></summary>
    public static bool Active { get; private set; }

    public const string MenuId = "opendream_perf";
    private static readonly string[] LevelIds = { "opendream_perf_off", "opendream_perf_small", "opendream_perf_full" };

    private const int Ring = 2048;
    private const int GraphFrames = 120;
    private const double UpdateSeconds = 0.25;
    private const double LowWindowSeconds = 5;

    private readonly DreamInterfaceManager _manager;
    private readonly IConfigurationManager _cfg;
    private readonly IClyde _clyde;
    private readonly IGameTiming _timing;
    private readonly IClientNetManager _net;
    private readonly IClientGameStateManager _states;
    private readonly IGameController _gameController;
    private readonly IEntityManager _entities;
    private readonly IOverlayManager _overlays;
    private readonly IEntitySystemManager _systems;
    private readonly IResourceCache _resourceCache;
    private readonly double _freq = System.Diagnostics.Stopwatch.Frequency;

    private int _level;
    private Font? _font;

    // Frames: when each main map frame was drawn, the time since the frame before, the map's own draw time
    private readonly long[] _frameAt = new long[Ring];
    private readonly float[] _frameMs = new float[Ring];
    private readonly float[] _mapMs = new float[Ring];
    private readonly float[] _sortScratch = new float[Ring];
    private int _head, _count;
    private long _lastFrameAt;
    private long _framesCounted;

    // Totals at the last update, for rates
    private long _lastUpdateAt;
    private long _baseInput, _baseTick, _baseUpdate, _baseRender, _baseUi, _baseSwap, _baseMapTicks, _baseFrames;
    private long _baseGpuFrames, _baseRtMade, _baseHeld, _baseSprites, _baseRendered, _baseAlloc, _baseSent, _baseRecv, _baseStates;
    private double _baseGpuMs;
    private long _mapTicksTotal;

    /// <summary>Test probe "loopstats": the main map's draw ticks and game states applied, since start</summary>
    public long MapTicksTotal => _mapTicksTotal;
    public int StatesApplied => _statesApplied;
    private long _particleUpdateTicks, _particleDrawTicks, _particles;
    private long _lastParticleUpdate, _lastParticleDraw, _lastParticles;
    private int _statesApplied, _mapFramesSinceUpdate;
    private bool _statesHooked;

    /// <summary>The numbers of the last update</summary>
    private readonly Numbers _n = new();

    private sealed class Numbers {
        public double Fps, FpsLow, FrameMs, FrameMaxMs, HeldPerSecond;
        public double MapMs, UiMs, SwapMs, InputMs, TickMs, UpdateMs, ParticleUpdateMs, ParticleDrawMs, BusyPercent;
        public double GpuMs = -1, GpuMaxMs = -1;
        public int GlDraws, Batches, RenderTargets, Textures;
        public double RtMadePerSecond, TextureMb;
        public double HeapMb, AllocMbPerSecond, ProcessMb, GcPauseMs;
        public int Gc0, Gc1, Gc2;
        public int Ping = -1;
        public double InKbPerSecond, OutKbPerSecond, StatesPerSecond;
        public int TickRate;
        public int InView, SpritesPerFrame, ParticlesPerFrame, Appearances, Loading, Entities;
        public int Cap;
        public string CapFrom = string.Empty;
        public bool VSync;
        public string Gpu = string.Empty;
    }

    // The text as drawn (lines split by '\n'), its size in characters
    private readonly StringBuilder _sb = new();
    private char[] _text = new char[2048];
    private int _textLength, _textLines, _textColumns;
    private int _updates;

    // Own cost: ticks and main thread bytes in MapDrawn, for frames with and with no text update
    private long _selfTicks, _selfBytesDraw, _selfBytesUpdate, _selfFramesDraw, _selfFramesUpdate;

    /// <summary>The box drawn last, in window pixels (test probe)</summary>
    private UIBox2i _lastBox;

    internal PerfDisplay(DreamInterfaceManager manager) {
        _manager = manager;
        _cfg = IoCManager.Resolve<IConfigurationManager>();
        _clyde = IoCManager.Resolve<IClyde>();
        _timing = IoCManager.Resolve<IGameTiming>();
        _net = IoCManager.Resolve<IClientNetManager>();
        _states = IoCManager.Resolve<IClientGameStateManager>();
        _gameController = IoCManager.Resolve<IGameController>();
        _entities = IoCManager.Resolve<IEntityManager>();
        _overlays = IoCManager.Resolve<IOverlayManager>();
        _systems = IoCManager.Resolve<IEntitySystemManager>();
        _resourceCache = IoCManager.Resolve<IResourceCache>();
        IoCManager.Resolve<IInputManager>().FirstChanceOnKeyEvent += OnKeyEvent;
        Instance = this;
        _cfg.OnValueChanged(OpenDreamCVars.PerfDisplay, SetLevel, true);
    }

    public static string LevelId(int level) => LevelIds[Math.Clamp(level, 0, 2)];

    private void SetLevel(int level) {
        level = Math.Clamp(level, 0, 2);
        if (level == _level && Active == (level > 0))
            return;

        _level = level;
        Active = level > 0;
        // The loop's part times and the GPU timer cost a little: only for the full display
        LoopStats.On = level == 2;
        _clyde.GpuFrameTiming = level == 2;
        if (level == 2 && !_statesHooked) {
            _states.GameStateApplied += OnStateApplied;
            _statesHooked = true;
        } else if (level != 2 && _statesHooked) {
            _states.GameStateApplied -= OnStateApplied;
            _statesHooked = false;
        }

        _head = _count = 0;
        _lastFrameAt = 0;
        _lastUpdateAt = 0;
        _framesCounted = 0;
        _textLength = 0;
        _updates = 0;
    }

    private void OnStateApplied(GameStateAppliedArgs args) {
        _statesApplied++;
    }

    /// <summary>Ctrl+Shift+F10: the next level, as a pick in the menu (saved)</summary>
    private void OnKeyEvent(KeyEventArgs args, KeyEventType type) {
        if (args.Key != Keyboard.Key.F10 || !args.Control || !args.Shift || args.Alt || type == KeyEventType.Up)
            return;

        foreach (var macroSet in _manager.MacroSets.Values) {
            if (macroSet.IsActive && macroSet.HasMacroOn(Keyboard.Key.F10, true, true, false))
                return;
        }

        args.Handle();
        if (type == KeyEventType.Down)
            _manager.OpenDreamMenu.Run(LevelId((_level + 1) % 3), false);
    }

    /// <summary>The main map was drawn (start: Stopwatch ticks before its draw): count the frame, draw the display</summary>
    public void MapDrawn(ScalingViewport viewport, DrawingHandleScreen handle, UIBox2i drawBox, long start) {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var bytesBefore = LoopStats.ThreadAllocatedBytes;
        _mapTicksTotal += now - start;
        LoopStats.FrameMapTicks += now - start;
        if (_lastFrameAt != 0) {
            _frameAt[_head] = now;
            _frameMs[_head] = (float)((now - _lastFrameAt) * 1000 / _freq);
            _mapMs[_head] = (float)((now - start) * 1000 / _freq);
            _head = (_head + 1) % Ring;
            _count = Math.Min(_count + 1, Ring);
            _framesCounted++;
        }

        _lastFrameAt = now;
        _mapFramesSinceUpdate++;
        SampleResetCounters();
        var updated = false;
        if (_lastUpdateAt == 0 || (now - _lastUpdateAt) / _freq >= UpdateSeconds) {
            Update(now);
            updated = true;
        }

        Draw(viewport, handle, drawBox);
        var end = System.Diagnostics.Stopwatch.GetTimestamp();
        _selfTicks += end - now;
        var bytes = LoopStats.ThreadAllocatedBytes - bytesBefore;
        if (updated) {
            _selfBytesUpdate += bytes;
            _selfFramesUpdate++;
        } else {
            _selfBytesDraw += bytes;
            _selfFramesDraw++;
        }
    }

    /// <summary>
    /// Particle counters the map overlay sums and sets to 0 each 120 frames (RENDERPERF): add each frame's growth;
    /// a frame where the sum went down (set to 0) is left out.
    /// </summary>
    private void SampleResetCounters() {
        static void Grow(long now, ref long last, ref long total) {
            if (now >= last)
                total += now - last;
            last = now;
        }

        Grow(Rendering.Particles.ParticlesManager.PerfUpdateTicks, ref _lastParticleUpdate, ref _particleUpdateTicks);
        Grow(DreamViewOverlay.PerfParticleDrawTicks, ref _lastParticleDraw, ref _particleDrawTicks);
        Grow(DreamViewOverlay.PerfParticles, ref _lastParticles, ref _particles);
    }

    private void Update(long now) {
        var n = _n;
        var stats = _clyde.GetFrameStats(true);
        var netStats = _net.Statistics;
        var seconds = _lastUpdateAt == 0 ? 0 : (now - _lastUpdateAt) / _freq;
        var frames = stats.Frames - _baseFrames;

        // Frames of the last second: FPS and frame times; 1% low over the last 5 s
        int inSecond = 0, inLow = 0;
        double sum = 0, max = 0, mapSum = 0;
        var secondFrom = now - (long)_freq;
        var lowFrom = now - (long)(_freq * LowWindowSeconds);
        for (var i = 0; i < _count; i++) {
            var at = (_head - 1 - i + Ring) % Ring;
            if (_frameAt[at] < lowFrom)
                break;
            _sortScratch[inLow++] = _frameMs[at];
            if (_frameAt[at] < secondFrom)
                continue;
            inSecond++;
            sum += _frameMs[at];
            mapSum += _mapMs[at];
            max = Math.Max(max, _frameMs[at]);
        }

        n.Fps = sum > 0 ? inSecond * 1000 / sum : 0;
        n.FrameMs = inSecond > 0 ? sum / inSecond : 0;
        n.FrameMaxMs = max;
        if (inLow > 0) {
            Array.Sort(_sortScratch, 0, inLow);
            var slow = _sortScratch[Math.Min(inLow - 1, (int)(inLow * 0.99))];
            n.FpsLow = slow > 0 ? 1000 / slow : 0;
        } else {
            n.FpsLow = 0;
        }

        n.Cap = _gameController.ContentMaxFps;
        n.CapFrom = _manager.ClientFps > 0 ? "client.fps" : "world.fps";
        n.VSync = _cfg.GetCVar(Robust.Shared.CVars.DisplayVSync);

        if (_level == 2 && seconds > 0) {
            var perFrame = frames > 0 ? 1000 / _freq / frames : 0;
            n.HeldPerSecond = (DreamViewOverlay.FramesHeld - _baseHeld) / seconds;
            n.MapMs = (_mapTicksTotal - _baseMapTicks) * perFrame;
            // The map is drawn in the UI draw
            n.UiMs = Math.Max(0, (stats.UiTicks - _baseUi) * perFrame - n.MapMs);
            n.SwapMs = (stats.SwapTicks - _baseSwap) * perFrame;
            n.InputMs = (LoopStats.InputTicks - _baseInput) * perFrame;
            n.TickMs = (LoopStats.TickTicks - _baseTick) * perFrame;
            n.UpdateMs = (LoopStats.UpdateTicks - _baseUpdate) * perFrame;
            n.ParticleUpdateMs = _particleUpdateTicks * perFrame;
            n.ParticleDrawMs = _particleDrawTicks * perFrame;
            // The swap waits for vsync or the driver: not busy
            var busy = LoopStats.InputTicks - _baseInput + LoopStats.TickTicks - _baseTick +
                       LoopStats.UpdateTicks - _baseUpdate + LoopStats.RenderTicks - _baseRender - (stats.SwapTicks - _baseSwap);
            n.BusyPercent = busy / _freq / seconds * 100;

            var gpuFrames = stats.GpuFrames - _baseGpuFrames;
            n.GpuMs = !stats.GpuTimingAvailable ? -1 : gpuFrames > 0 ? (stats.GpuMsTotal - _baseGpuMs) / gpuFrames : n.GpuMs;
            n.GpuMaxMs = stats.GpuTimingAvailable && gpuFrames > 0 ? stats.GpuMsMax : n.GpuMaxMs;
            n.RtMadePerSecond = (stats.RenderTargetsMade - _baseRtMade) / seconds;
            n.AllocMbPerSecond = (LoopStats.ThreadAllocatedBytes - _baseAlloc) / seconds / (1 << 20);
            n.InKbPerSecond = (netStats.ReceivedBytes - _baseRecv) / seconds / 1024;
            n.OutKbPerSecond = (netStats.SentBytes - _baseSent) / seconds / 1024;
            n.StatesPerSecond = (_statesApplied - _baseStates) / seconds;
            // Sprites of the frames drawn in full (a held frame shows the last image again); kept while all are held
            var rendered = DreamViewOverlay.FramesRendered - _baseRendered;
            if (rendered > 0)
                n.SpritesPerFrame = (int)((DreamViewOverlay.SpritesDrawn - _baseSprites) / rendered);
            n.ParticlesPerFrame = (int)(_particles / Math.Max(1, _mapFramesSinceUpdate));
        }

        if (_level == 2 || seconds == 0)
            Instant(stats);

        _baseFrames = stats.Frames;
        _baseUi = stats.UiTicks;
        _baseSwap = stats.SwapTicks;
        _baseGpuFrames = stats.GpuFrames;
        _baseGpuMs = stats.GpuMsTotal;
        _baseRtMade = stats.RenderTargetsMade;
        _baseMapTicks = _mapTicksTotal;
        _baseHeld = DreamViewOverlay.FramesHeld;
        _baseInput = LoopStats.InputTicks;
        _baseTick = LoopStats.TickTicks;
        _baseUpdate = LoopStats.UpdateTicks;
        _baseRender = LoopStats.RenderTicks;
        _baseAlloc = LoopStats.ThreadAllocatedBytes;
        _baseRecv = netStats.ReceivedBytes;
        _baseSent = netStats.SentBytes;
        _baseStates = _statesApplied;
        _baseSprites = DreamViewOverlay.SpritesDrawn;
        _baseRendered = DreamViewOverlay.FramesRendered;
        _particleUpdateTicks = _particleDrawTicks = _particles = 0;
        _mapFramesSinceUpdate = 0;
        _lastUpdateAt = now;
        _updates++;
        BuildText();
    }

    /// <summary>Numbers that need no rate</summary>
    private void Instant(ClydeFrameStats stats) {
        var n = _n;
        n.GlDraws = stats.LastGLDrawCalls;
        n.Batches = stats.LastBatches;
        n.RenderTargets = stats.RenderTargetsAlive;
        n.Textures = stats.Textures;
        n.TextureMb = stats.TextureBytes / (double)(1 << 20);
        if (n.Gpu.Length == 0 && stats.Renderer != null) {
            // "NVIDIA GeForce RTX 3080 Ti/PCIe/SSE2" and "3.3.0 NVIDIA 610.60": name and driver, short
            var slash = stats.Renderer.IndexOf('/');
            n.Gpu = $"{(slash > 0 ? stats.Renderer.Substring(0, slash) : stats.Renderer)}; GL {stats.GLVersion}";
        }
        n.HeapMb = LoopStats.ManagedHeapBytes / (double)(1 << 20);
        n.ProcessMb = LoopStats.ProcessBytes / (double)(1 << 20);
        n.GcPauseMs = LoopStats.GcPauseTotal.TotalMilliseconds;
        n.Gc0 = LoopStats.GcCount(0);
        n.Gc1 = LoopStats.GcCount(1);
        n.Gc2 = LoopStats.GcCount(2);
        n.Ping = _net.ServerChannel?.Ping ?? -1;
        n.TickRate = _timing.TickRate;
        n.InView = _overlays.TryGetOverlay<DreamViewOverlay>(out var view) ? view.EntitiesInView.Count : 0;
        n.Appearances = _systems.TryGetEntitySystem<ClientAppearanceSystem>(out var looks) ? looks.AppearanceCount : 0;
        n.Loading = IoCManager.Resolve<Resources.IDreamResourceManager>() is Resources.DreamResourceManager res
            ? res.LoadingCount
            : 0;
        n.Entities = _entities.EntityCount;
    }

    private void BuildText() {
        var n = _n;
        var sb = _sb;
        sb.Clear();
        Fixed(sb, n.Fps, 1).Append(" FPS  ");
        Fixed(sb, n.FrameMs, 1).Append(" ms");
        if (_level == 2) {
            sb.Append("  max ");
            Fixed(sb, n.FrameMaxMs, 1).Append("  1% low ");
            Fixed(sb, n.FpsLow, 0).Append(" FPS");
            sb.Append("\ncap ").Append(n.Cap).Append(' ').Append(n.CapFrom).Append(n.VSync ? "  vsync on" : "  vsync off")
                .Append("  held ");
            Fixed(sb, n.HeldPerSecond, 0).Append("/s");
            sb.Append("\nCPU ms/frame  map ");
            Fixed(sb, n.MapMs, 2).Append("  ui ");
            Fixed(sb, n.UiMs, 2).Append("  swap ");
            Fixed(sb, n.SwapMs, 2);
            sb.Append("\n  input+net ");
            Fixed(sb, n.InputMs, 2).Append("  ticks ");
            Fixed(sb, n.TickMs, 2).Append("  update ");
            Fixed(sb, n.UpdateMs, 2);
            sb.Append("\n  particles ");
            Fixed(sb, n.ParticleUpdateMs, 2).Append('+');
            Fixed(sb, n.ParticleDrawMs, 2).Append("  busy ");
            Fixed(sb, n.BusyPercent, 0).Append('%');
            sb.Append("\nGPU ");
            if (n.GpuMs < 0)
                sb.Append("time n/a");
            else {
                Fixed(sb, n.GpuMs, 2).Append(" ms  max ");
                Fixed(sb, n.GpuMaxMs, 2);
            }

            sb.Append("  draws ").Append(n.GlDraws).Append("  batches ").Append(n.Batches);
            sb.Append("\n  RTs ").Append(n.RenderTargets).Append(" (+");
            Fixed(sb, n.RtMadePerSecond, 0).Append("/s)  textures ").Append(n.Textures).Append(' ');
            Fixed(sb, n.TextureMb, 0).Append(" MB");
            sb.Append("\n  ");
            sb.Append(n.Gpu, 0, Math.Min(n.Gpu.Length, 60));
            sb.Append("\nmem heap ");
            Fixed(sb, n.HeapMb, 0).Append(" MB  alloc ");
            Fixed(sb, n.AllocMbPerSecond, 1).Append(" MB/s  process ");
            Fixed(sb, n.ProcessMb, 0).Append(" MB");
            sb.Append("\n  GC ").Append(n.Gc0).Append('/').Append(n.Gc1).Append('/').Append(n.Gc2).Append("  pauses ");
            Fixed(sb, n.GcPauseMs, 0).Append(" ms");
            sb.Append("\nnet ping ").Append(n.Ping).Append(" ms  in ");
            Fixed(sb, n.InKbPerSecond, 1).Append(" KB/s  out ");
            Fixed(sb, n.OutKbPerSecond, 1).Append(" KB/s");
            sb.Append("\n  states ");
            Fixed(sb, n.StatesPerSecond, 0).Append("/s  server tick ").Append(n.TickRate).Append("/s");
            sb.Append("\nscene in view ").Append(n.InView).Append("  sprites/full frame ").Append(n.SpritesPerFrame)
                .Append("  particles ").Append(n.ParticlesPerFrame);
            sb.Append("\n  looks ").Append(n.Appearances).Append("  loading ").Append(n.Loading)
                .Append("  entities ").Append(n.Entities);
        }

        if (_text.Length < sb.Length)
            _text = new char[sb.Length * 2];
        sb.CopyTo(0, _text, 0, sb.Length);
        _textLength = sb.Length;
        _textLines = 1;
        _textColumns = 0;
        var column = 0;
        for (var i = 0; i < _textLength; i++) {
            if (_text[i] == '\n') {
                _textLines++;
                column = 0;
                continue;
            }

            _textColumns = Math.Max(_textColumns, ++column);
        }
    }

    /// <summary>A number with a fixed count of decimals, with no allocation</summary>
    private static StringBuilder Fixed(StringBuilder sb, double value, int decimals) {
        if (!double.IsFinite(value))
            return sb.Append('-');
        if (value < 0) {
            sb.Append('-');
            value = -value;
        }

        long scale = decimals switch { 0 => 1, 1 => 10, _ => 100 };
        var scaled = (long)Math.Round(value * scale);
        sb.Append(scaled / scale);
        if (decimals == 0)
            return sb;

        sb.Append('.');
        var fraction = scaled % scale;
        if (decimals == 2 && fraction < 10)
            sb.Append('0');
        return sb.Append(fraction);
    }

    // The UI blends in linear light: 0.85 leaves white at about 110 of 255
    private static readonly Color Background = new(0f, 0f, 0f, 0.85f);
    private static readonly Color TextColor = new(1f, 1f, 1f);
    private static readonly Color GraphGood = new(0.35f, 0.9f, 0.35f);
    private static readonly Color GraphSlow = new(0.95f, 0.8f, 0.2f);
    private static readonly Color GraphBad = new(0.95f, 0.3f, 0.25f);
    private static readonly Color GraphLine = new(1f, 1f, 1f, 0.35f);

    private void Draw(ScalingViewport viewport, DrawingHandleScreen handle, UIBox2i drawBox) {
        if (_textLength == 0)
            return;

        _font ??= new VectorFont(_resourceCache.GetResource<FontResource>("/EngineFonts/NotoSans/NotoSansMono-Regular.ttf"), 10);
        var scale = viewport.UIScale;
        var pad = 4 * scale;
        var lineHeight = _font.GetLineHeight(scale);
        var charWidth = _font.TryGetCharMetrics(new Rune('0'), scale, out var metrics) ? metrics.Advance : 7 * scale;
        var graphHeight = _level == 2 ? 40 * scale : 0;
        var graphWidth = _level == 2 ? GraphFrames * 2 * scale : 0;
        var width = Math.Max(_textColumns * charWidth, graphWidth) + 2 * pad;
        var height = _textLines * lineHeight + 2 * pad + (graphHeight > 0 ? graphHeight + pad : 0);
        var left = Math.Max(drawBox.Left, 0) + pad;
        var top = Math.Max(drawBox.Top, 0) + pad;
        var box = new UIBox2(left, top, left + width, top + height);
        handle.DrawRect(box, Background);
        handle.DrawString(_font, new Vector2(left + pad, top + pad), new ReadOnlySpan<char>(_text, 0, _textLength), scale, TextColor);
        _lastBox = UIBox2i.FromDimensions(viewport.GlobalPixelPosition + new Vector2i((int)left, (int)top),
            new Vector2i((int)MathF.Ceiling(width), (int)MathF.Ceiling(height)));

        if (graphHeight <= 0)
            return;

        // Frame times, newest on the right; 50 ms is the top; lines at the cap's frame time and at 33 ms
        var graphLeft = left + pad;
        var graphBottom = top + height - pad;
        var target = _n.Cap > 0 ? 1000f / _n.Cap : 1000f / 60;
        var perMs = graphHeight / 50f;
        var bars = Math.Min(_count, GraphFrames);
        for (var i = 0; i < bars; i++) {
            var at = (_head - 1 - i + Ring) % Ring;
            var ms = _frameMs[at];
            var x = graphLeft + (GraphFrames - 1 - i) * 2 * scale;
            var barTop = graphBottom - Math.Min(ms, 50f) * perMs;
            var color = ms <= target * 1.25f ? GraphGood : ms <= target * 2.5f ? GraphSlow : GraphBad;
            handle.DrawRect(new UIBox2(x, barTop, x + 2 * scale, graphBottom), color);
        }

        GraphMark(handle, target, graphLeft, graphBottom, graphWidth, perMs, scale);
        GraphMark(handle, 33.3f, graphLeft, graphBottom, graphWidth, perMs, scale);
    }

    private static void GraphMark(DrawingHandleScreen handle, float ms, float left, float bottom, float width, float perMs, float scale) {
        var y = bottom - Math.Min(ms, 50f) * perMs;
        handle.DrawRect(new UIBox2(left, y, left + width, y + scale), GraphLine);
    }

    /// <summary>The numbers as data (bug report, test probe). The display off: only numbers that need no rate.</summary>
    public Dictionary<string, object?> Describe() {
        var n = _n;
        if (_level == 0)
            Instant(_clyde.GetFrameStats(false));

        var list = new Dictionary<string, object?> {
            ["level"] = _level,
            ["cap"] = _gameController.ContentMaxFps, ["cap_from"] = _manager.ClientFps > 0 ? "client.fps" : "world.fps",
            ["vsync"] = _cfg.GetCVar(Robust.Shared.CVars.DisplayVSync),
            ["gl_draws"] = n.GlDraws, ["batches"] = n.Batches, ["render_targets"] = n.RenderTargets,
            ["textures"] = n.Textures, ["texture_mb"] = Round(n.TextureMb, 1), ["gpu"] = n.Gpu,
            ["heap_mb"] = Round(n.HeapMb, 1), ["process_mb"] = Round(n.ProcessMb, 1), ["gc"] = $"{n.Gc0}/{n.Gc1}/{n.Gc2}",
            ["gc_pause_ms"] = Round(n.GcPauseMs, 1), ["ping_ms"] = n.Ping, ["server_tick_rate"] = n.TickRate,
            ["in_view"] = n.InView, ["looks"] = n.Appearances, ["loading"] = n.Loading, ["entities"] = n.Entities
        };

        if (_level > 0) {
            list["fps"] = Round(n.Fps, 1);
            list["fps_1pct_low"] = Round(n.FpsLow, 1);
            list["frame_ms"] = Round(n.FrameMs, 2);
            list["frame_max_ms"] = Round(n.FrameMaxMs, 2);
        }

        if (_level == 2) {
            list["held_per_s"] = Round(n.HeldPerSecond, 1);
            list["cpu_ms"] = new Dictionary<string, object?> {
                ["map"] = Round(n.MapMs, 3), ["ui"] = Round(n.UiMs, 3), ["swap"] = Round(n.SwapMs, 3),
                ["input_net"] = Round(n.InputMs, 3), ["ticks"] = Round(n.TickMs, 3), ["update"] = Round(n.UpdateMs, 3),
                ["particle_update"] = Round(n.ParticleUpdateMs, 3), ["particle_draw"] = Round(n.ParticleDrawMs, 3)
            };
            list["busy_pct"] = Round(n.BusyPercent, 1);
            list["gpu_ms"] = n.GpuMs < 0 ? null : Round(n.GpuMs, 3);
            list["gpu_max_ms"] = n.GpuMaxMs < 0 ? null : Round(n.GpuMaxMs, 3);
            list["rt_made_per_s"] = Round(n.RtMadePerSecond, 1);
            list["alloc_mb_per_s"] = Round(n.AllocMbPerSecond, 2);
            list["in_kb_per_s"] = Round(n.InKbPerSecond, 2);
            list["out_kb_per_s"] = Round(n.OutKbPerSecond, 2);
            list["states_per_s"] = Round(n.StatesPerSecond, 1);
            list["sprites_per_frame"] = n.SpritesPerFrame;
            list["particles_per_frame"] = n.ParticlesPerFrame;
        }

        return list;
    }

    private static double Round(double value, int decimals) => double.IsFinite(value) ? Math.Round(value, decimals) : 0;

    /// <summary>Test probe: the numbers, the text, the box (window pixels), counted frames and the display's own cost</summary>
    public Dictionary<string, object?> ProbeInfo() {
        var info = Describe();
        info["text"] = new string(_text, 0, _textLength);
        info["box"] = _textLength > 0 && Active ? $"{_lastBox.Left},{_lastBox.Top},{_lastBox.Width},{_lastBox.Height}" : null;
        info["frames_counted"] = _framesCounted;
        info["updates"] = _updates;
        var frames = _selfFramesDraw + _selfFramesUpdate;
        info["self_us_per_frame"] = frames > 0 ? Round(_selfTicks * 1e6 / _freq / frames, 2) : 0;
        info["self_bytes_draw_frames"] = _selfBytesDraw;
        info["self_frames_draw"] = _selfFramesDraw;
        info["self_bytes_per_update"] = _selfFramesUpdate > 0 ? _selfBytesUpdate / _selfFramesUpdate : 0;
        info["self_frames_update"] = _selfFramesUpdate;
        return info;
    }

    /// <summary>Test probe: the display's own cost counters start again</summary>
    public void ProbeResetCost() {
        _selfTicks = _selfBytesDraw = _selfBytesUpdate = _selfFramesDraw = _selfFramesUpdate = 0;
    }
}
