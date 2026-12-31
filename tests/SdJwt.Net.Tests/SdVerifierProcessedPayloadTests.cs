using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Holder;
using SdJwt.Net.Issuer;
using SdJwt.Net.Verifier;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using Xunit;

namespace SdJwt.Net.Tests;

/// <summary>
/// Tests for <see cref="VerificationResult.ProcessedPayload"/>, which keeps JSON types and nesting.
/// </summary>
public class SdVerifierProcessedPayloadTests : TestBase
{
    [Fact]
    public async Task VerifyAsync_WithNestedDisclosure_ReturnsTypedProcessedPayload()
    {
        var result = await VerifyAsync(discloseAll: true);

        var payload = Assert.NotNull(result.ProcessedPayload);
        Assert.Equal("Berlin", payload.GetProperty("address").GetProperty("locality").GetString());
        Assert.Equal(JsonValueKind.Number, payload.GetProperty("level").ValueKind);
        Assert.Equal(new[] { "DE", "FR" }, payload.GetProperty("nationalities").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task VerifyAsync_WithUndisclosedClaims_OmitsThemAndControlClaims()
    {
        var result = await VerifyAsync(discloseAll: false);

        var payload = Assert.NotNull(result.ProcessedPayload);
        var address = payload.GetProperty("address");
        Assert.False(address.TryGetProperty("locality", out _));
        Assert.False(address.TryGetProperty("_sd", out _));
        Assert.False(payload.TryGetProperty("_sd_alg", out _));
        Assert.Equal(0, payload.GetProperty("nationalities").GetArrayLength());
    }

    [Fact]
    public async Task ToString_WithDisclosedClaims_DoesNotContainClaimValues()
    {
        var result = await VerifyAsync(discloseAll: true);

        var text = result.ToString();

        Assert.Contains("KeyBindingVerified = False", text);
        Assert.DoesNotContain("Berlin", text);
    }

    private async Task<VerificationResult> VerifyAsync(bool discloseAll)
    {
        var output = new SdIssuer(IssuerSigningKey, IssuerSigningAlgorithm).Issue(
            new JwtPayload
            {
                ["iss"] = TrustedIssuer,
                ["level"] = 1,
                ["address"] = new { locality = "Berlin", postal_code = "10115" },
                ["nationalities"] = new[] { "DE", "FR" }
            },
            new SdIssuanceOptions
            {
                DisclosureStructure = new { address = new { locality = true }, nationalities = new[] { true, true } }
            });
        var presentation = new SdJwtHolder(output.Issuance).CreatePresentation(_ => discloseAll);

        return await new SdVerifier(_ => Task.FromResult(IssuerSigningKey)).VerifyAsync(
            presentation,
            new TokenValidationParameters { ValidIssuer = TrustedIssuer, ValidateAudience = false, ValidateLifetime = false });
    }
}
