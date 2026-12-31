using System.Text.Json.Serialization;

namespace SdJwt.Net.Oid4Vp.Models.Dcql.Formats;

/// <summary>
/// Format-specific metadata for <c>dc+sd-jwt</c> credential queries per OID4VP 1.0 Section 7.
/// Constrains which SD-JWT VC types are accepted.
/// </summary>
public class SdJwtVcMeta : IDcqlMeta
{
    /// <summary>
    /// Gets or sets the accepted verifiable credential type URLs.
    /// REQUIRED. Array of acceptable <c>vct</c> values. The wallet MUST present a credential
    /// whose <c>vct</c> claim matches one of these values.
    /// </summary>
    [JsonPropertyName("vct_values")]
#if NET6_0_OR_GREATER
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
#endif
    public string[]? VctValues
    {
        get; set;
    }

    /// <summary>
    /// Determines whether a credential is of one of the accepted types. SD-JWT VC treats a credential as being of
    /// the type in <c>vct</c> and of every type in <c>aka_vcts</c>.
    /// </summary>
    /// <param name="vct">The <c>vct</c> value of the verified credential.</param>
    /// <param name="akaVcts">The <c>aka_vcts</c> values of the verified credential, if any.</param>
    /// <returns><see langword="true"/> if any type of the credential is accepted.</returns>
    public bool MatchesType(string? vct, IEnumerable<string>? akaVcts = null)
    {
        return VctValues != null &&
            (VctValues.Contains(vct, StringComparer.Ordinal) ||
             akaVcts?.Any(type => VctValues.Contains(type, StringComparer.Ordinal)) == true);
    }
}
