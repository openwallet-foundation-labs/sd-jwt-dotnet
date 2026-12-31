using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Creates DPoP proofs (RFC 9449) for a caller that holds a sender-constrained token.
/// </summary>
public static class DpopProofFactory
{
    /// <summary>
    /// Creates a proof for one request. Create a new proof for every request, including retries.
    /// </summary>
    /// <param name="signingCredentials">Holder private key and an asymmetric algorithm.</param>
    /// <param name="httpMethod">HTTP method of the request.</param>
    /// <param name="httpUri">Absolute URI of the request.</param>
    /// <param name="accessToken">Token the proof accompanies, exactly as it is sent.</param>
    /// <param name="nonce">Nonce the server supplied, when it supplied one.</param>
    /// <returns>The compact proof JWT for the <c>DPoP</c> header.</returns>
    public static string Create(
        SigningCredentials signingCredentials,
        string httpMethod,
        string httpUri,
        string accessToken,
        string? nonce = null)
    {
        if (signingCredentials == null)
        {
            throw new ArgumentNullException(nameof(signingCredentials));
        }

        if (string.IsNullOrWhiteSpace(httpMethod))
        {
            throw new ArgumentException("HTTP method is required.", nameof(httpMethod));
        }

        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new ArgumentException("The token the proof accompanies is required.", nameof(accessToken));
        }

        if (!AgentTrustCrypto.ProofAlgorithms.Contains(signingCredentials.Algorithm))
        {
            throw new ArgumentException("A DPoP proof needs an asymmetric algorithm.", nameof(signingCredentials));
        }

        var payload = new JwtPayload
        {
            [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N"),
            ["htm"] = httpMethod,
            ["htu"] = new Uri(httpUri, UriKind.Absolute).GetLeftPart(UriPartial.Path),
            [JwtRegisteredClaimNames.Iat] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["ath"] = DpopProofValidator.ComputeAccessTokenHash(accessToken)
        };
        if (!string.IsNullOrEmpty(nonce))
        {
            payload["nonce"] = nonce;
        }

        var header = new JwtHeader(signingCredentials)
        {
            [JwtHeaderParameterNames.Typ] = "dpop+jwt",
            [JwtHeaderParameterNames.Jwk] = JsonSerializer.SerializeToElement(
                AgentTrustCrypto.ToPublicJwk(JsonWebKeyConverter.ConvertFromSecurityKey(signingCredentials.Key)))
        };
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(header, payload));
    }
}
