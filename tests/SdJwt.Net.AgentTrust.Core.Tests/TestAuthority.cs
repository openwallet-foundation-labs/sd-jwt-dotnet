using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SdJwt.Net.AgentTrust.Core.Tests;

/// <summary>
/// An issuer, a holder and a verifier that share one replay store.
/// </summary>
internal sealed class TestAuthority
{
    internal const string Issuer = "agent://alpha";
    internal const string Audience = "https://tools.example.com";
    internal const string RequestUri = "https://tools.example.com/crm/customers?id=1";

    internal static readonly string CertificateHash = RequestBinding.ComputeHash([1, 2, 3]);

    internal ECDsaSecurityKey IssuerKey { get; } = new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    internal ECDsaSecurityKey HolderKey { get; } = new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    internal MemoryNonceStore NonceStore { get; } = new();

    internal CapabilityTokenVerifier Verifier => new(NonceStore);

    internal SigningCredentials HolderCredentials => new(HolderKey, SecurityAlgorithms.EcdsaSha256);

    internal JsonWebKey HolderJwk
    {
        get
        {
            var full = JsonWebKeyConverter.ConvertFromECDsaSecurityKey(HolderKey);
            return new JsonWebKey { Kty = full.Kty, Crv = full.Crv, X = full.X, Y = full.Y };
        }
    }

    internal string HolderThumbprint => Base64UrlEncoder.Encode(HolderJwk.ComputeJwkThumbprint());

    internal string Mint(Action<CapabilityTokenOptions>? configure = null)
    {
        var options = new CapabilityTokenOptions
        {
            Issuer = Issuer,
            Audience = Audience,
            Capability = new CapabilityClaim { Tool = "crm", Action = "Read" },
            Context = new CapabilityContext { CorrelationId = "corr-1", WorkflowId = "wf-1", TenantId = "tenant-1" }
        };
        configure?.Invoke(options);
        return new CapabilityTokenIssuer(IssuerKey, SecurityAlgorithms.EcdsaSha256, NonceStore).Mint(options).Token;
    }

    /// <summary>
    /// Signs a token with claims or headers the issuer would refuse to produce.
    /// </summary>
    internal string Sign(Action<JwtPayload>? configure = null, string? typ = AgentTrustTokenTypes.CapabilitySdJwt, SecurityKey? key = null)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var payload = new JwtPayload
        {
            ["iss"] = Issuer,
            ["aud"] = Audience,
            ["iat"] = now,
            ["exp"] = now + 60,
            ["jti"] = Guid.NewGuid().ToString("N"),
            ["cap"] = JsonSerializer.SerializeToElement(new { tool = "crm", action = "Read" }),
            ["ctx"] = JsonSerializer.SerializeToElement(new { correlationId = "corr-1" })
        };
        configure?.Invoke(payload);
        var header = new JwtHeader(new SigningCredentials(key ?? IssuerKey, SecurityAlgorithms.EcdsaSha256));
        header.Remove("typ");
        if (typ != null)
        {
            header["typ"] = typ;
        }

        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(header, payload)) + "~";
    }

    internal AgentTrustVerificationContext Context() => new()
    {
        ExpectedAudience = Audience,
        TrustedIssuers = new Dictionary<string, SecurityKey> { [Issuer] = IssuerKey }
    };

    internal static HttpRequestBinding Request(string method = "GET", string? body = null) => new()
    {
        Method = method,
        Uri = RequestUri,
        Body = Encoding.UTF8.GetBytes(body ?? string.Empty)
    };

    internal string Proof(string token, string method = "GET", string? nonce = null)
        => DpopProofFactory.Create(HolderCredentials, method, RequestUri, token, nonce);

    /// <summary>
    /// Appends a Key Binding JWT to an SD-JWT.
    /// </summary>
    internal string Present(string sdJwt, Action<JwtPayload>? configure = null, SecurityKey? key = null)
    {
        var payload = new JwtPayload
        {
            ["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["aud"] = Audience,
            ["nonce"] = Guid.NewGuid().ToString("N"),
            ["sd_hash"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(sdJwt)))
        };
        configure?.Invoke(payload);
        var header = new JwtHeader(new SigningCredentials(key ?? HolderKey, SecurityAlgorithms.EcdsaSha256))
        {
            ["typ"] = "kb+jwt"
        };
        return sdJwt + new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(header, payload));
    }
}
