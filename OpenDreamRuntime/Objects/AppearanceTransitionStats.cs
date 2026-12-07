using OpenDreamShared.Dream;

namespace OpenDreamRuntime.Objects;

/// <summary>
/// Measurement for a possible appearance transition cache (PERF-9 lead A), off unless env
/// OPENDREAM_TRANSITION_STATS=1: how many atom var sets that change the appearance come from an equal appearance with
/// the same var and value as a set seen before (such a set could take its result from a table). Read with
/// __od_gc_stats() items 9 (sets) and 10 (seen before). No behaviour change.
/// </summary>
public static class AppearanceTransitionStats {
    public static readonly bool Enabled = Environment.GetEnvironmentVariable("OPENDREAM_TRANSITION_STATS") == "1";

    public static long Sets, SeenBefore;

    private static readonly HashSet<(int Source, string Var, DreamValue Value)> Seen = new();

    public static void Count(ImmutableAppearance source, string varName, DreamValue value) {
        Sets++;
        // The content hash: equal appearances of different atoms are one registered appearance, so one table
        if (!Seen.Add((source.GetHashCode(), varName, value)))
            SeenBefore++;
        if (Seen.Count > 2_000_000)
            Seen.Clear();
    }
}
