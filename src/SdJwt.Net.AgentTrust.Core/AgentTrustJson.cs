using System.Text.Json;
using System.Text.Json.Serialization;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// JSON settings for the capability token claims. Claim members are camelCase on the wire and
/// absent members are left out, so tokens from other implementations can be read.
/// </summary>
internal static class AgentTrustJson
{
    internal static readonly JsonSerializerOptions ClaimOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal static object ToClaim<T>(T value)
        => JsonSerializer.SerializeToElement(value, ClaimOptions);

    internal static T? FromClaim<T>(string json)
        => JsonSerializer.Deserialize<T>(json, ClaimOptions);
}
