using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Holder;
using SdJwt.Net.Issuer;
using SdJwt.Net.Models;
using SdJwt.Net.Oid4Vp.Models;
using SdJwt.Net.Oid4Vp.Models.Dcql;
using SdJwt.Net.Oid4Vp.Models.Dcql.Formats;
using SdJwt.Net.Oid4Vp.Verifier;
using SdJwt.Net.Vc.Issuer;
using SdJwt.Net.Vc.Models;
using Xunit;

namespace SdJwt.Net.Oid4Vp.Tests.Verifier;

/// <summary>
/// Checks DCQL claims path pointers (OpenID4VP 1.0, Section 7) against verified SD-JWT VC presentations.
/// </summary>
public sealed class VpTokenValidatorDcqlClaimPathTests : IDisposable
{
    private const string Vct = "urn:eudi:pid:de:1";
    private const string Issuer = "https://issuer.example.com";
    private const string ClientId = "https://verifier.example.com";
    private const string Nonce = "test-nonce-0123456789";

    private readonly ECDsa _issuerEcdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _holderEcdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly SecurityKey _issuerKey;
    private readonly SecurityKey _holderKey;

    public VpTokenValidatorDcqlClaimPathTests()
    {
        _issuerKey = new ECDsaSecurityKey(_issuerEcdsa) { KeyId = "issuer-key" };
        _holderKey = new ECDsaSecurityKey(_holderEcdsa) { KeyId = "holder-key" };
    }

    public void Dispose()
    {
        _issuerEcdsa.Dispose();
        _holderEcdsa.Dispose();
    }

    public static TheoryData<object[]> ResolvablePaths => new()
    {
        new object[] { "given_name" },
        new object[] { "address" },
        new object[] { "address", "locality" },
        new object[] { "address", "geo", "country" },
        new object[] { "nationalities", null! },
        new object[] { "nationalities", 1 },
        new object[] { "nationalities", 1L },
        new object[] { "degrees", null!, "type" },
        new object[] { "degrees", null!, "honours" },
        new object[] { "degrees", 1, "type" }
    };

    public static TheoryData<object[]> UnresolvablePaths => new()
    {
        new object[] { "missing" },
        new object[] { "address", "missing" },
        new object[] { "address", null! },
        new object[] { "address", 0 },
        new object[] { "given_name", "locality" },
        new object[] { "given_name", null! },
        new object[] { "nationalities", 2 },
        new object[] { "nationalities", 3_000_000_000L },
        new object[] { "nationalities", "DE" },
        new object[] { "degrees", null!, "missing" },
        new object[] { "empty", null! },
        new object[] { "json_text", "locality" }
    };

    [Theory]
    [MemberData(nameof(ResolvablePaths))]
    public async Task ValidateAsync_WithResolvableDcqlPath_Succeeds(object[] path)
    {
        var result = await ValidateAsync(new DcqlClaimsQuery { Path = path });

        result.IsValid.Should().BeTrue(result.Error);
    }

    [Theory]
    [MemberData(nameof(UnresolvablePaths))]
    public async Task ValidateAsync_WithUnresolvableDcqlPath_Fails(object[] path)
    {
        var result = await ValidateAsync(new DcqlClaimsQuery { Path = path });

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("required DCQL claim");
    }

    [Fact]
    public async Task ValidateAsync_WithNestedDcqlPathAndGenericVerifier_Succeeds()
    {
        var result = await ValidateAsync(
            new DcqlClaimsQuery { Path = ["address", "locality"] },
            useSdJwtVcValidation: false);

        result.IsValid.Should().BeTrue(result.Error);
    }

    [Fact]
    public async Task ValidateAsync_WithUndisclosedNestedClaim_Fails()
    {
        var result = await ValidateAsync(
            new DcqlClaimsQuery { Path = ["address", "locality"] },
            disclosure => disclosure.ClaimName != "locality");

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("required DCQL claim");
    }

    [Fact]
    public async Task ValidateAsync_WithNoArrayElementDisclosed_Fails()
    {
        var result = await ValidateAsync(
            new DcqlClaimsQuery { Path = ["nationalities", null!] },
            disclosure => !string.IsNullOrEmpty(disclosure.ClaimName));

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("required DCQL claim");
    }

    public static TheoryData<object[], object> MatchingValues => new()
    {
        { new object[] { "address", "locality" }, "Berlin" },
        { new object[] { "nationalities", null! }, "FR" },
        { new object[] { "degrees", null!, "type" }, "Master" },
        { new object[] { "level" }, 1 },
        { new object[] { "level" }, 1L },
        { new object[] { "verified" }, true }
    };

    public static TheoryData<object[], object> NonMatchingValues => new()
    {
        { new object[] { "address", "locality" }, "Paris" },
        { new object[] { "nationalities", null! }, "IT" },
        { new object[] { "nationalities", 0 }, "FR" },
        { new object[] { "level" }, 2 },
        { new object[] { "level" }, "1" },
        { new object[] { "verified" }, false },
        { new object[] { "verified" }, "True" },
        { new object[] { "address" }, "Berlin" }
    };

    [Theory]
    [MemberData(nameof(MatchingValues))]
    public async Task ValidateAsync_WithMatchingDcqlValue_Succeeds(object[] path, object expected)
    {
        var result = await ValidateAsync(new DcqlClaimsQuery { Path = path, Values = ["other", expected] });

        result.IsValid.Should().BeTrue(result.Error);
    }

    [Theory]
    [MemberData(nameof(NonMatchingValues))]
    public async Task ValidateAsync_WithNonMatchingDcqlValue_Fails(object[] path, object expected)
    {
        var result = await ValidateAsync(new DcqlClaimsQuery { Path = path, Values = [expected] });

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("does not satisfy DCQL values");
    }

    [Theory]
    [InlineData("""{ "path": ["given_name"] }""")]
    [InlineData("""{ "path": ["address", "locality"], "values": ["Berlin"] }""")]
    [InlineData("""{ "path": ["nationalities", null], "values": ["FR"] }""")]
    [InlineData("""{ "path": ["degrees", 1, "type"] }""")]
    [InlineData("""{ "path": ["level"], "values": [1] }""")]
    [InlineData("""{ "path": ["verified"], "values": [true] }""")]
    public async Task ValidateAsync_WithDcqlClaimLoadedFromJson_Succeeds(string claimJson)
    {
        var result = await ValidateAsync(JsonSerializer.Deserialize<DcqlClaimsQuery>(claimJson)!);

        result.IsValid.Should().BeTrue(result.Error);
    }

    [Fact]
    public async Task ValidateAsync_WithNestedPathInSecondClaimSet_Succeeds()
    {
        var query = CreateQuery(
            new DcqlClaimsQuery { Id = "region", Path = ["address", "region"] },
            new DcqlClaimsQuery { Id = "locality", Path = ["address", "locality"] });
        query.Credentials[0].ClaimSets = [["region"], ["locality"]];

        var result = await ValidateAsync(query, _ => true, useSdJwtVcValidation: true);

        result.IsValid.Should().BeTrue(result.Error);
    }

    private Task<VpTokenValidationResult> ValidateAsync(
        DcqlClaimsQuery claim,
        Func<Disclosure, bool>? disclose = null,
        bool useSdJwtVcValidation = true) =>
        ValidateAsync(CreateQuery(claim), disclose ?? (_ => true), useSdJwtVcValidation);

    private Task<VpTokenValidationResult> ValidateAsync(
        DcqlQuery query,
        Func<Disclosure, bool> disclose,
        bool useSdJwtVcValidation)
    {
        var response = AuthorizationResponse.SuccessWithDcql(new Dictionary<string, string[]>
        {
            ["pid"] = [CreatePresentation(disclose)]
        });
        var options = VpTokenValidationOptions.CreateForOid4Vp(ClientId);
        options.ValidIssuers = [Issuer];
        options.ExpectedDcqlQuery = query;

        return new VpTokenValidator(_ => Task.FromResult(_issuerKey), useSdJwtVcValidation)
            .ValidateAsync(response, Nonce, options);
    }

    private static DcqlQuery CreateQuery(params DcqlClaimsQuery[] claims) => new()
    {
        Credentials =
        [
            new DcqlCredentialQuery
            {
                Id = "pid",
                Format = Oid4VpConstants.SdJwtVcFormat,
                Meta = new SdJwtVcMeta { VctValues = [Vct] },
                Claims = claims
            }
        ]
    };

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
                ["empty"] = Array.Empty<string>(),
                ["level"] = 1,
                ["verified"] = true,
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
                    nationalities = new[] { true, true }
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
