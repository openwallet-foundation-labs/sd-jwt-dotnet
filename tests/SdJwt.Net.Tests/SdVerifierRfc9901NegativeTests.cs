using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Internal;
using SdJwt.Net.Models;
using SdJwt.Net.Verifier;
using System.IdentityModel.Tokens.Jwt;
using Xunit;

namespace SdJwt.Net.Tests;

/// <summary>
/// Negative tests for three RFC 9901 checks: the case-sensitive _sd_alg value (section 4.1.1),
/// a Disclosure named _sd or ... (section 7.1, step 3.c.ii.2), and a Disclosure whose claim name
/// already exists at the same level (step 3.c.ii.3). Each invalid presentation differs from the
/// valid one in a single property.
/// </summary>
public class SdVerifierRfc9901NegativeTests : TestBase
{
    private static readonly TokenValidationParameters ValidationParameters = new()
    {
        ValidateIssuer = true,
        ValidIssuer = TrustedIssuer,
        ValidateAudience = false,
        ValidateLifetime = false
    };

    private string CreatePresentation(string sdAlg, Disclosure disclosure, string? plainClaimName = null)
    {
        var payload = new JwtPayload
        {
            { "iss", TrustedIssuer },
            { "_sd", new[] { SdJwtUtils.CreateDigest("sha-256", disclosure.EncodedValue) } },
            { "_sd_alg", sdAlg }
        };
        if (plainClaimName != null)
        {
            payload.Add(plainClaimName, "plain value");
        }

        var header = new JwtHeader(new SigningCredentials(IssuerSigningKey, IssuerSigningAlgorithm))
        {
            [JwtHeaderParameterNames.Typ] = SdJwtConstants.SdJwtTypeName
        };
        var jwt = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(header, payload));
        return $"{jwt}~{disclosure.EncodedValue}~";
    }

    private SdVerifier CreateVerifier() => new(_ => Task.FromResult(IssuerSigningKey));

    [Fact]
    public async Task VerifyAsync_WithValidDisclosure_ReturnsDisclosedClaim()
    {
        var disclosure = new Disclosure(SdJwtUtils.GenerateSalt(), "given_name", "Erika");

        var result = await CreateVerifier().VerifyAsync(CreatePresentation("sha-256", disclosure), ValidationParameters);

        Assert.True(result.ClaimsPrincipal.HasClaim("given_name", "Erika"));
    }

    [Theory]
    [InlineData("SHA-256")]
    [InlineData("Sha-256")]
    public async Task VerifyAsync_WithSdAlgNotInRegisteredCase_ThrowsSecurityTokenException(string sdAlg)
    {
        var disclosure = new Disclosure(SdJwtUtils.GenerateSalt(), "given_name", "Erika");

        var exception = await Assert.ThrowsAsync<SecurityTokenException>(
            () => CreateVerifier().VerifyAsync(CreatePresentation(sdAlg, disclosure), ValidationParameters));
        Assert.Contains("_sd_alg", exception.Message);
    }

    [Theory]
    [InlineData("_sd")]
    [InlineData("...")]
    public async Task VerifyAsync_WithDisclosureUsingReservedClaimName_ThrowsSecurityTokenException(string claimName)
    {
        var disclosure = new Disclosure(SdJwtUtils.GenerateSalt(), claimName, "Erika");

        var exception = await Assert.ThrowsAsync<SecurityTokenException>(
            () => CreateVerifier().VerifyAsync(CreatePresentation("sha-256", disclosure), ValidationParameters));
        Assert.Contains("MUST NOT be _sd or ...", exception.Message);
    }

    [Fact]
    public async Task VerifyAsync_WithDisclosureNameAlreadyInPayload_ThrowsSecurityTokenException()
    {
        var disclosure = new Disclosure(SdJwtUtils.GenerateSalt(), "given_name", "Erika");

        var exception = await Assert.ThrowsAsync<SecurityTokenException>(
            () => CreateVerifier().VerifyAsync(CreatePresentation("sha-256", disclosure, plainClaimName: "given_name"), ValidationParameters));
        Assert.Contains("already exists", exception.Message);
    }
}
