using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenDreamPackageTool;

/// <summary>
/// The launcher build: client content on the official engine, for the stock SS14 launcher (tools/stockengine).
/// </summary>
public static class LauncherBuild {
    private const string Marker = ".stock";

    /// <summary>The fork id the server tells the launcher, so its content cache is not shared with other forks</summary>
    public const string ForkId = "opendream";

    /// <summary>OdStockEngineVersion in Directory.Build.props: the official engine the launcher build is built on</summary>
    public static string EngineVersion() {
        var props = File.ReadAllText("Directory.Build.props");
        var match = Regex.Match(props, "<OdStockEngineVersion>([^<]+)</OdStockEngineVersion>");
        if (!match.Success)
            throw new InvalidOperationException("No OdStockEngineVersion in Directory.Build.props");

        return match.Groups[1].Value;
    }

    /// <summary>
    /// Resources/**/X.stock.ext is the launcher build's copy of X.ext, for a file the official engine cannot load (a
    /// shader with a blend mode only our engine fork has). In a copied resource folder: for the launcher build each
    /// X.stock.ext replaces X.ext, otherwise the X.stock.ext files are removed.
    /// </summary>
    public static void ApplyResourceVariants(string resourceDir, bool stockEngine) {
        foreach (var variant in Directory.EnumerateFiles(resourceDir, $"*{Marker}.*", SearchOption.AllDirectories).ToList()) {
            var name = Path.GetFileName(variant);
            var cut = name.LastIndexOf(Marker + ".", StringComparison.Ordinal);
            if (cut <= 0)
                continue;

            if (stockEngine) {
                var target = Path.Combine(Path.GetDirectoryName(variant)!, name.Remove(cut, Marker.Length));
                File.Copy(variant, target, true);
                Console.WriteLine($"Launcher build: {Path.GetRelativePath(resourceDir, target)} from {name}");
            }

            File.Delete(variant);
        }
    }

    /// <summary>
    /// build.json beside the server: the status host tells the launcher this engine version and fork id (cvars
    /// build.engine_version and build.fork_id; a --cvar or config value still wins)
    /// </summary>
    public static void WriteServerBuildJson(string serverDir) {
        var json = JsonSerializer.Serialize(new Dictionary<string, string> {
            ["engine_version"] = EngineVersion(),
            ["fork_id"] = ForkId,
            ["version"] = ""
        }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(serverDir, "build.json"), json);
        Console.WriteLine($"build.json: engine {EngineVersion()}, fork {ForkId}");
    }
}
