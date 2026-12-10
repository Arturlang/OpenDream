using System.Web;

namespace OpenDreamClient.Interface.Controls;

/// <summary>The query of an icon URL in a page: [0x...]?state=..&amp;dir=..&amp;movement=..&amp;frame=..</summary>
public static class BrowserIconUrl {
    /// <summary>
    /// The state= of an icon URL. In a query '+' is a space, but TGUI puts the state name in the URL as it is
    /// (LOG-4: "syndbox+l" was not found). The name the icon has wins.
    /// </summary>
    public static string? State(string query, Func<string, bool> hasState) {
        var decoded = HttpUtility.ParseQueryString(query).Get("state");
        if (decoded == null || hasState(decoded))
            return decoded;

        foreach (var part in query.TrimStart('?').Split('&')) {
            if (!part.StartsWith("state=", StringComparison.Ordinal))
                continue;

            var raw = Uri.UnescapeDataString(part.Substring(6));
            return hasState(raw) ? raw : decoded;
        }

        return decoded;
    }
}
