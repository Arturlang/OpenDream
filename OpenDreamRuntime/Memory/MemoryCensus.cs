using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Rendering;
using OpenDreamRuntime.Resources;
using Robust.Server;
using Dependency = Robust.Shared.IoC.DependencyAttribute;

namespace OpenDreamRuntime.Memory;

/// <summary>
/// What the server's memory goes to, for the od_memory procs (DMStandard/Types/OdMemory.dm). Each type counts its live
/// objects as they come and go (<see cref="TreeEntry.LiveCount"/>), so only <see cref="MeasureSizes"/> reads them all.
/// </summary>
public sealed partial class MemoryCensus {
    [Dependency] private DreamObjectTree _tree = default!;
    [Dependency] private DreamRefManager _refs = default!;
    [Dependency] private DreamManager _dream = default!;
    [Dependency] private DreamResourceManager _resources = default!;
    [Dependency] private ProcScheduler _scheduler = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IEntitySystemManager _systems = default!;

    private const int MaxMarks = 100;
    private const double Kb = 1024, Mb = 1024 * 1024;

    private static readonly DateTime ProcessStart = Process.GetCurrentProcess().StartTime;

    private sealed record Mark(string Name, long Made, int[] Types, Dictionary<DreamProc, (int Sleeping, int Spawned)> Procs,
        MemoryTable Now, MemoryTable Totals) {
        /// <summary>Lists per holder, if requested when the mark was made</summary>
        public Dictionary<ListOrigin, int>? Holders;
        /// <summary>Lists per creator, if tracking was on</summary>
        public Dictionary<ListOrigin, int>? Makers;
        public ListMakers? MakersFrom;
    }

    private readonly List<Mark> _marks = new();
    // Marks are of one world's types
    private TreeEntry? _marksRoot;

    /// <summary>The process and the machine: name, number</summary>
    public MemoryTable Now() {
        var process = ProcessMemory.Read();
        var gc = GC.GetGCMemoryInfo(GCKind.Any);
        var table = new MemoryTable("name", "value");
        table.Add("working_set_mb", process.WorkingSet / Mb);
        table.Add("private_mb", process.Private / Mb);
        table.Add("heap_mb", GC.GetTotalMemory(false) / Mb);
        table.Add("heap_committed_mb", gc.TotalCommittedBytes / Mb);
        table.Add("gc0", GC.CollectionCount(0));
        table.Add("gc1", GC.CollectionCount(1));
        table.Add("gc2", GC.CollectionCount(2));
        table.Add("gc_pause_ms", GC.GetTotalPauseDuration().TotalMilliseconds);
        table.Add("gc_last_pause_ms", gc.PauseDurations.Length > 0 ? gc.PauseDurations[0].TotalMilliseconds : 0);
        table.Add("machine_free_mb", process.MachineFree / Mb);
        table.Add("machine_total_mb", MachineMemory.TotalBytes() / Mb);
        table.Add("uptime", (DateTime.Now - ProcessStart).TotalSeconds);
        return table;
    }

    /// <summary>What exists now: name, count</summary>
    public MemoryTable Totals() {
        var table = new MemoryTable("name", "value");
        int Count(RefType type) => _refs.GetCountOf(type);

        table.Add("datums", Count(RefType.DreamObjectDatum));
        table.Add("mobs", Count(RefType.DreamObjectMob));
        table.Add("movables", Count(RefType.DreamObjectMovable));
        table.Add("turfs", Count(RefType.DreamObjectTurf));
        table.Add("areas", Count(RefType.DreamObjectArea));
        table.Add("images", Count(RefType.DreamObjectImage));
        table.Add("filters", Count(RefType.DreamObjectFilter));
        table.Add("lists", Count(RefType.DreamObjectList));
        table.Add("alists", Count(RefType.DreamObjectAssocList));
        table.Add("other_lists", Count(RefType.DreamObjectSpecialList) + Count(RefType.DreamObjectListArgs));
        var objects = _refs.TotalCount;
        table.Add("others", objects - table.Rows.Sum(row => (int)row[1]!));
        table.Add("objects", objects);
        table.Add("entities", _entities.EntityCount);
        table.Add("appearances", _systems.TryGetEntitySystem<ServerAppearanceSystem>(out var appearances) ? appearances.RegisteredCount : 0);
        table.Add("table_strings", _tree.Strings.Count);

        int files = 0, made = 0;
        long fileBytes = 0, madeBytes = 0, pixelBytes = 0;
        foreach (var resource in _resources.Resources) {
            var (data, pixels) = resource.HeldBytes;
            pixelBytes += pixels;
            if (resource.FilePath != null) {
                files++;
                fileBytes += data;
            } else {
                made++;
                madeBytes += data;
            }
        }

        table.Add("files", files);
        table.Add("files_kb", fileBytes / Kb);
        table.Add("made_files", made);
        table.Add("made_files_kb", madeBytes / Kb);
        table.Add("pixels_kb", pixelBytes / Kb);

        var waiting = _scheduler.CountWaiting();
        table.Add("sleeping", waiting.Values.Sum(count => count.Sleeping));
        table.Add("spawned", waiting.Values.Sum(count => count.Spawned));
        table.Add("clients", _dream.Clients.Count);
        return table;
    }

    /// <summary>
    /// If a type is in the filter: a path (it and its subtypes), any other text (anywhere in the path), or null (all)
    /// </summary>
    public static bool Matches(string path, string? prefix) {
        if (string.IsNullOrEmpty(prefix))
            return true;
        if (prefix[0] != '/')
            return path.Contains(prefix, StringComparison.OrdinalIgnoreCase);

        prefix = prefix.TrimEnd('/');
        return path.StartsWith(prefix, StringComparison.Ordinal) &&
               (path.Length == prefix.Length || path[prefix.Length] == '/');
    }

    public sealed class TypeCounts {
        public required MemoryTable Rows;
        /// <summary>Objects and types in the filter, those past the top ones too</summary>
        public int Objects, Types;
        /// <summary>Items of all lists; -1 if sizes were not asked for</summary>
        public long ListItems = -1;
    }

    public TypeCounts Types(string? prefix, int top, bool sizes) {
        // Before the rows are made
        var measured = sizes ? MeasureSizes() : null;
        var types = _tree.Types.Where(type => type.LiveCount != 0 && Matches(type.Path, prefix)).ToList();
        var result = new TypeCounts {
            Rows = sizes ? new("type", "count", "kb", "lists_kb") : new("type", "count"),
            Objects = types.Sum(type => type.LiveCount),
            Types = types.Count
        };

        if (measured == null) {
            foreach (var type in types.OrderByDescending(type => type.LiveCount).ThenBy(type => type.Path, StringComparer.Ordinal).Take(top))
                result.Rows.Add(type, type.LiveCount);
        } else {
            result.ListItems = measured.ListItems;
            foreach (var type in types.OrderByDescending(type => measured.Own[type.Id] + measured.Lists[type.Id])
                         .ThenBy(type => type.Path, StringComparer.Ordinal).Take(top))
                result.Rows.Add(type, type.LiveCount, measured.Own[type.Id] / Kb, measured.Lists[type.Id] / Kb);
        }

        return result;
    }

    /// <summary>Bytes by type id</summary>
    public sealed class Sizes(int types) {
        /// <summary>The objects with their var arrays, and the items of a list</summary>
        public readonly long[] Own = new long[types];
        /// <summary>Plain lists that only a var of the object holds</summary>
        public readonly long[] Lists = new long[types];
        public readonly int[] Counts = new int[types];
        public long ListItems;

        internal void Add(Sizes other) {
            for (var i = 0; i < Own.Length; i++) {
                Own[i] += other.Own[i];
                Lists[i] += other.Lists[i];
                Counts[i] += other.Counts[i];
            }

            ListItems += other.ListItems;
        }
    }

    /// <summary>Reads every object. The other threads only read too: the calling one waits, so nothing changes.</summary>
    public Sizes MeasureSizes() {
        var typeCount = _tree.Types.Length;
        var total = new Sizes(typeCount);
        _refs.ReadAllParallel(Math.Min(Environment.ProcessorCount, 8), () => new Sizes(typeCount), static (sizes, obj) => {
            var id = obj.ObjectDefinition.TreeEntry.Id;
            var (vars, lists) = obj.MeasureVars();
            var own = InstanceBytes(obj.GetType()) + vars;
            var (items, storage) = obj switch {
                DreamList list => list.MeasureStorage(),
                DreamAssocList list => list.MeasureStorage(),
                _ => (0, 0L)
            };

            sizes.Own[id] += own + storage;
            sizes.Lists[id] += lists;
            sizes.Counts[id]++;
            sizes.ListItems += items;
        }, total.Add);
        return total;
    }

    private static readonly ConcurrentDictionary<Type, int> InstanceSizes = new();

    /// <summary>What an object of this C# class takes without anything it points at</summary>
    private static int InstanceBytes(Type type) {
        return InstanceSizes.GetOrAdd(type, static type => {
            // The first one can also allocate for the class itself
            RuntimeHelpers.GetUninitializedObject(type);
            var before = GC.GetAllocatedBytesForCurrentThread();
            RuntimeHelpers.GetUninitializedObject(type);
            return (int)(GC.GetAllocatedBytesForCurrentThread() - before);
        });
    }

    /// <param name="lists">Also count lists by holder, which reads every object</param>
    public void SetMark(string name, bool lists = false) {
        DropOldWorld();
        _marks.RemoveAll(mark => mark.Name == name);
        if (_marks.Count >= MaxMarks)
            _marks.RemoveAt(0);

        var types = Array.ConvertAll(_tree.Types, type => type.LiveCount);
        var mark = new Mark(name, Stopwatch.GetTimestamp(), types, _scheduler.CountWaiting(), Now(), Totals());
        if (lists)
            mark.Holders = CountHolders(out _).ToDictionary(row => row.Key, row => row.Value.Count);
        if (_refs.ListMakers is { } makers) {
            mark.Makers = CountMakers(makers);
            mark.MakersFrom = makers;
        }

        _marks.Add(mark);
    }

    private Mark? FindMark(string name) {
        DropOldWorld();
        return _marks.Find(mark => mark.Name == name);
    }

    public bool RemoveMark(string name) => _marks.RemoveAll(mark => mark.Name == name) > 0;

    /// <summary>Name, seconds since it was made; oldest first</summary>
    public MemoryTable Marks() {
        DropOldWorld();
        var table = new MemoryTable("name", "age");
        foreach (var mark in _marks)
            table.Add(mark.Name, Stopwatch.GetElapsedTime(mark.Made).TotalSeconds);
        return table;
    }

    private void DropOldWorld() {
        var root = _tree.Types.Length > 0 ? _tree.Types[0] : null;
        if (_marksRoot != root)
            _marks.Clear();
        _marksRoot = root;
    }

    public sealed record Growth(double Age, MemoryTable Types, MemoryTable Procs, MemoryTable Totals);

    /// <summary>What changed since a mark, biggest growth first; null if there is none by that name</summary>
    public Growth? GrowthSince(string name, string? prefix, int top) {
        if (FindMark(name) is not { } mark)
            return null;

        var types = new List<(TreeEntry Type, int Now, int Then)>();
        foreach (var type in _tree.Types) {
            // A hot reload can add types
            var then = type.Id < mark.Types.Length ? mark.Types[type.Id] : 0;
            if (type.LiveCount != then && Matches(type.Path, prefix))
                types.Add((type, type.LiveCount, then));
        }

        var typeTable = new MemoryTable("type", "change", "now", "then");
        foreach (var (type, now, then) in types.OrderByDescending(row => row.Now - row.Then).ThenBy(row => row.Type.Path, StringComparer.Ordinal).Take(top))
            typeTable.Add(type, now - then, now, then);

        var procs = new List<(DreamProc Proc, int Now, int Then)>();
        var waiting = _scheduler.CountWaiting();
        foreach (var proc in waiting.Keys.Union(mark.Procs.Keys)) {
            var (sleeping, spawned) = waiting.GetValueOrDefault(proc);
            var (sleepingThen, spawnedThen) = mark.Procs.GetValueOrDefault(proc);
            if (sleeping + spawned != sleepingThen + spawnedThen)
                procs.Add((proc, sleeping + spawned, sleepingThen + spawnedThen));
        }

        var procTable = new MemoryTable("proc", "change", "now", "then");
        foreach (var (proc, now, then) in procs.OrderByDescending(row => row.Now - row.Then).Take(top))
            procTable.Add(proc, now - then, now, then);

        var totals = new MemoryTable("name", "change", "now", "then");
        AddChanges(totals, Now(), mark.Now);
        AddChanges(totals, Totals(), mark.Totals);
        return new Growth(Stopwatch.GetElapsedTime(mark.Made).TotalSeconds, typeTable, procTable, totals);
    }

    private static void AddChanges(MemoryTable into, MemoryTable now, MemoryTable then) {
        for (var i = 0; i < now.Rows.Count; i++) {
            var after = Convert.ToDouble(now.Rows[i][1]);
            var before = Convert.ToDouble(then.Rows[i][1]);
            into.Add(now.Rows[i][0], after - before, after, before);
        }
    }

    public MemoryTable SleepingProcs(int top, out int sleeping, out int spawned) {
        var waiting = _scheduler.CountWaiting();
        sleeping = waiting.Values.Sum(count => count.Sleeping);
        spawned = waiting.Values.Sum(count => count.Spawned);
        var table = new MemoryTable("proc", "sleeping", "spawned");
        foreach (var (proc, count) in waiting.OrderByDescending(row => row.Value.Sleeping + row.Value.Spawned).Take(top))
            table.Add(proc, count.Sleeping, count.Spawned);
        return table;
    }

    /// <summary>The numbers of <see cref="DMProc.StartProfile"/></summary>
    public MemoryTable ProcTimes(int top, out double totalMs) {
        var table = new MemoryTable("proc", "self_ms", "calls", "average_ms");
        totalMs = 0;
        foreach (var proc in DMProc.ProfiledProcs.OrderByDescending(proc => proc.ProfileTicks)) {
            var ms = proc.ProfileTicks * 1000.0 / Stopwatch.Frequency;
            totalMs += ms;
            table.Add(proc, ms, proc.ProfileResumes, ms / Math.Max(proc.ProfileResumes, 1));
        }

        if (top < table.Rows.Count)
            table.Rows.RemoveRange(top, table.Rows.Count - top);
        return table;
    }

    /// <summary>Adds everything to a text file. False if it can't be written.</summary>
    public bool WriteReport(string path, bool sizes, int top) {
        var started = Stopwatch.GetTimestamp();
        var text = new StringBuilder();
        void Part(string title, MemoryTable table) {
            text.Append("\n== ").Append(title).Append('\n');
            table.AppendText(text);
        }

        var types = Types(null, top, sizes);
        text.Append($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n");
        Part("memory", Now());
        AppendHeap(text);
        Part("totals", Totals());
        Part($"types ({types.Objects} objects of {types.Types} types)", types.Rows);
        if (sizes) {
            AppendLists(text, top);
            Part("lists by holder", ListHolders(null, top, null)!.Rows);
        }

        if (ListMakersOn)
            Part($"lists by maker ({ListMakersSeconds:0} s)", ListsByMaker(null, top, null)!.Rows);
        Part("sleeping procs", SleepingProcs(top, out _, out _));
        if (DMProc.ProfiledProcs.Count > 0)
            Part($"proc times ({DMProc.ProfileElapsed.TotalSeconds:0} s)", ProcTimes(top, out _));
        Part("clients", ClientStats());
        foreach (var mark in _marks.ToArray()) {
            if (GrowthSince(mark.Name, null, top) is not { } growth)
                continue;

            Part($"totals since {mark.Name} ({growth.Age:0} s)", growth.Totals);
            Part($"types since {mark.Name}", growth.Types);
            Part($"sleeping procs since {mark.Name}", growth.Procs);
        }

        text.Append($"\nmade in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms\n\n");
        try {
            if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);
            File.AppendAllText(path, text.ToString());
            return true;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            Logger.GetSawmill("opendream.memory").Error($"Could not write the memory report {path}: {e.Message}");
            return false;
        }
    }
}
