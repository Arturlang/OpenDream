using System.IO;
using System.Runtime;
using System.Text.Json;
using DMCompiler.Bytecode;
using DMCompiler.Json;
using DMCompiler.Compiler;
using OpenDreamRuntime.Map;
using OpenDreamRuntime.Memory;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Procs.Native;
using OpenDreamRuntime.Rendering;
using OpenDreamRuntime.Resources;
using System.Linq;
using OpenDreamShared;
using OpenDreamShared.Dream;
using Robust.Server;
using Robust.Server.Player;
using Robust.Shared.Asynchronous;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using System.Diagnostics.CodeAnalysis;

namespace OpenDreamRuntime;

public sealed partial class DreamManager {
    public DreamObjectWorld WorldInstance { get; set; } = default!;
    private DreamProc? _worldTick;
    public Exception? LastDMException { get; set; }

    public event EventHandler<Exception>? OnException;

    // Global state that may not really (really really) belong here
    public DreamValue[] Globals { get; set; } = Array.Empty<DreamValue>();
    public List<string> GlobalNames { get; private set; } = new();
    private int?[] _globalInitProcs = Array.Empty<int?>();
    private bool[] _globalInitialized = Array.Empty<bool>();
    private bool[] _globalInitializing = Array.Empty<bool>();
    public HashSet<DreamObject> Clients { get; } = new();

    public ByondRandom Random { get; } = new();
    public DreamProc ImageConstructor = default!, ImageFactoryProc = default!;
    public int ListPoolThreshold, ListPoolSize;
    /// <summary>opendream.list_pool_max_mb in list items (16 bytes each)</summary>
    public long ListPoolMaxItems;
    public Dictionary<WarningCode, ErrorLevel> OptionalErrors { get; private set; } = new();
    public MemoryPacker MemoryPacker { get; private set; } = default!;
    public bool Initialized { get; private set; }
    public GameTick InitializedTick { get; private set; }
    public bool IsShutDown { get; private set; }

    /// <summary>
    /// Stopwatch timestamp of when the current tick started (the engine tick, before player input runs). Backs
    /// world.tick_usage.
    /// </summary>
    public long CurrentTickStart { get; private set; }

    /// <summary>Stopwatch timestamp of the end of the last tick; 0 while a tick runs</summary>
    public long LastTickEnd { get; private set; }

    /// <summary>Start of the engine tick. Verbs and clicks run in it before <see cref="Update"/>.</summary>
    public void BeginTick() {
        CurrentTickStart = System.Diagnostics.Stopwatch.GetTimestamp();
        LastTickEnd = 0;
    }

    private ISawmill _sawmill = default!;

    [Dependency] private AtomManager _atomManager = default!;
    [Dependency] private DreamRefManager _refManager = default!;
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private IDreamMapManager _dreamMapManager = default!;
    [Dependency] private ProcScheduler _procScheduler = default!;
    [Dependency] private DreamResourceManager _dreamResourceManager = default!;
    [Dependency] private ITaskManager _taskManager = default!;
    [Dependency] private IGameTiming _gameTiming = default!;
    [Dependency] private DreamObjectTree _objectTree = default!;
    [Dependency] private IEntityManager _entityManager = default!;

    //TODO This arg is awful and temporary until RT supports cvar overrides in unit tests
    /// <returns>False if the json did not load; the server then stops with exit code 1</returns>
    public bool PreInitialize(string? jsonPath) {
        _sawmill = Logger.GetSawmill("opendream");
        ListPoolThreshold = _config.GetCVar(OpenDreamCVars.ListPoolThreshold);
        ListPoolSize = _config.GetCVar(OpenDreamCVars.ListPoolSize);
        ListPoolMaxItems = Math.Max(0, _config.GetCVar(OpenDreamCVars.ListPoolMaxMb)) * 1024L * 1024L / 16;
        ByondApi.ByondApi.Initialize(this, _refManager, _atomManager, _dreamMapManager, _objectTree);

        InitializeConnectionManager();
        _dreamResourceManager.PreInitialize();

        if (!LoadJson(jsonPath, out var error))
            return StopStart(error, "No compiled json");
        if (!SetUpLogins(out error))
            return StopStart(error, "Logins cannot work");
        return true;
    }

    private bool StopStart(string error, string reason) {
        _sawmill.Fatal(error);
        Environment.ExitCode = 1;
        _taskManager.RunOnMainThread(() => { IoCManager.Resolve<IBaseServer>().Shutdown(reason); });
        return false;
    }

    private bool _compactHeapDone;
    private readonly TickLog _tickLog = new();
    private readonly StallSampler _stallSampler = new();

    /// <summary>Slow ticks to a stall file, health lines (PERF-12); null before the first tick and in unit tests</summary>
    public StallLog? StallLog { get; private set; }
    private bool _stallSamplerStarted;
    private readonly long _startTicks = Environment.TickCount64;

    public void StartWorld() {
        using (Profiler.BeginZone("StartWorld", color: (uint)Color.OrangeRed.ToArgb())) {
            // It is now OK to call user code, like /New procs.
            Initialized = true;
            InitializedTick = _gameTiming.CurTick;
            CurrentTickStart = System.Diagnostics.Stopwatch.GetTimestamp();

            // Call global <init> with waitfor=FALSE
            _objectTree.GlobalInitProc?.Spawn(WorldInstance, new()).Dispose();

            // Call New() on all /area and /turf that exist, each with waitfor=FALSE separately. If <global init> created any /area, call New a SECOND TIME
            // new() up /objs and /mobs from compiled-in maps [order: (1,1) then (2,1) then (1,2) then (2,2)]
            _dreamMapManager.InitializeAtoms();

            // Call world.New()
            WorldInstance.SpawnProc("New").Dispose();
        }
    }

    public void Shutdown() {
        if (WorldInstance != null) { // null if the json did not load
            WorldInstance.DecRef();
            WorldInstance.Delete();
            WorldInstance = null!;
        }

        ShutdownConnectionManager();
        Initialized = false;
        IsShutDown = true;
    }

    private int _censusTicks;

    /// <summary>
    /// Server-side twin of the client's sprite census: histogram of where the sprite
    /// entities actually live according to the server. If this is correct while the
    /// client's histogram shows everything in nullspace, the defect is in replication;
    /// if it is wrong here too, placement never happened.
    /// </summary>
    private void LogEntityCensus() {
        // Walking every entity is expensive at station scale (a quarter of a million
        // of them), so this stays off unless explicitly asked for.
        if (!_config.GetCVar(OpenDreamShared.OpenDreamCVars.DebugCensus))
            return;

        if (++_censusTicks % 300 != 1)
            return;

        var total = 0;
        var nullParent = 0;
        var histogram = new Dictionary<Robust.Shared.Map.MapId, int>();
        var query = _entityManager.AllEntityQueryEnumerator<DMISpriteComponent, TransformComponent>();
        while (query.MoveNext(out _, out _, out var xform)) {
            total++;
            histogram[xform.MapID] = histogram.GetValueOrDefault(xform.MapID) + 1;
            if (xform.ParentUid == EntityUid.Invalid)
                nullParent++;
        }

        // Classify the nullspace population: live movables legitimately at loc=null,
        // image entities, or orphans - entities whose DreamObject is gone. Orphans mean
        // the entity leak is in deletion; a flood of live-movables means creation.
        var nullMovable = 0;
        var movableSamples = 0;
        var orphanSamples = 0;
        var movableSampleRing = new string[5];
        var orphanSampleRing = new string[5];
        var nullMovableDeleting = 0;
        var nullOrphan = 0;
        var nullTypeHistogram = new Dictionary<string, int>();
        var orphanQuery = _entityManager.AllEntityQueryEnumerator<DMISpriteComponent, TransformComponent>();
        while (orphanQuery.MoveNext(out var uid, out _, out var xform)) {
            if (xform.MapID != Robust.Shared.Map.MapId.Nullspace)
                continue;

            if (_atomManager.TryGetMovableFromEntity(uid, out var movable)) {
                nullMovable++;
                if (movable.Deleting || movable.Deleted)
                    nullMovableDeleting++;
                else {
                    // Ring buffer: keep the NEWEST samples (leaked entities are recent).
                    var type = movable.ObjectDefinition.Type.ToString();
                    movableSampleRing[movableSamples++ % movableSampleRing.Length] = type;
                    nullTypeHistogram[type] = nullTypeHistogram.GetValueOrDefault(type) + 1;
                }
            } else {
                nullOrphan++;
                var icon = "?";
                if (_entityManager.TryGetComponent<Rendering.DMISpriteComponent>(uid, out var orphanSprite) && orphanSprite.Appearance is { } app)
                    icon = $"i{app.Icon?.ToString() ?? "-"}:{app.IconState ?? "-"}";
                orphanSampleRing[orphanSamples++ % orphanSampleRing.Length] = icon;
            }
        }

        var histogramText = string.Join(",", histogram.OrderBy(pair => pair.Key.GetHashCode()).Select(pair => $"{pair.Key}:{pair.Value}"));

        // The same lookup query the client's renderer makes, asked of the server's own
        // trees. Atom entities are not in the server's trees (AtomManager.CreateMovableEntity), so it
        // finds other entities only. PVS uses its own chunks, not these trees.
        var lookupSystem = _entityManager.System<Robust.Shared.GameObjects.EntityLookupSystem>();
        var probe = new HashSet<EntityUid>();
        try {
            lookupSystem.GetEntitiesIntersecting(new Robust.Shared.Map.MapId(2), new Robust.Shared.Maths.Box2(100, 130, 125, 150), probe,
                Robust.Shared.GameObjects.LookupFlags.Approximate | Robust.Shared.GameObjects.LookupFlags.Uncontained);
        } catch (Exception) {
            // Probe box is Bubberstation-specific; worlds without a map 2 throw here.
        }

        Logger.GetSawmill("opendream.census").Info(
            $"server sprite census: total={total} nullParent={nullParent} maps=({histogramText}) lookupProbeMap2={probe.Count} null[movables={nullMovable} deleting={nullMovableDeleting} orphans={nullOrphan}] " +
            $"movNewest=({string.Join(",", movableSampleRing.Where(x => x != null))}) " +
            $"orphNewest=({string.Join(",", orphanSampleRing.Where(x => x != null))}) " +
            $"nullTop=({string.Join(",", nullTypeHistogram.OrderByDescending(pair => pair.Value).Take(6).Select(pair => $"{pair.Key}x{pair.Value}"))}) " +
            $"pvsOverrides=({DescribePvsOverrideSets()})");
    }

    /// <summary>
    /// Reads PvsOverrideSystem's internal override sets via reflection. Only overridden
    /// entities can reach a client from nullspace, so these counts identify which
    /// override path is flooding the PVS budget.
    /// </summary>
    private string DescribePvsOverrideSets() {
        var pvsOverride = _entityManager.System<Robust.Server.GameStates.PvsOverrideSystem>();
        var type = pvsOverride.GetType();

        int CountMember(string name) {
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            object? value = type.GetField(name, flags)?.GetValue(pvsOverride)
                            ?? type.GetProperty(name, flags)?.GetValue(pvsOverride);

            // HashSet<T> doesn't implement the non-generic ICollection, so count via the
            // reflected Count property instead.
            static int CountOf(object? collection) {
                if (collection == null)
                    return -1;
                if (collection is System.Collections.IDictionary dict)
                    return dict.Values.Cast<object?>().Sum(CountOf);
                return collection.GetType().GetProperty("Count")?.GetValue(collection) as int? ?? -1;
            }

            return CountOf(value);
        }

        return $"global={CountMember("GlobalOverride")} force={CountMember("ForceSend")} " +
               $"session={CountMember("SessionOverrides")} sessionForce={CountMember("SessionForceSend")}";
    }

    /// <summary>
    /// Runs one compacting gen2 collection, once, if opendream.compact_heap_after says to.
    /// Every managed thread stops for the duration, so the log line reports it.
    /// </summary>
    private void SetGcLatency(string mode) {
        if (string.IsNullOrWhiteSpace(mode))
            return;

        if (!Enum.TryParse(mode, true, out GCLatencyMode latency)) {
            _sawmill.Error($"opendream.gc_latency: unknown mode {mode}");
            return;
        }

        GCSettings.LatencyMode = latency;
        _sawmill.Info($"GC latency mode {GCSettings.LatencyMode}");
    }

    private void MaybeCompactHeap() {
        if (_compactHeapDone)
            return;

        // Deliberately not latched off when this reads zero: command line cvars are not
        // necessarily applied by the first tick, and latching on that race silently
        // disabled the whole thing for the rest of the run.
        var after = _config.GetCVar(OpenDreamShared.OpenDreamCVars.CompactHeapAfter);
        if (after <= 0)
            return;

        // Measured in ticking time, not wall clock: an empty server idles and stops
        // calling Update, so this clock only advances while there is a round to slow down.
        if (Environment.TickCount64 - _startTicks < after * 1000L)
            return;

        _compactHeapDone = true;

        static (long Heap, long Loh, long LohFree) Sample() {
            var info = GC.GetGCMemoryInfo();
            var loh = info.GenerationInfo.Length > 3 ? info.GenerationInfo[3] : default;
            return (info.HeapSizeBytes, loh.SizeAfterBytes, loh.FragmentationAfterBytes);
        }

        var before = Sample();
        var beforeWorkingSet = Environment.WorkingSet;

        var watch = System.Diagnostics.Stopwatch.StartNew();
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        watch.Stop();

        var afterSample = Sample();

        _sawmill.Info(
            $"Compacting collection froze the server for {watch.Elapsed.TotalSeconds:0.00}s. " +
            $"Heap {before.Heap / 1048576.0:N0} -> {afterSample.Heap / 1048576.0:N0} MiB, " +
            $"LOH {before.Loh / 1048576.0:N0} -> {afterSample.Loh / 1048576.0:N0} MiB " +
            $"(fragmented {before.LohFree / 1048576.0:N0} -> {afterSample.LohFree / 1048576.0:N0} MiB), " +
            $"working set {beforeWorkingSet / 1048576.0:N0} -> {Environment.WorkingSet / 1048576.0:N0} MiB.");
    }

    public void Update() {
        if (!Initialized || WorldInstance.Deleted) {
            foreach (var connection in _connections.Values)
                connection.FlushBatch();
            return;
        }

        MaybeCompactHeap();
        LogEntityCensus();
        if (!_stallSamplerStarted) {
            _stallSamplerStarted = true;
            _stallSampler.Start(_gameTiming.TickPeriod);
            if (IoCManager.Instance?.TryResolveType<IBaseServer>(out var server) == true &&
                IoCManager.Instance.TryResolveType<Robust.Shared.Network.IServerNetManager>(out var net)) {
                // Not in the unit test world
                _entityManager.EntitySysManager.TryGetEntitySystem<ServerAppearanceSystem>(out var appearances);
                StallLog = new StallLog(_config, _playerManager, _entityManager, net, _stallSampler, _tickLog.LastParts,
                    () => appearances?.RegisteredCount ?? -1);
                server.TickTimes = StallLog.OnTick;
                server.SlowTickDetail = StallLog.TakeSummary;
                GcEventLog.Start(_config, StallLog);
            }

            _config.OnValueChanged(OpenDreamCVars.GcLatency, SetGcLatency, true);
            _config.OnValueChanged(OpenDreamCVars.CompressMessages, on => OpenDreamShared.Network.PayloadCompression.On = on, true);
            _config.OnValueChanged(OpenDreamCVars.AppearanceTableZstd, on => OpenDreamShared.Network.Messages.MsgAllAppearances.UseZstd = on, true);
            _config.OnValueChanged(OpenDreamCVars.AppearanceTableStats, on => OpenDreamShared.Network.Messages.MsgAllAppearances.TableStats = on, true);
        }

        _tickLog.Open(_config.GetCVar(OpenDreamCVars.TickLog));
        _tickLog.Begin();
        _dreamResourceManager.UpdatePreloads();
        _tickLog.Part("preload");

        using (Profiler.BeginZone("Tick", color: (uint)Color.OrangeRed.ToArgb())) {
            // No engine tick start since the last tick (unit tests call Update alone)
            if (LastTickEnd != 0)
                BeginTick();

            using (Profiler.BeginZone("DM Execution", color: (uint)Color.LightPink.ToArgb())) {
                long stopAt = 0;
                var carryPercent = _config.GetCVar(OpenDreamCVars.TickCarryOver);
                if (carryPercent > 0 && CurrentTickStart != 0)
                    stopAt = CurrentTickStart + (long)(_gameTiming.TickPeriod.TotalSeconds * carryPercent / 100.0 *
                                                       System.Diagnostics.Stopwatch.Frequency);
                _procScheduler.Process(stopAt);
            }
            _tickLog.Part("dm");

            // As BYOND: after the sleeping procs, before the map goes out; a sleep does not hold the tick
            if (_worldTick != null && Initialized && !WorldInstance.Deleted) {
                using (Profiler.BeginZone("world.Tick", color: (uint)Color.LightPink.ToArgb()))
                    DreamThread.Run(_worldTick, WorldInstance, null).Dispose();
            }

            DreamList.EndTickRemovals();

            if (!Initialized || WorldInstance.Deleted) {
                foreach (var connection in _connections.Values)
                    connection.FlushBatch();
                return;
            }

            using (Profiler.BeginZone("Map Update", color: (uint)Color.LightPink.ToArgb())) {
                UpdateStat();
                if (_dreamMapManager is DreamMapManager maps) {
                    maps.UpdateGrids((float)_gameTiming.TickPeriod.TotalSeconds);
                    var t = Map.GridProbe.Start();
                    maps.UpdateDrifts((float)_gameTiming.TickPeriod.TotalSeconds);
                    Map.GridProbe.Add("drift.update", t);
                }
                _dreamMapManager.UpdateTiles();
            }

            _tickLog.Part("map");

            using (Profiler.BeginZone("ByondApi Thread Syncs & Temp Refs"))
                ByondApi.ByondApi.Update();

            using (Profiler.BeginZone("Disk IO", color: (uint)Color.LightPink.ToArgb()))
                DreamObjectSavefile.FlushAllUpdates();

            // Before PVS reads the sprites
            _atomManager.RegisterPendingAppearances();
            // Eyes that changed level in this tick see the levels below them in this tick's states
            if (_entityManager.EntitySysManager.TryGetEntitySystem<Rendering.VisTurfViewSystem>(out var visTurfView))
                visTurfView.PlaceViewPoints(); // not in the unit test world
            if (_entityManager.EntitySysManager.TryGetEntitySystem<Rendering.ServerClientImagesSystem>(out var clientImages))
                clientImages.Flush();
            _tickLog.Part("misc");
            foreach (var connection in _connections.Values)
                connection.FlushBatch();
            _tickLog.Part("flush");

            WorldInstance.RecordTickUsage(WorldInstance.TickUsage);
            PackMemory();
            _tickLog.Part("pack");
            LastTickEnd = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        if (_tickLog.On) {
            _tickLog.Note("clients", _connections.Count);
            _tickLog.End();
        }

        _stallSampler.TickEnd();
        Profiler.EmitFrameMark();
    }

    /// <summary>Not in full ticks, and less in ticks more than half full</summary>
    private void PackMemory() {
        var time = _config.GetCVar(OpenDreamCVars.MemoryPackTime);
        if (time <= 0 || WorldInstance.TickUsage > 90)
            return;

        if (WorldInstance.TickUsage > 50)
            time /= 4;
        else if (_connections.Count == 0)
            time *= 10;
        MemoryPacker.Work(TimeSpan.FromMicroseconds(time));
    }

    public bool TryGetGlobalProc(string name, [NotNullWhen(true)] out DreamProc? proc) {
        return _objectTree.TryGetGlobalProc(name, out proc);
    }

    public bool LoadJson(string? jsonPath) => LoadJson(jsonPath, out _);

    /// <summary>Full path of the json the world was made from; a hot reload writes the new json there for the next start</summary>
    public string? JsonPath { get; private set; }

    /// <summary>Initial values of the globals as the json gave them (type ids as paths), for hot reload to compare</summary>
    public string?[] GlobalInitialJson { get; private set; } = Array.Empty<string?>();

    public IReadOnlyList<int?> GlobalInitProcs => _globalInitProcs;

    /// <summary>A hot reload replaced procs: the ones kept here are looked up again</summary>
    public void HotReloadRefreshProcs() {
        var tick = WorldInstance.GetProc("Tick");
        _worldTick = tick is DMProc {Bytecode.Length: 0} ? null : tick;
        ImageConstructor = _objectTree.Image.ObjectDefinition.GetProc("New");
        _objectTree.TryGetGlobalProc("image", out ImageFactoryProc!);
    }

    /// <summary>A hot reload added globals: they start as the json gives them, or by their init proc</summary>
    public void HotReloadAddGlobals(List<(string Name, string? InitialJson, int? InitProc)> added, Func<int, DreamValue> value) {
        int start = Globals.Length;
        int count = start + added.Count;
        var globals = Globals;
        Array.Resize(ref globals, count);
        Globals = globals;
        Array.Resize(ref _globalInitProcs, count);
        Array.Resize(ref _globalInitialized, count);
        Array.Resize(ref _globalInitializing, count);
        var initial = GlobalInitialJson;
        Array.Resize(ref initial, count);
        GlobalInitialJson = initial;
        for (int i = 0; i < added.Count; i++) {
            int id = start + i;
            GlobalNames.Add(added[i].Name);
            GlobalInitialJson[id] = added[i].InitialJson;
            _globalInitProcs[id] = added[i].InitProc;
            using var initialValue = value(i);
            SetGlobal(id, initialValue);
            _globalInitialized[id] = added[i].InitProc == null;
        }
    }

    public bool LoadJson(string? jsonPath, out string error) {
        if (string.IsNullOrEmpty(jsonPath)) {
            error = "opendream.json_path is empty: give the path of the compiled .json";
            return false;
        }

        var fullPath = Path.GetFullPath(jsonPath);
        if (!File.Exists(fullPath)) {
            error = $"The compiled json {fullPath} was not found";
            return false;
        }

        DreamCompiledJson? json;
        try {
            json = JsonSerializer.Deserialize<DreamCompiledJson>(File.ReadAllText(fullPath));
        } catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) {
            error = $"The compiled json {fullPath} could not be read: {e.Message}";
            return false;
        }

        if (json == null) {
            error = $"The compiled json {fullPath} could not be read: it holds null";
            return false;
        }

        // Its bytecode would be read with other opcodes
        var runtimeHash = OpcodeVerifier.GetOpcodesHash();
        if (json.Metadata?.Version is not { } jsonHash || !jsonHash.Equals(runtimeHash)) {
            error = $"The compiled json {fullPath} was made by another DMCompiler (opcode hash {json.Metadata?.Version ?? "none"}, " +
                    $"this server {runtimeHash}): compile it again with the DMCompiler of this build";
            return false;
        }

        error = string.Empty;
        JsonPath = fullPath;

        OptionalErrors = json.OptionalErrors;

        var rootPath = Path.GetFullPath(Path.GetDirectoryName(jsonPath)!);
        var resources = json.Resources ?? Array.Empty<string>();
        _dreamResourceManager.Initialize(rootPath, resources, json.Interface);

        _refManager.Initialize();
        MemoryPacker = new(_refManager);
        _objectTree.LoadJson(json);
        try {
            DreamProcNative.SetupNativeProcs(_objectTree);
        } catch (DreamObjectTree.MissingNativeProcException e) {
            error = $"The compiled json {fullPath} has no proc {e.ProcName} that this server needs (made by another " +
                    "DMCompiler): compile it again with the DMCompiler of this build";
            return false;
        }
        ImageConstructor = _objectTree.Image.ObjectDefinition.GetProc("New");
        _objectTree.TryGetGlobalProc("image", out ImageFactoryProc!);

        _dreamMapManager.Initialize();
        WorldInstance = new DreamObjectWorld(_objectTree.World.ObjectDefinition);
        // Null when the game does not override it: an empty Tick() costs nothing
        var tick = WorldInstance.GetProc("Tick");
        _worldTick = tick is DMProc {Bytecode.Length: 0} ? null : tick;

        // world.name not set by the game is the name of the .dme, as in BYOND 516 (PARITY-12). The compiler names
        // the json after the .dme.
        if (WorldInstance.GetVariable("name").TryGetValueAsString(out var worldName) && worldName == "OpenDream World")
            WorldInstance.SetVariable("name", new DreamValue(Path.GetFileNameWithoutExtension(jsonPath)));

        // Call /world/<init>. This is an IMPLEMENTATION DETAIL and non-DMStandard should NOT be run here.
        WorldInstance.InitSpawn(new());

        if (json.Globals is { } jsonGlobals) {
            Globals = new DreamValue[jsonGlobals.GlobalCount];
            GlobalNames = jsonGlobals.Names;
            _globalInitProcs = new int?[jsonGlobals.GlobalCount];
            _globalInitialized = new bool[jsonGlobals.GlobalCount];
            _globalInitializing = new bool[jsonGlobals.GlobalCount];
            GlobalInitialJson = new string?[jsonGlobals.GlobalCount];

            if (jsonGlobals.InitProcs != null) {
                foreach (var (globalId, procId) in jsonGlobals.InitProcs) {
                    _globalInitProcs[globalId] = procId;
                }
            }

            for (int i = 0; i < jsonGlobals.GlobalCount; i++) {
                var globalJson = ((IReadOnlyDictionary<int, object?>) jsonGlobals.Globals).GetValueOrDefault(i, null);
                using var globalValue = _objectTree.GetDreamValueFromJsonElement(globalJson);
                if (globalJson is JsonElement globalElement)
                    GlobalInitialJson[i] = HotReload.JsonValues.Canon(globalElement, json.Types, json.Procs);

                SetGlobal(i, globalValue);
                _globalInitialized[i] = _globalInitProcs[i] == null;
            }
        }

        _dreamMapManager.LoadMaps(json.Maps);
        return true;
    }

    public void WriteWorldLog(string message, LogLevel level = LogLevel.Info, string sawmill = "world.log") {
        using var worldLog = WorldInstance.GetVariable("log");
        if (!worldLog.TryGetValueAsDreamResource(out var logRsc)) {
            logRsc = new ConsoleOutputResource();
            WorldInstance.SetVariableValue("log", new DreamValue(logRsc));
            _sawmill.Log(LogLevel.Error, $"Failed to write to the world log, falling back to console output. Original log message follows: [{LogMessage.LogLevelToName(level)}] world.log: {message}");
        }

        if (logRsc is ConsoleOutputResource consoleOut) { // Output() on ConsoleOutputResource uses LogLevel.Info
            consoleOut.WriteConsole(level, sawmill, message);
        } else {
            logRsc.Output(new DreamValue($"[{LogMessage.LogLevelToName(level)}] {sawmill}: {message}"));

            if (_config.GetCVar(OpenDreamCVars.AlwaysShowExceptions)) {
                Logger.GetSawmill(sawmill).Log(level, message);
            }
        }
    }

    public DreamObject? GetFromClientReference(DreamConnection connection, ClientObjectReference reference) {
        switch (reference.Type) {
            case ClientObjectReference.RefType.Client:
                return connection.Client;
            case ClientObjectReference.RefType.Entity:
                _atomManager.TryGetMovableFromEntity(_entityManager.GetEntity(reference.Entity), out var atom);
                return atom;
            case ClientObjectReference.RefType.Turf:
                _dreamMapManager.TryGetTurfAt((reference.TurfX, reference.TurfY), reference.TurfZ, out var turf);
                return turf;
        }

        return null;
    }

    public ClientObjectReference GetClientReference(DreamObjectAtom atom) {
        if (atom is DreamObjectMovable movable) {
            return new(_entityManager.GetNetEntity(movable.Entity));
        } else if (atom is DreamObjectTurf turf) {
            return new((turf.X, turf.Y), turf.Z);
        } else {
            throw new NotImplementedException($"Cannot create a client reference for {atom}");
        }
    }

    public void HandleException(Exception e, string msg = "", string file = "", int line = 0, bool inWorldError = false) {
        if (string.IsNullOrEmpty(msg)) { // Just print the C# exception if we don't override the message
            msg = e.Message;
        }

        LastDMException = e;
        OnException?.Invoke(this, e);

        if (WorldInstance.Deleted) {
            return;
        }

        // Invoke world.Error()
        var obj = _objectTree.CreateObject<DreamObjectException>(_objectTree.Exception);
        if (e is DMThrowException throwException)
            obj.Name = throwException.Value;
        else
            obj.Name = new DreamValue(e.Message);
        obj.Desc = new DreamValue(msg);
        obj.Line = new DreamValue(line);
        obj.File = new DreamValue(file);
        if (!inWorldError) // if an error occurs in /world/Error(), don't call it again
            WorldInstance.SpawnProc("Error", usr: null, new DreamValue(obj)).Dispose();
        else {
            _sawmill.Error("CRITICAL: An error occurred in /world/Error()");
            WriteWorldLog(msg);
        }

        obj.DecRef();
    }

    public void OptionalException<T>(WarningCode code, string exceptionText) where T : Exception {
        if (OptionalErrors.TryGetValue(code, out var level) && level == ErrorLevel.Error) {
            T exception = (T)Activator.CreateInstance(typeof(T), exceptionText)!;
            throw exception;
        }
    }

    public void SetGlobal(int id, DreamValue value) {
        value.IncRef();
        Globals[id].Dispose();
        Globals[id] = value;

        if ((uint)id < (uint)_globalInitialized.Length)
            _globalInitialized[id] = true;
    }

    public DreamValue GetGlobal(int id) {
        if ((uint)id < (uint)_globalInitProcs.Length &&
            !_globalInitialized[id] &&
            !_globalInitializing[id] &&
            _globalInitProcs[id] is { } initProcId) {
            _globalInitializing[id] = true;

            try {
                using var _ = DreamThread.Run(_objectTree.Procs[initProcId], WorldInstance, null);
                _globalInitialized[id] = true;
            } finally {
                _globalInitializing[id] = false;
            }
        }

        var global = Globals[id];
        global.IncRef();
        return global;
    }
}
