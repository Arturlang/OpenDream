using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace OpenDreamPackageTool;

/// <summary>
/// TGS builds a copy of its OpenDream clone without the .git folder, so the build can't get the version from git.
/// This finds it in the clone and writes it to the copy's VERSION file.
/// </summary>
public static partial class TgsVersion {
    private const string VersionFile = "VERSION";

    public static void Write() {
        if (Path.Exists(".git") || !File.Exists(VersionFile) || !File.ReadAllText(VersionFile).StartsWith("$Format"))
            return;

        var version = FromClone() ?? FromFolder();
        if (version == null) {
            Console.WriteLine("Can't tell the OpenDream version: TGS's clone doesn't match this source");
            return;
        }

        Console.WriteLine($"OpenDream version from TGS: {version}");
        File.WriteAllText(VersionFile, version);
    }

    private static string? FromClone() {
        // Where TGS keeps the clone (Application.cs there)
        var clone = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            "tgstation-server", "OpenDreamRepository", ".git");
        if (!Directory.Exists(clone))
            return null;

        // Another install may have checked out something else in the meantime
        if (Git(clone, "-c", "core.fileMode=false", "diff", "--quiet", "--ignore-submodules=all", "HEAD") == null)
            return null;

        return Git(clone, "describe", "--tags", "--long", "--always", "--abbrev=8", "--match", "v[0-9]*.[0-9]*.[0-9]*");
    }

    /// <summary>The commit from the install folder's name (OpenDream-commit), if it was installed by commit</summary>
    private static string? FromFolder() {
        var here = new DirectoryInfo(Directory.GetCurrentDirectory());
        // On Windows TGS builds through a short symlink
        var source = here.ResolveLinkTarget(true) ?? here;
        var match = InstallFolder().Match(Path.GetFileName(Path.GetDirectoryName(source.FullName)) ?? string.Empty);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex("^OpenDream-([0-9a-f]{40})")]
    private static partial Regex InstallFolder();

    /// <returns>What git printed, or null if it failed or there is no git</returns>
    private static string? Git(string gitDir, params string[] args) {
        var info = new ProcessStartInfo("git") { RedirectStandardOutput = true };
        info.ArgumentList.Add($"--git-dir={gitDir}");
        info.ArgumentList.Add("--work-tree=.");
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        try {
            using var git = Process.Start(info)!;
            var output = git.StandardOutput.ReadToEnd().Trim();
            git.WaitForExit();
            return git.ExitCode == 0 ? output : null;
        } catch (Win32Exception) {
            return null;
        }
    }
}
