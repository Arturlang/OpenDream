using System.Diagnostics;
using System.Globalization;
using System.IO;
using OpenDreamRuntime.Memory;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using DreamValueTypeFlag = OpenDreamRuntime.DreamValue.DreamValueTypeFlag;

namespace OpenDreamRuntime.Procs.Native;

/// <summary>The od_memory procs: see DMStandard/Types/OdMemory.dm</summary>
internal static class DreamProcNativeMemory {
    private static MemoryCensus Census => IoCManager.Resolve<MemoryCensus>();

    private static DreamValue Elapsed(long started) => new((float)Stopwatch.GetElapsedTime(started).TotalMilliseconds);

    private static void Set(DreamList list, string name, DreamValue value) => list.SetValue(new DreamValue(name), value);

    /// <summary>The outer list then holds the only reference</summary>
    private static void SetList(DreamList list, string name, DreamList value) {
        Set(list, name, new DreamValue(value));
        value.DecRef();
    }

    /// <summary>Admin tools can pass numbers as text</summary>
    private static bool TryGetNumber(DreamValue value, out float number) {
        if (value.TryGetValueAsFloat(out number))
            return true;

        return value.TryGetValueAsString(out var text) &&
               float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    private static int Top(NativeProc.Bundle bundle, int position, int defaultTop = 50) {
        var value = bundle.GetArgument(position, "Top");
        int top;
        if (TryGetNumber(value, out var number))
            top = (int)number;
        else
            top = value.IsNull ? 0 : defaultTop;

        return top > 0 ? top : int.MaxValue;
    }

    private static bool Flag(NativeProc.Bundle bundle, int position, string name) {
        var value = bundle.GetArgument(position, name);
        return TryGetNumber(value, out var number) ? number != 0 : value.IsTruthy();
    }

    /// <summary>A path or a text</summary>
    private static string? Prefix(NativeProc.Bundle bundle, int position) {
        var value = bundle.GetArgument(position, "Prefix");
        if (value.TryGetValueAsType(out var type))
            return type.Path;
        return value.TryGetValueAsString(out var text) ? text : null;
    }

    [DreamProc("od_memory")]
    public static DreamValue NativeProc_od_memory(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return new DreamValue(Census.Now().ToDreamAssoc(bundle.ObjectTree));
    }

    [DreamProc("od_memory_totals")]
    public static DreamValue NativeProc_od_memory_totals(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return new DreamValue(Census.Totals().ToDreamAssoc(bundle.ObjectTree));
    }

    [DreamProc("od_memory_types")]
    [DreamProcParameter("Prefix", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamType)]
    [DreamProcParameter("Top", Type = DreamValueTypeFlag.Float, DefaultValue = 50)]
    [DreamProcParameter("Sizes", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_od_memory_types(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var started = Stopwatch.GetTimestamp();
        var types = Census.Types(Prefix(bundle, 0), Top(bundle, 1), Flag(bundle, 2, "Sizes"));
        var result = bundle.ObjectTree.CreateList();
        Set(result, "objects", new DreamValue(types.Objects));
        Set(result, "types", new DreamValue(types.Types));
        if (types.ListItems >= 0)
            Set(result, "list_items", new DreamValue((float)types.ListItems));
        SetList(result, "rows", types.Rows.ToDreamList(bundle.ObjectTree));
        Set(result, "ms", Elapsed(started));
        return new DreamValue(result);
    }

    private static string? Name(NativeProc.Bundle bundle) =>
        bundle.GetArgument(0, "Name").TryGetValueAsString(out var name) ? name : null;

    [DreamProc("od_memory_mark")]
    [DreamProcParameter("Name", Type = DreamValueTypeFlag.String, DefaultValue = "mark")]
    [DreamProcParameter("Lists", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_od_memory_mark(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var started = Stopwatch.GetTimestamp();
        if (Name(bundle) is not { } name)
            throw new DMException("od_memory_mark(): Name must be text");

        Census.SetMark(name, Flag(bundle, 1, "Lists"));
        return Elapsed(started);
    }

    [DreamProc("od_memory_unmark")]
    [DreamProcParameter("Name", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_od_memory_unmark(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return Name(bundle) is { } name && Census.RemoveMark(name) ? DreamValue.True : DreamValue.False;
    }

    [DreamProc("od_memory_marks")]
    public static DreamValue NativeProc_od_memory_marks(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return new DreamValue(Census.Marks().ToDreamAssoc(bundle.ObjectTree));
    }

    [DreamProc("od_memory_growth")]
    [DreamProcParameter("Name", Type = DreamValueTypeFlag.String, DefaultValue = "mark")]
    [DreamProcParameter("Prefix", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamType)]
    [DreamProcParameter("Top", Type = DreamValueTypeFlag.Float, DefaultValue = 50)]
    public static DreamValue NativeProc_od_memory_growth(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var started = Stopwatch.GetTimestamp();
        if (Name(bundle) is not { } name || Census.GrowthSince(name, Prefix(bundle, 1), Top(bundle, 2)) is not { } growth)
            return DreamValue.Null;

        var result = bundle.ObjectTree.CreateList();
        Set(result, "age", new DreamValue((float)growth.Age));
        SetList(result, "rows", growth.Types.ToDreamList(bundle.ObjectTree));
        SetList(result, "procs", growth.Procs.ToDreamList(bundle.ObjectTree));
        SetList(result, "totals", growth.Totals.ToDreamList(bundle.ObjectTree));
        Set(result, "ms", Elapsed(started));
        return new DreamValue(result);
    }

    private static string? Since(NativeProc.Bundle bundle, int position) {
        var value = bundle.GetArgument(position, "Since");
        if (value.IsNull)
            return null;
        return value.TryGetValueAsString(out var name) ? name : throw new DMException("Since must be the name of a mark");
    }

    private static DreamList CountsToList(NativeProc.Bundle bundle, MemoryCensus.ListCounts counts) {
        var result = bundle.ObjectTree.CreateList();
        Set(result, "lists", new DreamValue(counts.Lists));
        Set(result, "items", new DreamValue((float)counts.Items));
        Set(result, "kb", new DreamValue((float)(counts.Bytes / 1024.0)));
        if (counts.Age is { } age)
            Set(result, "age", new DreamValue((float)age));
        SetList(result, "rows", counts.Rows.ToDreamList(bundle.ObjectTree));
        return result;
    }

    [DreamProc("od_memory_list_holders")]
    [DreamProcParameter("Prefix", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamType)]
    [DreamProcParameter("Top", Type = DreamValueTypeFlag.Float, DefaultValue = 50)]
    [DreamProcParameter("Since", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_od_memory_list_holders(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var started = Stopwatch.GetTimestamp();
        if (Census.ListHolders(Prefix(bundle, 0), Top(bundle, 1), Since(bundle, 2)) is not { } counts)
            return DreamValue.Null;

        var result = CountsToList(bundle, counts);
        Set(result, "ms", Elapsed(started));
        return new DreamValue(result);
    }

    [DreamProc("od_memory_list_makers")]
    [DreamProcParameter("Cmd", Type = DreamValueTypeFlag.String, DefaultValue = "get")]
    [DreamProcParameter("Prefix", Type = DreamValueTypeFlag.String | DreamValueTypeFlag.DreamType)]
    [DreamProcParameter("Top", Type = DreamValueTypeFlag.Float, DefaultValue = 50)]
    [DreamProcParameter("Since", Type = DreamValueTypeFlag.String)]
    public static DreamValue NativeProc_od_memory_list_makers(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var started = Stopwatch.GetTimestamp();
        bundle.GetArgument(0, "Cmd").TryGetValueAsString(out var cmd);
        switch (cmd) {
            case "start":
                Census.StartListMakers();
                break;
            case "stop":
                Census.StopListMakers();
                break;
            case "get":
                break;
            default:
                throw new DMException("od_memory_list_makers(): Cmd must be \"start\", \"stop\" or \"get\"");
        }

        if (Census.ListsByMaker(Prefix(bundle, 1), Top(bundle, 2), Since(bundle, 3)) is not { } counts)
            return DreamValue.Null;

        var result = CountsToList(bundle, counts);
        Set(result, "running", Census.ListMakersOn ? DreamValue.True : DreamValue.False);
        Set(result, "seconds", new DreamValue((float)Census.ListMakersSeconds));
        Set(result, "ms", Elapsed(started));
        return new DreamValue(result);
    }

    [DreamProc("od_sleeping_procs")]
    [DreamProcParameter("Top", Type = DreamValueTypeFlag.Float, DefaultValue = 50)]
    public static DreamValue NativeProc_od_sleeping_procs(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var started = Stopwatch.GetTimestamp();
        var rows = Census.SleepingProcs(Top(bundle, 0), out var sleeping, out var spawned);
        var result = bundle.ObjectTree.CreateList();
        Set(result, "sleeping", new DreamValue(sleeping));
        Set(result, "spawned", new DreamValue(spawned));
        SetList(result, "rows", rows.ToDreamList(bundle.ObjectTree));
        Set(result, "ms", Elapsed(started));
        return new DreamValue(result);
    }

    [DreamProc("od_proc_times")]
    [DreamProcParameter("Cmd", Type = DreamValueTypeFlag.String, DefaultValue = "get")]
    [DreamProcParameter("Top", Type = DreamValueTypeFlag.Float, DefaultValue = 50)]
    public static DreamValue NativeProc_od_proc_times(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var started = Stopwatch.GetTimestamp();
        bundle.GetArgument(0, "Cmd").TryGetValueAsString(out var cmd);
        switch (cmd) {
            case "start":
                DMProc.StartProfile();
                break;
            case "stop":
                DMProc.StopProfile();
                break;
            case "get":
                break;
            default:
                throw new DMException("od_proc_times(): Cmd must be \"start\", \"stop\" or \"get\"");
        }

        var rows = Census.ProcTimes(Top(bundle, 1), out var totalMs);
        var result = bundle.ObjectTree.CreateList();
        Set(result, "running", DMProc.ProfileOn ? DreamValue.True : DreamValue.False);
        Set(result, "seconds", new DreamValue((float)DMProc.ProfileElapsed.TotalSeconds));
        Set(result, "total_ms", new DreamValue((float)totalMs));
        SetList(result, "rows", rows.ToDreamList(bundle.ObjectTree));
        Set(result, "ms", Elapsed(started));
        return new DreamValue(result);
    }

    [DreamProc("od_client_stats")]
    public static DreamValue NativeProc_od_client_stats(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        return new DreamValue(Census.ClientStats().ToDreamList(bundle.ObjectTree));
    }

    [DreamProc("od_memory_report")]
    [DreamProcParameter("File", Type = DreamValueTypeFlag.String)]
    [DreamProcParameter("Sizes", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    [DreamProcParameter("Top", Type = DreamValueTypeFlag.Float, DefaultValue = 0)]
    public static DreamValue NativeProc_od_memory_report(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var started = Stopwatch.GetTimestamp();
        if (!bundle.GetArgument(0, "File").TryGetValueAsString(out var file) || file.Length == 0)
            throw new DMException("od_memory_report(): File must be a path");

        var path = Path.Combine(bundle.ResourceManager.RootPath, file);
        var written = Census.WriteReport(path, Flag(bundle, 1, "Sizes"), Top(bundle, 2, 0));
        return written ? Elapsed(started) : DreamValue.Null;
    }
}
