using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Internal;
using SdJwt.Net.Models;
using SdJwt.Net.Verifier;
using System.IdentityModel.Tokens.Jwt;
using Xunit;

namespace SdJwt.Net.Tests;

/// <summary>
/// Tests for two checks on a presentation (issue #56). RFC 9901, Section 7.1, step 6: the verifier checks
/// <c>exp</c> and <c>nbf</c> in the processed payload, so a value carried in a Disclosure is checked against the
/// current time like one in the issuer-signed payload. RFC 7515, Section 4.1.11: a JWS whose <c>crit</c> header
/// names an extension the recipient does not understand is invalid, for the issuer-signed JWT and for the Key
/// Binding JWT. Each invalid presentation differs from a valid one in a single property.
/// </summary>
public class SdVerifierLifetimeAndCritTests : TestBase
{
    private const string Audience = "https://verifier.example.com";
    private const string Nonce = "nonce-56";

    private static readonly TokenValidationParameters ValidationParameters = new()
    {
        ValidateIssuer = true,
        ValidIssuer = TrustedIssuer,
        ValidateAudience = false,
        ValidateLifetime = true
    };

    private static readonly TokenValidationParameters KbValidationParameters = new()
    {
        ValidateIssuer = false,
        ValidateAudience = true,
        ValidAudience = Audience,
        ValidateLifetime = false
    };

    private static long InOneHour => DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();

    private static long OneHourAgo => DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds();

    private SdVerifier CreateVerifier() => new(_ => Task.FromResult(IssuerSigningKey));

    private string CreatePresentation(
        (string Name, object Value)? signedClaim = null,
        (string Name, object Value)? disclosedClaim = null,
        bool issuerCrit = false,
        bool kbCrit = false)
    {
        var givenName = new Disclosure(SdJwtUtils.GenerateSalt(), "given_name", "Erika");
        var disclosures = new List<Disclosure> { givenName };
        if (disclosedClaim is { } d)
        {
            disclosures.Add(new Disclosure(SdJwtUtils.GenerateSalt(), d.Name, d.Value));
        }

        var payload = new JwtPayload
        {
            { "iss", TrustedIssuer },
            { "iat", DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds() },
            { "_sd", disclosures.Select(x => SdJwtUtils.CreateDigest("sha-256", x.EncodedValue)).ToArray() },
            { "_sd_alg", "sha-256" },
            { "cnf", new Dictionary<string, object> { { "jwk", HolderPublicJwkMembers() } } }
        };
        if (signedClaim is { } s)
        {
            payload.Add(s.Name, s.Value);
        }

        var header = new JwtHeader(new SigningCredentials(IssuerSigningKey, IssuerSigningAlgorithm))
        {
            [JwtHeaderParameterNames.Typ] = SdJwtConstants.SdJwtTypeName
        };
        if (issuerCrit)
        {
            header["crit"] = new[] { "x-ext" };
            header["x-ext"] = true;
        }

        var handler = new JwtSecurityTokenHandler();
        var sdJwt = handler.WriteToken(new JwtSecurityToken(header, payload));
        var compact = sdJwt + "~" + string.Concat(disclosures.Select(x => x.EncodedValue + "~"));

        var kbHeader = new JwtHeader(new SigningCredentials(HolderPrivateKey, HolderSigningAlgorithm))
        {
            [JwtHeaderParameterNames.Typ] = SdJwtConstants.KbJwtHeaderType
        };
        if (kbCrit)
        {
            kbHeader["crit"] = new[] { "x-ext" };
            kbHeader["x-ext"] = true;
        }
        var kbPayload = new JwtPayload
        {
            { "aud", Audience },
            { "nonce", Nonce },
            { "iat", DateTimeOffset.UtcNow.ToUnixTimeSeconds() },
            { SdJwtConstants.SdHashClaim, SdJwtUtils.CreateDigest("sha-256", compact) }
        };
        return compact + handler.WriteToken(new JwtSecurityToken(kbHeader, kbPayload));
    }

    private Dictionary<string, object> HolderPublicJwkMembers() => new()
    {
        { "kty", HolderPublicJwk.Kty },
        { "crv", HolderPublicJwk.Crv },
        { "x", HolderPublicJwk.X },
        { "y", HolderPublicJwk.Y }
    };

    private Task<VerificationResult> VerifyAsync(string presentation) =>
        CreateVerifier().VerifyAsync(presentation, ValidationParameters, KbValidationParameters, Nonce);

    [Fact]
    public async Task VerifyAsync_WithSignedExpInTheFuture_Verifies()
    {
        var result = await VerifyAsync(CreatePresentation(signedClaim: ("exp", InOneHour)));

        Assert.True(result.KeyBindingVerified);
        Assert.True(result.ClaimsPrincipal.HasClaim("given_name", "Erika"));
    }

    [Fact]
    public async Task VerifyAsync_WithDisclosedExpInTheFuture_Verifies()
    {
        var result = await VerifyAsync(CreatePresentation(disclosedClaim: ("exp", InOneHour)));

        Assert.True(result.KeyBindingVerified);
    }

    [Fact]
    public async Task VerifyAsync_WithDisclosedNbfInThePast_Verifies()
    {
        var result = await VerifyAsync(CreatePresentation(disclosedClaim: ("nbf", OneHourAgo)));

        Assert.True(result.KeyBindingVerified);
    }

    [Fact]
    public async Task VerifyAsync_WithSignedExpInThePast_ThrowsSecurityTokenExpiredException()
    {
        await Assert.ThrowsAsync<SecurityTokenExpiredException>(
            () => VerifyAsync(CreatePresentation(signedClaim: ("exp", OneHourAgo))));
    }

    [Fact]
    public async Task VerifyAsync_WithDisclosedExpInThePast_ThrowsSecurityTokenExpiredException()
    {
        await Assert.ThrowsAsync<SecurityTokenExpiredException>(
            () => VerifyAsync(CreatePresentation(disclosedClaim: ("exp", OneHourAgo))));
    }

    [Fact]
    public async Task VerifyAsync_WithSignedNbfInTheFuture_ThrowsSecurityTokenNotYetValidException()
    {
        await Assert.ThrowsAsync<SecurityTokenNotYetValidException>(
            () => VerifyAsync(CreatePresentation(signedClaim: ("nbf", InOneHour))));
    }

    [Fact]
    public async Task VerifyAsync_WithDisclosedNbfInTheFuture_ThrowsSecurityTokenNotYetValidException()
    {
        await Assert.ThrowsAsync<SecurityTokenNotYetValidException>(
            () => VerifyAsync(CreatePresentation(disclosedClaim: ("nbf", InOneHour))));
    }

    [Fact]
    public async Task VerifyAsync_WithDisclosedExpInThePastAndLifetimeValidationOff_Verifies()
    {
        var parameters = ValidationParameters.Clone();
        parameters.ValidateLifetime = false;

        var result = await CreateVerifier().VerifyAsync(
            CreatePresentation(disclosedClaim: ("exp", OneHourAgo)), parameters, KbValidationParameters, Nonce);

        Assert.True(result.KeyBindingVerified);
    }

    [Fact]
    public async Task VerifyAsync_WithDisclosedExpNotANumber_ThrowsSecurityTokenException()
    {
        var exception = await Assert.ThrowsAsync<SecurityTokenException>(
            () => VerifyAsync(CreatePresentation(disclosedClaim: ("exp", "tomorrow"))));
        Assert.Contains("exp", exception.Message);
    }

    [Fact]
    public async Task VerifyAsync_WithCritInIssuerJwtHeader_ThrowsSecurityTokenException()
    {
        var exception = await Assert.ThrowsAsync<SecurityTokenException>(
            () => VerifyAsync(CreatePresentation(issuerCrit: true)));
        Assert.Contains("crit", exception.Message);
    }

    [Fact]
    public async Task VerifyAsync_WithCritInKeyBindingJwtHeader_ThrowsSecurityTokenException()
    {
        var exception = await Assert.ThrowsAsync<SecurityTokenException>(
            () => VerifyAsync(CreatePresentation(kbCrit: true)));
        Assert.Contains("crit", exception.Message);
    }
}
