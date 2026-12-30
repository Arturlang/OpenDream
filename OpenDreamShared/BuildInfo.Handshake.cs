namespace OpenDreamShared;

public static partial class BuildInfo {
    /// <summary>Start of the message for an incompatible build. The client stops reconnecting when it sees this.</summary>
    public const string RefusalStart = "This server runs OpenDream ";

    /// <summary>The build info a client sends when it joins</summary>
    /// <param name="types">Hash of the serializer's types. Builds with different hashes are incompatible.</param>
    public static string Handshake(string name, string types) => $"{name}|{types}";

    /// <summary>The version name in a client's handshake, or null if it's missing or invalid</summary>
    public static string? HandshakeName(string? handshake) {
        var end = handshake?.IndexOf('|') ?? -1;
        if (end is < 1 or > 64)
            return null;

        var name = handshake![..end];
        return name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '+' or '-' or ' ') ? name : null;
    }

    /// <summary>Why a client can't join, or null if it can. Clients that don't send their build are allowed in.</summary>
    public static string? Refusal(string serverName, string serverTypes, string? handshake) {
        if (handshake == null || HandshakeName(handshake) is not { } clientName)
            return null;
        if (handshake[(clientName.Length + 1)..] == serverTypes)
            return null;

        if (clientName == serverName)
            return $"{RefusalStart}{serverName}, but your client is a different build of it. You need the same build to join.";

        return $"{RefusalStart}{serverName}, your client is {clientName}. You need the same version as the server to join.";
    }
}
