using System.Text.Json.Serialization;

namespace SdJwt.Net.Oid4Vp.Models.Dcql;

/// <summary>
/// Represents a claim path query within a DCQL credential query as defined in OID4VP 1.0 Section 6.3.
/// Specifies a path to a claim that the verifier requires, along with optional acceptable values.
/// </summary>
public class DcqlClaimsQuery
{
    /// <summary>
    /// Gets or sets the optional claim identifier.
    /// OPTIONAL. Used by <see cref="DcqlCredentialQuery.ClaimSets"/> to reference this claim.
    /// </summary>
    [JsonPropertyName("id")]
#if NET6_0_OR_GREATER
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
#endif
    public string? Id
    {
        get; set;
    }

    /// <summary>
    /// Gets or sets the path to the claim being requested.
    /// REQUIRED. An array of path elements that identifies the claim within the credential.
    /// Each element is a string (object key), a non-negative integer (array index) or null (all array elements).
    /// </summary>
    [JsonPropertyName("path")]
    [JsonConverter(typeof(DcqlPrimitiveArrayConverter))]
    public object[] Path { get; set; } = Array.Empty<object>();

    /// <summary>
    /// Gets or sets the acceptable values for the claim.
    /// OPTIONAL. If present, the claim value in the presented credential MUST match
    /// one of the specified values in both type and value. Supports strings, integers, and booleans.
    /// When <see cref="Path"/> selects several elements, one matching element is enough.
    /// </summary>
    [JsonPropertyName("values")]
    [JsonConverter(typeof(DcqlPrimitiveArrayConverter))]
#if NET6_0_OR_GREATER
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
#endif
    public object[]? Values
    {
        get; set;
    }

    /// <summary>
    /// Validates this claims query according to OID4VP 1.0 DCQL rules.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the claims query is invalid.</exception>
    public void Validate()
    {
        if (Path == null || Path.Length == 0)
        {
            throw new InvalidOperationException("DCQL claims query 'path' must contain at least one element.");
        }

        foreach (var element in Path)
        {
            if (!IsValidPathElement(element))
            {
                throw new InvalidOperationException(
                    "DCQL claims query 'path' elements must be strings, non-negative integers, or null.");
            }
        }

        if (Values != null && Values.Length == 0)
        {
            throw new InvalidOperationException("DCQL claims query 'values' must not be empty when present.");
        }
    }

    private static bool IsValidPathElement(object? element)
    {
        return element switch
        {
            null => true,
            string value => !string.IsNullOrWhiteSpace(value),
            int value => value >= 0,
            long value => value >= 0,
            _ => false
        };
    }
}
