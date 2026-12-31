using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// The parsed <c>cnf</c> claim (RFC 7800) of a capability token.
/// </summary>
internal sealed record CnfClaim(string? JwkThumbprint, string? CertificateThumbprint, JsonWebKey? PublicKey)
{
    internal bool IsUsable => JwkThumbprint != null || CertificateThumbprint != null;

    /// <summary>
    /// Reads the claim. Returns null when the token has none, and an unusable value when the claim holds
    /// no confirmation method this library supports.
    /// </summary>
    internal static CnfClaim? Read(JwtPayload payload)
    {
        if (!payload.TryGetValue(SdJwtConstants.CnfClaim, out var value))
        {
            return null;
        }

        using var document = JsonDocument.Parse(value is JsonElement element
            ? element.GetRawText()
            : JsonSerializer.Serialize(value));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return new CnfClaim(null, null, null);
        }

        var thumbprint = GetString(root, "jkt");
        JsonWebKey? key = null;
        if (root.TryGetProperty("jwk", out var jwk) && jwk.ValueKind == JsonValueKind.Object)
        {
            key = new JsonWebKey(jwk.GetRawText());
            var keyThumbprint = Base64UrlEncoder.Encode(key.ComputeJwkThumbprint());
            if (thumbprint != null && !AgentTrustCrypto.FixedTimeEquals(thumbprint, keyThumbprint))
            {
                return new CnfClaim(null, null, null);
            }

            thumbprint = keyThumbprint;
        }

        return new CnfClaim(thumbprint, GetString(root, "x5t#S256"), key);
    }

    private static string? GetString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
            !string.IsNullOrEmpty(value.GetString())
                ? value.GetString()
                : null;
}
