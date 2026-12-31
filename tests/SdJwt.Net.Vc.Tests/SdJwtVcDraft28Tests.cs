using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Holder;
using SdJwt.Net.Issuer;
using SdJwt.Net.Serialization;
using SdJwt.Net.Vc.Issuer;
using SdJwt.Net.Vc.Metadata;
using SdJwt.Net.Vc.Models;
using SdJwt.Net.Vc.Verifier;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using Xunit;

namespace SdJwt.Net.Vc.Tests;

/// <summary>
/// Tests for SD-JWT VC behavior added between draft-17 and draft-28.
/// </summary>
public class SdJwtVcDraft28Tests : TestBase
{
    private const string Vct = "https://credentials.example.com/pid/aendgard/1";
    private const string GeneralVct = "urn:example:eudi:pid";

    private static readonly TokenValidationParameters ValidationParameters = new()
    {
        ValidateIssuer = false,
        ValidateAudience = false,
        ValidateLifetime = false
    };

    private SdJwtVcIssuer CreateVcIssuer() => new(IssuerSigningKey, IssuerSigningAlgorithm);

    private SdJwtVcVerifier CreateVerifier() => new(_ => Task.FromResult(IssuerSigningKey));

    private string Present(JwtPayload payload, object? disclosureStructure = null, bool disclose = true)
    {
        var output = new SdIssuer(IssuerSigningKey, IssuerSigningAlgorithm).Issue(
            payload, new SdIssuanceOptions { DisclosureStructure = disclosureStructure }, null, "dc+sd-jwt");
        return new SdJwtHolder(output.Issuance).CreatePresentation(_ => disclose, null, null, null);
    }

    private static JwtPayload CreatePayload() => new()
    {
        ["vct"] = Vct,
        ["iss"] = TrustedIssuer,
        ["given_name"] = "Arthur"
    };

    private static SdJwtVcVerificationPolicy PolicyFor(string claimsJson)
    {
        var options = new TypeMetadataResolverOptions();
        options.LocalTypeMetadataByVct[Vct] = $$"""{ "vct": "{{Vct}}", "claims": {{claimsJson}} }""";
        return new SdJwtVcVerificationPolicy
        {
            RequireTypeMetadata = true,
            TypeMetadataResolver = new TypeMetadataResolver(new HttpClient(), options)
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Verify_WithNestedDisclosure_ReturnsProcessedPayload(bool jsonSerialization)
    {
        var payload = CreatePayload();
        payload["address"] = new
        {
            locality = "Berlin",
            postal_code = "10115"
        };
        var presentation = Present(payload, new
        {
            address = new
            {
                locality = true
            }
        });

        var result = jsonSerialization
            ? await CreateVerifier().VerifyJsonSerializationAsync(
                JsonSerializer.Serialize(SdJwtJsonSerializer.ToFlattenedJsonSerialization(presentation)), ValidationParameters)
            : await CreateVerifier().VerifyAsync(presentation, ValidationParameters);

        result.ProcessedPayload!.Value.GetProperty("address").GetProperty("locality").GetString().Should().Be("Berlin");
        result.ToString().Should().NotContain("Berlin");
    }

    [Fact]
    public void Issue_WithAkaVcts_IncludesClaimInClear()
    {
        var output = CreateVcIssuer().Issue(
            Vct,
            new SdJwtVcPayload { Issuer = TrustedIssuer, AkaVcts = new[] { GeneralVct } },
            new SdIssuanceOptions());

        var payload = new JwtSecurityTokenHandler().ReadJwtToken(output.Issuance.Split('~')[0]).Payload.SerializeToJson();
        using var document = JsonDocument.Parse(payload);
        document.RootElement.GetProperty("aka_vcts").EnumerateArray().Select(v => v.GetString())
            .Should().Equal(GeneralVct);
    }

    [Theory]
    [InlineData("")]
    [InlineData(Vct)]
    [InlineData("not-collision-resistant")]
    public void Issue_WithInvalidAkaVcts_ThrowsArgumentException(string value)
    {
        var akaVcts = value.Length == 0 ? Array.Empty<string>() : new[] { value };

        var act = () => CreateVcIssuer().Issue(
            Vct, new SdJwtVcPayload { Issuer = TrustedIssuer, AkaVcts = akaVcts }, new SdIssuanceOptions());

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Issue_WithDisclosableAkaVcts_ThrowsArgumentException()
    {
        var act = () => CreateVcIssuer().Issue(
            Vct,
            new SdJwtVcPayload { Issuer = TrustedIssuer, AkaVcts = new[] { GeneralVct } },
            new SdIssuanceOptions { DisclosureStructure = new { aka_vcts = true } });

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task VerifyAsync_WithExpectedTypeInAkaVcts_Succeeds()
    {
        var payload = CreatePayload();
        payload["aka_vcts"] = new[] { GeneralVct };

        var result = await CreateVerifier().VerifyAsync(Present(payload), ValidationParameters, expectedVctType: GeneralVct);

        result.VerifiableCredentialType.Should().Be(Vct);
        result.SdJwtVcPayload.AkaVcts.Should().Equal(GeneralVct);
    }

    [Fact]
    public async Task VerifyAsync_WithExpectedTypeInNeitherClaim_ThrowsSecurityTokenException()
    {
        var payload = CreatePayload();
        payload["aka_vcts"] = new[] { GeneralVct };

        var act = () => CreateVerifier().VerifyAsync(Present(payload), ValidationParameters, expectedVctType: "urn:example:other");

        await act.Should().ThrowAsync<SecurityTokenException>();
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[\"" + Vct + "\"]")]
    [InlineData("[1]")]
    [InlineData("\"urn:example:eudi:pid\"")]
    public async Task VerifyAsync_WithMalformedAkaVcts_ThrowsSecurityTokenException(string akaVctsJson)
    {
        var payload = CreatePayload();
        payload["aka_vcts"] = JsonSerializer.Deserialize<JsonElement>(akaVctsJson);

        var act = () => CreateVerifier().VerifyAsync(Present(payload), ValidationParameters);

        await act.Should().ThrowAsync<SecurityTokenException>();
    }

    [Fact]
    public async Task VerifyAsync_WithSelectivelyDisclosedAkaVcts_ThrowsSecurityTokenException()
    {
        var payload = CreatePayload();
        payload["aka_vcts"] = new[] { GeneralVct };

        var act = () => CreateVerifier().VerifyAsync(
            Present(payload, new
            {
                aka_vcts = true
            }), ValidationParameters, expectedVctType: GeneralVct);

        await act.Should().ThrowAsync<SecurityTokenException>();
    }

    [Fact]
    public async Task VerifyAsync_WithValidClaimPaths_Succeeds()
    {
        var payload = CreatePayload();
        payload["nationalities"] = new[] { "British", "Betelgeusian" };
        var policy = PolicyFor("""[{ "path": ["given_name"], "mandatory": true }, { "path": ["nationalities", null] }, { "path": ["nationalities", 0] }]""");

        var result = await CreateVerifier().VerifyAsync(Present(payload), ValidationParameters, verificationPolicy: policy);

        result.VerifiableCredentialType.Should().Be(Vct);
    }

    [Fact]
    public async Task VerifyAsync_WithMandatoryClaimAbsent_ThrowsSecurityTokenException()
    {
        var policy = PolicyFor("""[{ "path": ["family_name"], "mandatory": true }]""");

        var act = () => CreateVerifier().VerifyAsync(Present(CreatePayload()), ValidationParameters, verificationPolicy: policy);

        await act.Should().ThrowAsync<SecurityTokenException>();
    }

    [Fact]
    public async Task VerifyAsync_WithMandatoryClaimWithheld_Succeeds()
    {
        var policy = PolicyFor("""[{ "path": ["given_name"], "mandatory": true }]""");
        var presentation = Present(CreatePayload(), new
        {
            given_name = true
        }, disclose: false);

        var result = await CreateVerifier().VerifyAsync(presentation, ValidationParameters, verificationPolicy: policy);

        result.ClaimsPrincipal.FindFirst("given_name").Should().BeNull();
    }

    [Theory]
    [InlineData("never", true)]
    [InlineData("always", false)]
    public async Task VerifyAsync_WithSdRuleViolated_ThrowsSecurityTokenException(string sd, bool disclosable)
    {
        var policy = PolicyFor($$"""[{ "path": ["given_name"], "sd": "{{sd}}" }]""");
        var presentation = Present(CreatePayload(), disclosable ? new
        {
            given_name = true
        } : null);

        var act = () => CreateVerifier().VerifyAsync(presentation, ValidationParameters, verificationPolicy: policy);

        await act.Should().ThrowAsync<SecurityTokenException>();
    }

    [Theory]
    [InlineData("always", true)]
    [InlineData("never", false)]
    public async Task VerifyAsync_WithSdRuleMet_Succeeds(string sd, bool disclosable)
    {
        var policy = PolicyFor($$"""[{ "path": ["given_name"], "sd": "{{sd}}" }]""");
        var presentation = Present(CreatePayload(), disclosable ? new
        {
            given_name = true
        } : null);

        var result = await CreateVerifier().VerifyAsync(presentation, ValidationParameters, verificationPolicy: policy);

        result.ClaimsPrincipal.FindFirst("given_name")!.Value.Should().Be("Arthur");
    }

    [Fact]
    public async Task VerifyAsync_WithPathThroughNonArray_ThrowsSecurityTokenException()
    {
        var policy = PolicyFor("""[{ "path": ["given_name", null] }]""");

        var act = () => CreateVerifier().VerifyAsync(Present(CreatePayload()), ValidationParameters, verificationPolicy: policy);

        await act.Should().ThrowAsync<SecurityTokenException>();
    }

    [Fact]
    public async Task VerifyAsync_WithInheritedMandatoryClaimAbsent_ThrowsSecurityTokenException()
    {
        const string baseUrl = "https://credentials.example.com/pid";
        var responses = new Dictionary<string, HttpResponseMessage>
        {
            [baseUrl] = VcMetadataTestHelpers.CreateJsonResponse(
                $$"""{ "vct": "{{baseUrl}}", "claims": [{ "path": ["family_name"], "mandatory": true }] }""")
        };
        var options = new TypeMetadataResolverOptions();
        options.LocalTypeMetadataByVct[Vct] =
            $$"""{ "vct": "{{Vct}}", "extends": "{{baseUrl}}", "claims": [{ "path": ["family_name"], "sd": "never" }] }""";
        var policy = new SdJwtVcVerificationPolicy
        {
            RequireTypeMetadata = true,
            TypeMetadataResolver = new TypeMetadataResolver(
                new HttpClient(new VcMetadataTestHelpers.StubHttpHandler(responses)), options)
        };

        var act = () => CreateVerifier().VerifyAsync(Present(CreatePayload()), ValidationParameters, verificationPolicy: policy);

        (await act.Should().ThrowAsync<SecurityTokenException>()).WithMessage("*family_name*");
    }

    [Fact]
    public async Task ResolveAsync_WithTextDirection_ExposesDir()
    {
        var options = new TypeMetadataResolverOptions();
        options.LocalTypeMetadataByVct[Vct] =
            $$"""{ "vct": "{{Vct}}", "display": [{ "locale": "ar", "name": "ID", "dir": "rtl" }] }""";

        var result = await new TypeMetadataResolver(new HttpClient(), options).ResolveAsync(Vct);

        result.Metadata.Display![0].Direction.Should().Be("rtl");
    }

    [Fact]
    public async Task VerifyAsync_WithoutIssOrX5c_ThrowsSecurityTokenException()
    {
        var payload = CreatePayload();
        payload.Remove("iss");

        var act = () => CreateVerifier().VerifyAsync(Present(payload), ValidationParameters);

        await act.Should().ThrowAsync<SecurityTokenException>();
    }

    [Fact]
    public async Task VerifyAsync_WithX5cAndNoIss_Succeeds()
    {
        var header = new JwtHeader(new SigningCredentials(IssuerSigningKey, IssuerSigningAlgorithm))
        {
            ["typ"] = "dc+sd-jwt",
            ["x5c"] = new[] { "MIIB" }
        };
        var token = new JwtSecurityTokenHandler().WriteToken(
            new JwtSecurityToken(header, new JwtPayload { ["vct"] = Vct, ["given_name"] = "Arthur" }));

        var result = await CreateVerifier().VerifyAsync(token + "~", ValidationParameters);

        result.SdJwtVcPayload.Issuer.Should().BeNull();
    }

    [Theory]
    [InlineData("""[{ "path": ["nationalities", 1], "sd": "always", "mandatory": true }]""", true)]
    [InlineData("""[{ "path": ["nationalities", null], "sd": "always" }]""", true)]
    [InlineData("""[{ "path": ["nationalities", 1], "sd": "never" }]""", false)]
    [InlineData("""[{ "path": ["nationalities", 2], "mandatory": true }]""", false)]
    public async Task VerifyAsync_WithWithheldArrayElements_EvaluatesIssuedPositions(string claimsJson, bool isValid)
    {
        var payload = CreatePayload();
        payload["nationalities"] = new[] { "British", "Betelgeusian" };
        var presentation = Present(payload, new
        {
            nationalities = new[] { true, true }
        }, disclose: false);

        var act = () => CreateVerifier().VerifyAsync(presentation, ValidationParameters, verificationPolicy: PolicyFor(claimsJson));

        if (isValid)
        {
            await act.Should().NotThrowAsync();
        }
        else
        {
            await act.Should().ThrowAsync<SecurityTokenException>();
        }
    }

    [Theory]
    [InlineData("given_name", true)]
    [InlineData("family_name", false)]
    public async Task VerifyJsonSerializationAsync_WithMandatoryClaim_ValidatesClaimMetadata(string claimName, bool isValid)
    {
        var policy = PolicyFor($$"""[{ "path": ["{{claimName}}"], "mandatory": true }]""");
        var json = JsonSerializer.Serialize(
            SdJwtJsonSerializer.ToFlattenedJsonSerialization(Present(CreatePayload())), SdJwtConstants.DefaultJsonSerializerOptions);

        var act = () => CreateVerifier().VerifyJsonSerializationAsync(json, ValidationParameters, verificationPolicy: policy);

        if (isValid)
        {
            await act.Should().NotThrowAsync();
        }
        else
        {
            await act.Should().ThrowAsync<SecurityTokenException>();
        }
    }

    private string PresentWithTyp(string typ)
    {
        var output = new SdIssuer(IssuerSigningKey, IssuerSigningAlgorithm).Issue(
            CreatePayload(), new SdIssuanceOptions(), null, typ);
        return new SdJwtHolder(output.Issuance).CreatePresentation(_ => true, null, null, null);
    }

    private static string ToJson(string presentation) => JsonSerializer.Serialize(
        SdJwtJsonSerializer.ToFlattenedJsonSerialization(presentation), SdJwtConstants.DefaultJsonSerializerOptions);

    [Fact]
    public async Task VerifyAsync_WithLegacyTypAndDefaultPolicy_Throws()
    {
        var act = () => CreateVerifier().VerifyAsync(PresentWithTyp("vc+sd-jwt"), ValidationParameters);

        await act.Should().ThrowAsync<SecurityTokenException>().WithMessage("*typ*");
    }

    [Fact]
    public async Task VerifyAsync_WithLegacyTypAndOptIn_Succeeds()
    {
        var policy = new SdJwtVcVerificationPolicy { AcceptLegacyTyp = true };

        var result = await CreateVerifier().VerifyAsync(
            PresentWithTyp("vc+sd-jwt"), ValidationParameters, verificationPolicy: policy);

        result.VerifiableCredentialType.Should().Be(Vct);
    }

    [Theory]
    [InlineData("vc+sd-jwt", false, false)]
    [InlineData("vc+sd-jwt", true, true)]
    [InlineData("dc+sd-jwt", false, true)]
    [InlineData("JWT", true, false)]
    public async Task VerifyJsonSerializationAsync_WithTyp_AppliesTypPolicy(string typ, bool acceptLegacyTyp, bool isValid)
    {
        var policy = new SdJwtVcVerificationPolicy { AcceptLegacyTyp = acceptLegacyTyp };

        var act = () => CreateVerifier().VerifyJsonSerializationAsync(
            ToJson(PresentWithTyp(typ)), ValidationParameters, verificationPolicy: policy);

        if (isValid)
            await act.Should().NotThrowAsync();
        else
            await act.Should().ThrowAsync<SecurityTokenException>().WithMessage("*typ*");
    }
}
