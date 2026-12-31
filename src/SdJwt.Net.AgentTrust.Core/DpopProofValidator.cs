using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Default <see cref="IDpopProofValidator"/> implementation per RFC 9449.
/// Verifies a DPoP proof JWT, confirms it is signed by the key whose RFC 7638 thumbprint
/// matches the capability token's <c>cnf.jkt</c>, and binds it to the HTTP method/URI.
/// </summary>
public sealed class DpopProofValidator : IDpopProofValidator
{
    private const string ProofType = "dpop";
    private const string DpopTokenType = "dpop+jwt";

    private readonly TimeSpan _maxProofAge;
    private readonly TimeSpan _clockSkew;

    /// <summary>
    /// Initializes a new instance of the <see cref="DpopProofValidator"/> class.
    /// </summary>
    /// <param name="maxProofAge">Maximum accepted age of the DPoP proof based on its <c>iat</c>. Defaults to 5 minutes. The clock skew is added to it.</param>
    /// <param name="clockSkew">How far in the future <c>iat</c> may be. Defaults to 30 seconds.</param>
    public DpopProofValidator(TimeSpan? maxProofAge = null, TimeSpan? clockSkew = null)
    {
        _maxProofAge = maxProofAge ?? TimeSpan.FromMinutes(5);
        _clockSkew = clockSkew ?? TimeSpan.FromSeconds(30);
    }

    /// <inheritdoc/>
    public Task<ProofValidationResult> ValidateAsync(
        string dpopProof,
        string expectedJwkThumbprint,
        string httpMethod,
        string httpUri,
        string? accessTokenHash = null,
        string? expectedNonce = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(dpopProof))
        {
            return Fail("DPoP proof is missing.", "missing_dpop_proof");
        }

        if (string.IsNullOrWhiteSpace(expectedJwkThumbprint))
        {
            return Fail("Expected JWK thumbprint (cnf.jkt) is missing.", "missing_cnf_jkt");
        }

        JwtSecurityToken proof;
        JsonWebKey jwk;
        try
        {
            var handler = new JwtSecurityTokenHandler();
            proof = handler.ReadJwtToken(dpopProof);

            if (!string.Equals(proof.Header.Typ, DpopTokenType, StringComparison.Ordinal))
            {
                return Fail($"DPoP proof typ must be '{DpopTokenType}'.", "invalid_dpop_typ");
            }

            if (proof.Header.ContainsKey("crit"))
            {
                return Fail("DPoP proof uses an unsupported critical header.", "dpop_unsupported_crit");
            }

            // The proof's public key is embedded in the protected header as 'jwk'.
            jwk = ExtractHeaderJwk(proof);
            if (AgentTrustCrypto.HasSecretMaterial(jwk))
            {
                return Fail("DPoP proof must not embed a private key.", "dpop_private_key_present");
            }

            // Verify the proof signature with the embedded public key.
            var tvp = new TokenValidationParameters
            {
                ValidateIssuer = false,
                ValidateAudience = false,
                ValidateLifetime = false,
                RequireExpirationTime = false,
                RequireSignedTokens = true,
                ValidateIssuerSigningKey = false,
                IssuerSigningKey = jwk,
                ValidAlgorithms = AgentTrustCrypto.ProofAlgorithms
            };
            handler.ValidateToken(dpopProof, tvp, out _);
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException or JsonException or FormatException or CryptographicException or NotSupportedException)
        {
            return Fail("DPoP proof signature validation failed.", "dpop_signature_invalid");
        }

        // The proof key must be the key the token was bound to (cnf.jkt).
        string actualThumbprint;
        try
        {
            actualThumbprint = Base64UrlEncoder.Encode(jwk.ComputeJwkThumbprint());
        }
        catch (ArgumentException)
        {
            return Fail("Could not compute the DPoP key thumbprint.", "dpop_thumbprint_error");
        }

        if (!AgentTrustCrypto.FixedTimeEquals(actualThumbprint, expectedJwkThumbprint))
        {
            return Fail("DPoP proof key does not match the token's cnf.jkt binding.", "dpop_jkt_mismatch");
        }

        // htm: HTTP method binding. Method names are case-sensitive (RFC 9110, Section 9.1).
        var htm = GetClaim(proof, "htm");
        if (string.IsNullOrEmpty(htm) || !string.Equals(htm, httpMethod, StringComparison.Ordinal))
        {
            return Fail("DPoP proof htm does not match the request method.", "dpop_htm_mismatch");
        }

        // htu: HTTP URI binding (compared without query/fragment per RFC 9449).
        var htu = GetClaim(proof, "htu");
        if (string.IsNullOrEmpty(htu) || !HttpTargetUri.MatchesIgnoringQuery(htu, httpUri))
        {
            return Fail("DPoP proof htu does not match the request URI.", "dpop_htu_mismatch");
        }

        // jti is required. The caller records it to reject a second use.
        var jti = GetClaim(proof, JwtRegisteredClaimNames.Jti);
        if (string.IsNullOrEmpty(jti))
        {
            return Fail("DPoP proof is missing the jti claim.", "dpop_missing_jti");
        }

        // iat freshness.
        var iat = GetClaim(proof, JwtRegisteredClaimNames.Iat);
        if (string.IsNullOrEmpty(iat) || !long.TryParse(iat, out var iatUnix))
        {
            return Fail("DPoP proof is missing a valid iat claim.", "dpop_missing_iat");
        }
        if (!ProofFreshness.IsFresh(iatUnix, _maxProofAge, _clockSkew, out var expiresAt))
        {
            return Fail("DPoP proof iat is outside the accepted freshness window.", "dpop_stale");
        }

        // ath: bind to the access token when one is in play (dual binding).
        if (!string.IsNullOrEmpty(accessTokenHash))
        {
            var ath = GetClaim(proof, "ath");
            if (string.IsNullOrEmpty(ath) || !AgentTrustCrypto.FixedTimeEquals(ath, accessTokenHash))
            {
                return Fail("DPoP proof ath does not match the access token hash.", "dpop_ath_mismatch");
            }
        }

        if (!string.IsNullOrEmpty(expectedNonce) &&
            !AgentTrustCrypto.FixedTimeEquals(GetClaim(proof, "nonce"), expectedNonce))
        {
            return Fail("DPoP proof does not contain the nonce this server supplied.", "dpop_nonce_mismatch");
        }

        var result = ProofValidationResult.Success(ProofType, actualThumbprint);
        result.ProofId = jti;
        result.ProofExpiresAt = expiresAt;
        return Task.FromResult(result);
    }

    /// <summary>
    /// Computes the RFC 9449 <c>ath</c> value: base64url(SHA-256(ASCII(access_token))).
    /// </summary>
    public static string ComputeAccessTokenHash(string accessToken)
    {
        if (accessToken == null)
        {
            throw new ArgumentNullException(nameof(accessToken));
        }

        return AgentTrustCrypto.Sha256Base64Url(Encoding.ASCII.GetBytes(accessToken));
    }

    private static JsonWebKey ExtractHeaderJwk(JwtSecurityToken proof)
    {
        var headerJson = Base64UrlEncoder.Decode(proof.EncodedHeader);
        using var doc = JsonDocument.Parse(headerJson);
        if (!doc.RootElement.TryGetProperty("jwk", out var jwkElement) ||
            jwkElement.ValueKind != JsonValueKind.Object)
        {
            throw new SecurityTokenException("DPoP proof header is missing the 'jwk' member.");
        }

        return new JsonWebKey(jwkElement.GetRawText());
    }

    private static string? GetClaim(JwtSecurityToken proof, string name)
        => proof.Payload.TryGetValue(name, out var value) ? value?.ToString() : null;

    private static Task<ProofValidationResult> Fail(string error, string errorCode)
        => Task.FromResult(ProofValidationResult.Failure(error, errorCode, ProofType));
}
