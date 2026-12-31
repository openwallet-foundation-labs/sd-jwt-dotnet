using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Holder;
using SdJwt.Net.Issuer;
using SdJwt.Net.Models;
using SdJwt.Net.Oid4Vp.Models;
using SdJwt.Net.Oid4Vp.Verifier;
using SdJwt.Net.Vc.Issuer;
using SdJwt.Net.Vc.Models;
using Xunit;
using PexConstraints = SdJwt.Net.PresentationExchange.Models.Constraints;
using PexDefinition = SdJwt.Net.PresentationExchange.Models.PresentationDefinition;
using PexField = SdJwt.Net.PresentationExchange.Models.Field;
using PexFilter = SdJwt.Net.PresentationExchange.Models.FieldFilter;
using PexInputDescriptor = SdJwt.Net.PresentationExchange.Models.InputDescriptor;

namespace SdJwt.Net.Oid4Vp.Tests.Verifier;

/// <summary>
/// Checks DIF Presentation Exchange field constraints against verified SD-JWT VC presentations.
/// </summary>
public sealed class VpTokenValidatorPresentationExchangeTests : IDisposable
{
    private const string Vct = "urn:eudi:pid:de:1";
    private const string Issuer = "https://issuer.example.com";
    private const string ClientId = "https://verifier.example.com";
    private const string Nonce = "test-nonce-0123456789";

    private readonly ECDsa _issuerEcdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _holderEcdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly SecurityKey _issuerKey;
    private readonly SecurityKey _holderKey;

    public VpTokenValidatorPresentationExchangeTests()
    {
        _issuerKey = new ECDsaSecurityKey(_issuerEcdsa) { KeyId = "issuer-key" };
        _holderKey = new ECDsaSecurityKey(_holderEcdsa) { KeyId = "holder-key" };
    }

    public void Dispose()
    {
        _issuerEcdsa.Dispose();
        _holderEcdsa.Dispose();
    }

    [Theory]
    [InlineData("$.given_name")]
    [InlineData("$.vct")]
    [InlineData("$.address")]
    [InlineData("$.address.locality")]
    [InlineData("$['address']['locality']")]
    [InlineData("$.address.geo.country")]
    [InlineData("$.nationalities[0]")]
    [InlineData("$.nationalities[*]")]
    [InlineData("$.degrees[1].type")]
    [InlineData("$.degrees[*].honours")]
    public async Task ValidateAsync_WithResolvablePexPath_Succeeds(string path)
    {
        var result = await ValidateAsync(PexField.Create(path));

        result.IsValid.Should().BeTrue(result.Error);
    }

    [Theory]
    [InlineData("$.missing")]
    [InlineData("$.address.missing")]
    [InlineData("$.given_name.locality")]
    [InlineData("$.nationalities[2]")]
    [InlineData("$.degrees[*].missing")]
    [InlineData("$.json_text.locality")]
    public async Task ValidateAsync_WithUnresolvablePexPath_Fails(string path)
    {
        var result = await ValidateAsync(PexField.Create(path));

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("constraints_not_satisfied");
    }

    public static TheoryData<string, PexFilter> MatchingFilters => new()
    {
        { "$.address.locality", PexFilter.CreateConst("Berlin") },
        { "$.address", PexFilter.CreateType("object") },
        { "$.nationalities", PexFilter.CreateType("array") },
        { "$.nationalities[1]", PexFilter.CreateConst("FR") },
        { "$.level", PexFilter.CreateType("number") },
        { "$.level", PexFilter.CreateType("integer") },
        { "$.level", PexFilter.CreateRange(minimum: 3, maximum: 3) },
        { "$.level", PexFilter.CreateConst(3) },
        { "$.score", PexFilter.CreateRange(minimum: 1.0, maximum: 2.0) },
        { "$.verified", PexFilter.CreateType("boolean") },
        { "$.verified", PexFilter.CreateConst(true) },
        { "$.degrees[1].honours", PexFilter.CreateConst(true) }
    };

    public static TheoryData<string, PexFilter> NonMatchingFilters => new()
    {
        { "$.address.locality", PexFilter.CreateConst("Paris") },
        { "$.address", PexFilter.CreateType("string") },
        { "$.nationalities", PexFilter.CreateType("string") },
        { "$.nationalities[0]", PexFilter.CreateConst("FR") },
        { "$.level", PexFilter.CreateType("string") },
        { "$.level", PexFilter.CreateRange(minimum: 4) },
        { "$.level", new PexFilter { Minimum = 4 } },
        { "$.score", PexFilter.CreateType("integer") },
        { "$.verified", PexFilter.CreateType("string") },
        { "$.verified", PexFilter.CreateConst(false) },
        { "$.numeric_text", PexFilter.CreateType("number") }
    };

    [Theory]
    [MemberData(nameof(MatchingFilters))]
    public async Task ValidateAsync_WithMatchingPexFilter_Succeeds(string path, PexFilter filter)
    {
        var result = await ValidateAsync(PexField.Create(path, filter));

        result.IsValid.Should().BeTrue(result.Error);
    }

    [Theory]
    [MemberData(nameof(NonMatchingFilters))]
    public async Task ValidateAsync_WithNonMatchingPexFilter_Fails(string path, PexFilter filter)
    {
        var result = await ValidateAsync(PexField.Create(path, filter));

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("constraints_not_satisfied");
    }

    [Theory]
    [InlineData("given_name", "$.given_name")]
    [InlineData("locality", "$.address.locality")]
    [InlineData("level", "$.level")]
    [InlineData("verified", "$.verified")]
    public async Task ValidateAsync_WithUndisclosedPexClaim_Fails(string undisclosed, string path)
    {
        var result = await ValidateAsync(
            PexField.Create(path),
            disclosure => disclosure.ClaimName != undisclosed);

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("constraints_not_satisfied");
    }

    [Fact]
    public async Task ValidateAsync_WithNoArrayElementDisclosedForPexPath_Fails()
    {
        var result = await ValidateAsync(
            PexField.Create("$.nationalities[0]"),
            disclosure => !string.IsNullOrEmpty(disclosure.ClaimName));

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("constraints_not_satisfied");
    }

    [Fact]
    public async Task ValidateAsync_WithNestedPexPathAndGenericVerifier_Succeeds()
    {
        var result = await ValidateAsync(
            PexField.Create("$.address.locality"),
            useSdJwtVcValidation: false);

        result.IsValid.Should().BeTrue(result.Error);
    }

    [Fact]
    public async Task ValidateAsync_WithNestedPexPathsAcrossTwoTokens_ChecksEachMappedToken()
    {
        var field = PexField.Create("$.address.locality");
        var complete = CreatePresentation(_ => true);
        var withheld = CreatePresentation(disclosure => disclosure.ClaimName != "locality");

        var bothDisclosed = await ValidateAsync(field, [complete, complete], ["$[0]", "$[1]"]);
        var secondWithheld = await ValidateAsync(field, [complete, withheld], ["$[0]", "$[1]"]);

        bothDisclosed.IsValid.Should().BeTrue(bothDisclosed.Error);
        secondWithheld.IsValid.Should().BeFalse();
        secondWithheld.Error.Should().Contain("input-1");
    }

    [Theory]
    [InlineData("required", true)]
    [InlineData("required", false)]
    [InlineData("preferred", true)]
    [InlineData("preferred", false)]
    public async Task ValidateAsync_WithPexLimitDisclosure_AcceptsSdJwt(string limitDisclosure, bool useSdJwtVcValidation)
    {
        var result = await ValidateAsync(
            PexField.Create("$.address.locality"),
            [CreatePresentation(disclosure => disclosure.ClaimName == "locality")],
            ["$"],
            useSdJwtVcValidation,
            limitDisclosure);

        result.IsValid.Should().BeTrue(result.Error);
    }

    [Fact]
    public async Task ValidateAsync_WithRequiredPexLimitDisclosureAcrossTwoTokens_Succeeds()
    {
        var token = CreatePresentation(_ => true);

        var result = await ValidateAsync(
            PexField.Create("$.given_name"), [token, token], ["$[0]", "$[1]"], limitDisclosure: "required");

        result.IsValid.Should().BeTrue(result.Error);
    }

    [Fact]
    public async Task ValidateAsync_WithRequiredPexLimitDisclosureAndUndisclosedClaim_Fails()
    {
        var result = await ValidateAsync(
            PexField.Create("$.given_name"),
            [CreatePresentation(disclosure => disclosure.ClaimName != "given_name")],
            ["$"],
            limitDisclosure: "required");

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("constraints_not_satisfied");
    }

    [Fact]
    public async Task ValidateAsync_WithPexDefinition_KeepsClaimsAsStrings()
    {
        var result = await ValidateAsync(PexField.Create("$.given_name"));

        result.IsValid.Should().BeTrue(result.Error);
        var claims = result.ValidatedTokens[0].Claims;
        claims["given_name"].Should().Be("Erika");
        claims["level"].Should().Be("3");
        claims["verified"].Should().Be("True");
        claims["address"].Should().BeOfType<string>().Which.Should().StartWith("{");
        claims["nationalities"].Should().Be("""["DE","FR"]""");
    }

    private Task<VpTokenValidationResult> ValidateAsync(
        PexField field,
        Func<Disclosure, bool>? disclose = null,
        bool useSdJwtVcValidation = true) =>
        ValidateAsync(field, [CreatePresentation(disclose ?? (_ => true))], ["$"], useSdJwtVcValidation);

    private Task<VpTokenValidationResult> ValidateAsync(
        PexField field,
        string[] tokens,
        string[] descriptorPaths,
        bool useSdJwtVcValidation = true,
        string? limitDisclosure = null)
    {
        var constraints = PexConstraints.Create(field);
        constraints.LimitDisclosure = limitDisclosure;
        var response = new AuthorizationResponse
        {
            VpToken = tokens,
            PresentationSubmission = new PresentationSubmission
            {
                Id = "submission",
                DefinitionId = "definition",
                DescriptorMap = descriptorPaths
                    .Select((path, index) => new InputDescriptorMapping
                    {
                        Id = $"input-{index}",
                        Format = Oid4VpConstants.SdJwtVcFormat,
                        Path = path
                    })
                    .ToArray()
            }
        };
        var options = VpTokenValidationOptions.CreateForOid4Vp(ClientId);
        options.ValidIssuers = [Issuer];
        options.ExpectedPresentationExchangeDefinition = new PexDefinition
        {
            Id = "definition",
            InputDescriptors = descriptorPaths
                .Select((_, index) => new PexInputDescriptor
                {
                    Id = $"input-{index}",
                    Constraints = constraints
                })
                .ToArray()
        };

        return new VpTokenValidator(_ => Task.FromResult(_issuerKey), useSdJwtVcValidation)
            .ValidateAsync(response, Nonce, options);
    }

    private string CreatePresentation(Func<Disclosure, bool> disclose)
    {
        var now = DateTimeOffset.UtcNow;
        var payload = new SdJwtVcPayload
        {
            Issuer = Issuer,
            IssuedAt = now.ToUnixTimeSeconds(),
            ExpiresAt = now.AddHours(1).ToUnixTimeSeconds(),
            AdditionalData = new Dictionary<string, object>
            {
                ["given_name"] = "Erika",
                ["address"] = new
                {
                    locality = "Berlin",
                    postal_code = "10115",
                    geo = new
                    {
                        country = "DE"
                    }
                },
                ["nationalities"] = new[] { "DE", "FR" },
                ["degrees"] = new object[]
                {
                    new { type = "Bachelor" },
                    new { type = "Master", honours = true }
                },
                ["level"] = 3,
                ["score"] = 1.5,
                ["verified"] = true,
                ["numeric_text"] = "3",
                ["json_text"] = """{"locality":"Berlin"}"""
            }
        };
        var issuance = new SdJwtVcIssuer(_issuerKey, SecurityAlgorithms.EcdsaSha256).Issue(
            Vct,
            payload,
            new SdIssuanceOptions
            {
                DisclosureStructure = new
                {
                    given_name = true,
                    address = new
                    {
                        locality = true
                    },
                    nationalities = new[] { true, true },
                    level = true,
                    verified = true
                }
            },
            JsonWebKeyConverter.ConvertFromSecurityKey(new ECDsaSecurityKey(_holderEcdsa) { KeyId = "holder-key" }));

        return new SdJwtHolder(issuance.Issuance).CreatePresentation(
            disclose,
            new JwtPayload
            {
                [JwtRegisteredClaimNames.Aud] = ClientId,
                [JwtRegisteredClaimNames.Iat] = now.ToUnixTimeSeconds(),
                [JwtRegisteredClaimNames.Nonce] = Nonce
            },
            _holderKey,
            SecurityAlgorithms.EcdsaSha256);
    }
}
