namespace SdJwt.Net.Wallet.Formats;

/// <summary>
/// Compares credential format identifiers, treating the legacy SD-JWT VC identifier as an alias of the current one
/// so that credentials stored before the rename remain usable.
/// </summary>
internal static class SdJwtVcFormatIds
{
    /// <summary>
    /// Determines whether two format identifiers name the same credential format.
    /// </summary>
    public static bool AreEquivalent(string? left, string? right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gets the other SD-JWT VC format identifier, or null when the format is not SD-JWT VC.
    /// </summary>
    public static string? GetAlias(string? formatId)
    {
        if (string.Equals(formatId, SdJwtConstants.SdJwtVcTypeName, StringComparison.OrdinalIgnoreCase))
        {
            return SdJwtConstants.SdJwtVcLegacyTypeName;
        }

        return IsLegacy(formatId) ? SdJwtConstants.SdJwtVcTypeName : null;
    }

    private static string? Normalize(string? formatId) => IsLegacy(formatId) ? SdJwtConstants.SdJwtVcTypeName : formatId;

    private static bool IsLegacy(string? formatId) =>
        string.Equals(formatId, SdJwtConstants.SdJwtVcLegacyTypeName, StringComparison.OrdinalIgnoreCase);
}
