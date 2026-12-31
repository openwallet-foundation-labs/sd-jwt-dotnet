using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Default <see cref="ISdJwtKeyBindingValidator"/> implementation per RFC 9901 Section 7.3.
/// The holder key is taken only from the <c>cnf.jwk</c> of an issuer-signed JWT that the caller has
/// already verified, so a presentation built around a different JWT is rejected.
/// </summary>
public sealed class SdJwtKeyBindingValidator : ISdJwtKeyBindingValidator
{
    private const string ProofType = "kb-jwt";

    private readonly TimeSpan _maxProofAge;
    private readonly TimeSpan _clockSkew;

    /// <summary>
    /// Initializes a new instance of the <see cref="SdJwtKeyBindingValidator"/> class.
    /// </summary>
    /// <param name="maxProofAge">Maximum accepted age of the KB-JWT based on its <c>iat</c>. Defaults to 5 minutes. The clock skew is added to it.</param>
    /// <param name="clockSkew">How far in the future <c>iat</c> may be. Defaults to 30 seconds.</param>
    public SdJwtKeyBindingValidator(TimeSpan? maxProofAge = null, TimeSpan? clockSkew = null)
    {
        _maxProofAge = maxProofAge ?? TimeSpan.FromMinutes(5);
        _clockSkew = clockSkew ?? TimeSpan.FromSeconds(30);
    }

    /// <inheritdoc/>
    public Task<ProofValidationResult> ValidateAsync(
        string sdJwtPresentation,
        string verifiedIssuerJwt,
        string expectedAudience,
        string? expectedNonce = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sdJwtPresentation))
        {
            return Fail("SD-JWT key binding presentation is missing.", "missing_kb_presentation");
        }

        if (string.IsNullOrWhiteSpace(verifiedIssuerJwt))
        {
            return Fail("The verified issuer-signed JWT is missing.", "missing_verified_jwt");
        }

        if (string.IsNullOrWhiteSpace(expectedAudience))
        {
            return Fail("The expected audience is missing.", "missing_expected_audience");
        }

        Models.ParsedPresentation parsed;
        try
        {
            parsed = Utils.SdJwtParser.ParsePresentation(sdJwtPresentation);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or JsonException or SecurityTokenException)
        {
            return Fail("Could not parse the SD-JWT presentation.", "kb_parse_error");
        }

        var kbJwt = parsed.UnverifiedKeyBindingJwt;
        if (!parsed.IsKeyBindingPresentation || parsed.RawKeyBindingJwt == null || kbJwt == null)
        {
            return Fail("Presentation does not contain a Key Binding JWT.", "missing_kb_jwt");
        }

        if (!AgentTrustCrypto.FixedTimeEquals(parsed.RawSdJwt, verifiedIssuerJwt))
        {
            return Fail("The Key Binding JWT was presented with a different SD-JWT.", "kb_token_mismatch");
        }

        JsonWebKey? holderKey;
        string thumbprint;
        try
        {
            holderKey = CnfClaim.Read(parsed.UnverifiedSdJwt.Payload)?.PublicKey;
            if (holderKey == null)
            {
                return Fail("The token's cnf claim does not contain a jwk member.", "missing_cnf_jwk");
            }

            thumbprint = Base64UrlEncoder.Encode(holderKey.ComputeJwkThumbprint());

            // The parser has already required typ to be kb+jwt.
            if (kbJwt.Header.ContainsKey("crit"))
            {
                return Fail("The Key Binding JWT uses an unsupported critical header.", "kb_unsupported_crit");
            }

            new JwtSecurityTokenHandler().ValidateToken(parsed.RawKeyBindingJwt, new TokenValidationParameters
            {
                ValidateIssuer = false,
                ValidateAudience = false,
                ValidateLifetime = false,
                RequireExpirationTime = false,
                RequireSignedTokens = true,
                ValidateIssuerSigningKey = false,
                IssuerSigningKey = holderKey,
                ValidAlgorithms = AgentTrustCrypto.ProofAlgorithms
            }, out _);
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException or JsonException or FormatException or CryptographicException or NotSupportedException)
        {
            return Fail("Key Binding JWT signature validation failed.", "kb_signature_invalid");
        }

        var payload = kbJwt.Payload;
        if (!payload.TryGetValue(JwtRegisteredClaimNames.Aud, out var aud) ||
            !string.Equals(aud as string, expectedAudience, StringComparison.Ordinal))
        {
            return Fail("Key Binding JWT audience does not match the expected audience.", "kb_aud_mismatch");
        }

        var nonce = GetClaim(payload, JwtRegisteredClaimNames.Nonce);
        if (string.IsNullOrEmpty(nonce))
        {
            return Fail("Key Binding JWT is missing the nonce claim.", "kb_missing_nonce");
        }

        if (!string.IsNullOrEmpty(expectedNonce) && !AgentTrustCrypto.FixedTimeEquals(nonce, expectedNonce))
        {
            return Fail("Key Binding JWT nonce does not match the expected nonce.", "kb_nonce_mismatch");
        }

        if (!long.TryParse(GetClaim(payload, JwtRegisteredClaimNames.Iat), out var issuedAt))
        {
            return Fail("Key Binding JWT is missing a valid iat claim.", "kb_missing_iat");
        }

        if (!ProofFreshness.IsFresh(issuedAt, _maxProofAge, _clockSkew, out var expiresAt))
        {
            return Fail("Key Binding JWT iat is outside the accepted freshness window.", "kb_stale");
        }

        var expectedHash = ComputeSdHash(parsed.UnverifiedSdJwt.Payload, parsed.CompactSdJwt);
        if (expectedHash == null)
        {
            return Fail("The token uses an unsupported _sd_alg value.", "kb_unsupported_hash");
        }

        if (!AgentTrustCrypto.FixedTimeEquals(GetClaim(payload, SdJwtConstants.SdHashClaim), expectedHash))
        {
            return Fail("Key Binding JWT sd_hash does not match the presented SD-JWT.", "kb_sd_hash_mismatch");
        }

        var result = ProofValidationResult.Success(ProofType, thumbprint);
        result.ProofId = nonce;
        result.ProofExpiresAt = expiresAt;
        return Task.FromResult(result);
    }

    private static string? GetClaim(JwtPayload payload, string name)
        => payload.TryGetValue(name, out var value) ? value?.ToString() : null;

    private static string? ComputeSdHash(JwtPayload payload, string compactSdJwt)
    {
        using HashAlgorithm? algorithm = (GetClaim(payload, SdJwtConstants.SdAlgorithmClaim) ?? SdJwtConstants.DefaultHashAlgorithm) switch
        {
            "sha-256" => SHA256.Create(),
            "sha-384" => SHA384.Create(),
            "sha-512" => SHA512.Create(),
            _ => null
        };

        return algorithm == null
            ? null
            : Base64UrlEncoder.Encode(algorithm.ComputeHash(Encoding.ASCII.GetBytes(compactSdJwt)));
    }

    private static Task<ProofValidationResult> Fail(string error, string errorCode)
        => Task.FromResult(ProofValidationResult.Failure(error, errorCode, ProofType));
}
