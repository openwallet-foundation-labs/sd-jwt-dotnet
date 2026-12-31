namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Decides whether a granted resource covers a requested one. The grant <c>*</c> covers everything. A grant
/// that ends in <c>/</c> or <c>/*</c> covers everything below that prefix. Any other grant covers only itself.
/// </summary>
public static class ResourceScope
{
    private static readonly string[] EscapeSequences = ["..", "\\", "%2e", "%2f", "%5c", "%25"];

    /// <summary>
    /// Checks a requested resource against a grant. Case must match.
    /// </summary>
    /// <param name="granted">Granted resource. Null means the grant is not limited to a resource.</param>
    /// <param name="requested">Requested resource. Null means the request is not limited to a resource.</param>
    /// <returns>True when the grant covers the request.</returns>
    public static bool Covers(string? granted, string? requested)
    {
        if (granted == null || string.Equals(granted, requested, StringComparison.Ordinal))
        {
            return true;
        }

        if (requested == null)
        {
            return false;
        }

        if (granted == "*")
        {
            return true;
        }

        // A path that could leave the prefix once it is resolved or decoded is not covered by the prefix.
        var prefix = granted.EndsWith("/*", StringComparison.Ordinal) ? granted[..^1] : granted;
        return prefix.EndsWith('/') &&
            requested.StartsWith(prefix, StringComparison.Ordinal) &&
            !MayLeavePrefix(requested);
    }

    /// <summary>
    /// Whether a resource has a part that can point outside its prefix once it is resolved or decoded.
    /// </summary>
    internal static bool MayLeavePrefix(string resource)
        => EscapeSequences.Any(s => resource.Contains(s, StringComparison.OrdinalIgnoreCase));
}
