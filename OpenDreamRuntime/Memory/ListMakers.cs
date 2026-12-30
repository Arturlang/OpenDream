using System.Diagnostics;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.Memory;

/// <summary>
/// Tracks which line of DM code created each list, for od_memory_list_makers(). Only allocated while tracking is on.
/// Stored in a side table so DreamList doesn't get bigger.
/// </summary>
public sealed class ListMakers {
    /// <summary>Site ids for lists created before tracking started, and outside any DM proc</summary>
    public const int Before = 0, Engine = 1;

    public readonly long Started = Stopwatch.GetTimestamp();

    // Site ids, indexed by ref id
    private int[] _lists = [], _alists = [];
    private readonly Dictionary<(DMProc Proc, int Pc), int> _siteIds = new();
    private readonly List<(DMProc? Proc, int Pc)> _sites = [default, default];

    public int SiteCount => _sites.Count;

    /// <summary>Records the current proc as the creator of a new list</summary>
    public void Note(RefType type, int id) {
        ref var sites = ref type == RefType.DreamObjectList ? ref _lists : ref _alists;
        if (id >= sites.Length)
            Array.Resize(ref sites, Math.Max(id + 1, Math.Max(sites.Length * 2, 1024)));
        sites[id] = CurrentSite();
    }

    private int CurrentSite() {
        foreach (var thread in DreamThread.ExecutingHere) {
            if (thread.InnermostDMState is not { Proc: { } proc } state)
                continue;

            var key = (proc, state.ProgramCounter);
            if (!_siteIds.TryGetValue(key, out var site)) {
                site = _sites.Count;
                _sites.Add(key);
                _siteIds.Add(key, site);
            }

            return site;
        }

        return Engine;
    }

    public int SiteOf(RefType type, int id) {
        var sites = type == RefType.DreamObjectList ? _lists : _alists;
        return id < sites.Length ? sites[id] : Before;
    }

    /// <summary>Source location of a site. Proc is null for <see cref="Before"/> and <see cref="Engine"/>.</summary>
    public (DMProc? Proc, string File, int Line) Source(int site) {
        var (proc, pc) = _sites[site];
        if (proc == null)
            return (null, string.Empty, 0);

        // The program counter has already advanced past the opcode
        var (file, line) = proc.GetSourceAtOffset(pc - 1);
        return (proc, file, line);
    }
}
