using System.Linq;
using System.Text.Json.Serialization;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.HotReload;

public sealed class HotReloadProblem {
    public const string NeedsReboot = "reboot";
    public const string NeedsRebuild = "rebuild";

    [JsonPropertyName("file")] public string File { get; init; } = string.Empty;
    [JsonPropertyName("line")] public int Line { get; init; }
    [JsonPropertyName("message")] public required string Message { get; init; }
    [JsonPropertyName("needs")] public required string Needs { get; init; }

    public override string ToString() => $"{File}:{Line}: {Message} (needs {Needs})";
}

/// <summary>The answer to a hot reload: the body of the debug adapter's "hotreload" response</summary>
public sealed class HotReloadResult {
    public static readonly string[] CountNames = [
        "procs", "procsAdded", "procsRemoved", "verbs", "lines", "types", "vars", "defaults", "resources", "interface"
    ];

    [JsonPropertyName("applied")] public bool Applied { get; set; }
    [JsonPropertyName("counts")] public Dictionary<string, int> Counts { get; } = CountNames.ToDictionary(n => n, _ => 0);
    [JsonPropertyName("problems")] public List<HotReloadProblem> Problems { get; } = new();
    [JsonPropertyName("nextBoot")] public string? NextBoot { get; set; }
    [JsonPropertyName("ms")] public Dictionary<string, long> Ms { get; } = new();

    /// <summary>Procs with other code or other lines now: the debugger's line tables and breakpoints follow</summary>
    [JsonIgnore] public bool CodeChanged { get; set; }

    /// <summary>Old proc, new proc: breakpoints in the old one go to the new one</summary>
    [JsonIgnore] public List<(DMProc Old, DMProc New)> Replaced { get; } = new();

    public void Count(string name, int n = 1) => Counts[name] += n;
}
