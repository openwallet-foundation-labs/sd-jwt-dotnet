namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Compares request URIs after RFC 3986 syntax and scheme normalization. Scheme and host are
/// case-insensitive; path and query are case-sensitive.
/// </summary>
internal static class HttpTargetUri
{
    /// <summary>
    /// Compares two URIs without query and fragment, as RFC 9449 Section 4.3 requires for <c>htu</c>.
    /// </summary>
    internal static bool MatchesIgnoringQuery(string? left, string? right)
        => Matches(left, right, UriComponents.SchemeAndServer | UriComponents.Path);

    /// <summary>
    /// Compares two URIs including the query. The fragment is never sent to a server and is ignored.
    /// </summary>
    internal static bool MatchesIncludingQuery(string? left, string? right)
        => Matches(left, right, UriComponents.SchemeAndServer | UriComponents.PathAndQuery);

    private static bool Matches(string? left, string? right, UriComponents components)
    {
        if (!TryParse(left, out var leftUri) || !TryParse(right, out var rightUri))
        {
            return false;
        }

        return string.Equals(
            leftUri.GetComponents(components, UriFormat.UriEscaped),
            rightUri.GetComponents(components, UriFormat.UriEscaped),
            StringComparison.Ordinal);
    }

    private static bool TryParse(string? value, out Uri uri)
    {
        // A rooted path parses as an absolute file URI on Unix, so the HTTP schemes are checked explicitly.
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed) &&
            (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp))
        {
            uri = parsed;
            return true;
        }

        uri = null!;
        return false;
    }
}
