using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Holder;
using SdJwt.Net.Issuer;
using SdJwt.Net.Oid4Vp.Models.Dcql;
using SdJwt.Net.Oid4Vp.Models.Dcql.Formats;
using SdJwt.Net.Oid4Vp.Verifier.Formats;
using SdJwt.Net.Vc.Issuer;
using SdJwt.Net.Vc.Models;
using SdJwt.Net.Vc.Verifier;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using Xunit;

namespace SdJwt.Net.Oid4Vp.Tests.Verifier;

public sealed class SdJwtVcVpFormatValidatorTests : IDisposable
{
    private const string Vct = "urn:example:eudi:pid:aendgard:1";
    private const string GeneralVct = "urn:example:eudi:pid";
    private readonly ECDsa _ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose() => _ecdsa.Dispose();

    [Theory]
    [InlineData("urn:example:other", Vct)]
    [InlineData("urn:example:other", GeneralVct)]
    public async Task ValidateAsync_WithAnyMatchingVctValue_Succeeds(string first, string second)
    {
        var result = await ValidateAsync(first, second);

        result.IsValid.Should().BeTrue(result.Error);
    }

    [Fact]
    public async Task ValidateAsync_WithNoMatchingVctValue_Fails()
    {
        var result = await ValidateAsync("urn:example:other", "urn:example:another");

        result.IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidateAsync_WithLegacyTyp_RequiresOptIn(bool acceptLegacySdJwtVcTyp)
    {
        var key = new ECDsaSecurityKey(_ecdsa);
        var output = new SdIssuer(key, SecurityAlgorithms.EcdsaSha256).Issue(
            new JwtPayload { ["iss"] = "https://issuer.example.com", ["vct"] = Vct },
            new SdIssuanceOptions(), null, "vc+sd-jwt");

        var result = await ValidatePresentationAsync(key, output.Issuance, acceptLegacySdJwtVcTyp, Vct);

        result.IsValid.Should().Be(acceptLegacySdJwtVcTyp, result.Error);
    }

    private Task<VpFormatValidationResult> ValidateAsync(params string[] vctValues)
    {
        var key = new ECDsaSecurityKey(_ecdsa);
        var output = new SdJwtVcIssuer(key, SecurityAlgorithms.EcdsaSha256).Issue(
            Vct,
            new SdJwtVcPayload { Issuer = "https://issuer.example.com", AkaVcts = new[] { GeneralVct } },
            new SdIssuanceOptions());

        return ValidatePresentationAsync(key, output.Issuance, false, vctValues);
    }

    private static async Task<VpFormatValidationResult> ValidatePresentationAsync(
        SecurityKey key, string issuance, bool acceptLegacySdJwtVcTyp, params string[] vctValues)
    {
        var presentation = new SdJwtHolder(issuance).CreatePresentation(_ => true, null, null, null);
        var validator = new SdJwtVcVpFormatValidator(new SdJwtVcVerifier(_ => Task.FromResult(key)));

        return await validator.ValidateAsync(
            presentation,
            new DcqlCredentialQuery { Id = "pid", Format = "dc+sd-jwt", Meta = new SdJwtVcMeta { VctValues = vctValues } },
            new VpFormatValidationContext
            {
                RequireCryptographicHolderBinding = false,
                AcceptLegacySdJwtVcTyp = acceptLegacySdJwtVcTyp,
                ValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = false,
                    ValidateAudience = false,
                    ValidateLifetime = false
                }
            });
    }
}
