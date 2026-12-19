using System.Diagnostics;
using Robust.Packaging.Utility;

namespace OpenDreamPackageTool;

/// <summary>
/// Packages the client's resources & assemblies in a format ready to be downloaded by connecting clients
/// </summary>
public static class ClientPackaging {
    private static readonly string[] ClientIgnoredResources = {
        "Maps",
        "emotes.xml",
        "Groups",
        "engineCommandPerms.yml",
        "clientCommandPerms.yml"
    };

    private static readonly string[] ClientContentAssemblies = {
        "OpenDreamClient",
        "OpenDreamShared"
    };

    public static void Package(Program.ClientOptions options) {
        Directory.CreateDirectory(options.OutputDir);

        if (!options.SkipBuild)
            WipeBin();

        Build(options);
    }

    private static void WipeBin() {
        Console.WriteLine("Clearing old build artifacts (if any)...");

        if (Directory.Exists("bin"))
            Directory.Delete("bin", true);
    }

    private static void Build(Program.ClientOptions options) {
        Console.WriteLine("Building project...");

        if (!options.SkipBuild) {
            var build = new ProcessStartInfo {
                FileName = "dotnet",
                ArgumentList = {
                    "build",
                    "OpenDreamClient/OpenDreamClient.csproj",
                    "-c", options.BuildConfiguration,
                    "--nologo",
                    "/v:m",
                    "/t:Rebuild",
                    "/p:FullRelease=True",
                    "/m"
                }
            };

            // The official engine in RobustToolbox.Stock (tools/stockengine/stock.py fetch), or env OdRobustDir
            if (options.StockEngine)
                build.ArgumentList.Add("/p:OdStockEngine=true");

            ProcessHelpers.RunCheck(build).Wait();
        }

        DirectoryInfo releaseDir = new DirectoryInfo(Path.Combine(options.OutputDir, "OpenDreamClient"));

        Console.WriteLine(options.StockEngine ? "Packaging client (launcher build)..." : "Packaging client...");
        releaseDir.Create();
        CopyResources(releaseDir.FullName);
        LauncherBuild.ApplyResourceVariants(releaseDir.FullName, options.StockEngine);
        CopyContentAssemblies(Path.Combine(releaseDir.FullName, "Assemblies"),
            options.StockEngine ? "Content.Client.Stock" : "Content.Client");
    }

    private static void CopyResources(string dest) {
        var ignoreSet = Program.SharedIgnoredResources.Union(ClientIgnoredResources).ToArray();

        Program.CopyDirectory("Resources", dest, ignoreSet);
    }

    private static void CopyContentAssemblies(string dest, string binDir) {
        List<string> files = new();
        string sourceDir = Path.Combine("bin", binDir);
        string[] baseAssemblies = ClientContentAssemblies;

        // Include content assemblies.
        foreach (var assembly in baseAssemblies) {
            files.Add(assembly + ".dll");

            // If PDB available, include it as well.
            var pdbPath = assembly + ".pdb";
            if (File.Exists(Path.Combine(sourceDir, pdbPath)))
                files.Add(pdbPath);
        }

        // Create assemblies dir if necessary.
        Directory.CreateDirectory(dest);

        foreach (var file in files) {
            File.Copy(Path.Combine(sourceDir, file), Path.Combine(dest, file));
        }
    }
}
