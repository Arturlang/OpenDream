using System;

namespace OpenDreamShared.Dream;

/// <summary>
/// Appearance vars that don't affect drawing. Atoms and images have their own, so this is only set on appearances
/// copied from one. Not sent to clients.
/// </summary>
[Serializable]
public sealed record UndrawnVars(bool Density, float Luminosity, float InfraLuminosity, string? Gender, string? Suffix, string? Text, string? ScreenLoc) {
    /// <summary>The defaults, for an appearance made from an icon, text or nothing</summary>
    public static readonly UndrawnVars Default = new(false, 0, 0, "neuter", null, null, null);
}
