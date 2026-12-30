namespace OpenDreamShared;

/// <summary>
/// OpenDream's version info. The build sets Version ("0.13.0", or "0.12.0+112.g3240248b" for a commit after a tag) and
/// Commit (ends with "+" if there were local changes). Both are "unknown" if they couldn't be found.
/// </summary>
public static partial class BuildInfo {
    private const string Unknown = "unknown";

    /// <summary>The version to show to people, or the commit if the version isn't known</summary>
    public static string Name => NameOf(Version, Commit);

    /// <summary>The output of --version</summary>
    public static string Line(string program) => $"{program} {Version} (commit {Commit})";

    public static string NameOf(string version, string commit) {
        if (version != Unknown)
            return version;

        return commit != Unknown ? $"commit {commit}" : "unknown version";
    }
}
