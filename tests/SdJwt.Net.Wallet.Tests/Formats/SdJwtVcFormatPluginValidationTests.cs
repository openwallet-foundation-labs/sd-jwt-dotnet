using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using Moq;
using SdJwt.Net.Issuer;
using SdJwt.Net.Vc.Metadata;
using SdJwt.Net.Wallet.Core;
using SdJwt.Net.Wallet.Formats;
using SdJwt.Net.Wallet.Protocols;
using SdJwt.Net.Wallet.Storage;
using Xunit;

namespace SdJwt.Net.Wallet.Tests.Formats;

/// <summary>
/// Tests that SD-JWT VC validation checks the issuer signature on every path into the wallet.
/// </summary>
public sealed class SdJwtVcFormatPluginValidationTests : IDisposable
{
    private const string Issuer = "https://issuer.example.com";

    private readonly ECDsa _issuerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _attackerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly InMemoryCredentialStore _store = new();

    public void Dispose()
    {
        _issuerKey.Dispose();
        _attackerKey.Dispose();
    }

    [Fact]
    public async Task ValidateAsync_WithoutKeyProvider_ReturnsInvalid()
    {
        var result = await ValidateAsync(new SdJwtVcFormatPlugin(), Issue(_issuerKey));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle().Which.Should().Contain("signature");
    }

    [Fact]
    public async Task ValidateAsync_WithoutKeyProviderAndSignatureCheckDisabled_ReturnsValid()
    {
        var plugin = new SdJwtVcFormatPlugin();
        var parsed = await plugin.ParseAsync(Issue(_issuerKey));

        var result = await plugin.ValidateAsync(parsed, new ValidationContext { ValidateSignature = false });

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ValidateAsync_WithIssuerSignature_ReturnsValid()
    {
        var result = await ValidateAsync(CreatePlugin(), Issue(_issuerKey));

        result.IsValid.Should().BeTrue(string.Join("; ", result.Errors!));
    }

    [Fact]
    public async Task ValidateAsync_WithForgedSignature_ReturnsInvalid()
    {
        var result = await ValidateAsync(CreatePlugin(), Issue(_attackerKey));

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ValidateAsync_WithDisclosureThatIssuerDidNotSign_ReturnsInvalid()
    {
        var foreignDisclosure = Issue(_issuerKey).Split('~')[1];

        var result = await ValidateAsync(CreatePlugin(), Issue(_issuerKey) + foreignDisclosure + "~");

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ValidateAsync_WhenKeyResolverFails_ReturnsInvalid()
    {
        var resolver = new Mock<IJwtVcIssuerSigningKeyResolver>();
        resolver.Setup(r => r.ResolveSigningKeyAsync(It.IsAny<JwtSecurityToken>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SecurityTokenException("untrusted issuer"));

        var result = await ValidateAsync(new SdJwtVcFormatPlugin(resolver.Object), Issue(_issuerKey));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle().Which.Should().Contain("untrusted issuer");
    }

    [Fact]
    public async Task ValidateAsync_WhenCallerCancels_ThrowsOperationCanceled()
    {
        using var source = new CancellationTokenSource();
        var resolver = new Mock<IJwtVcIssuerSigningKeyResolver>();
        resolver.Setup(r => r.ResolveSigningKeyAsync(It.IsAny<JwtSecurityToken>(), source.Token))
            .Callback(source.Cancel)
            .ThrowsAsync(new OperationCanceledException(source.Token));
        var plugin = new SdJwtVcFormatPlugin(resolver.Object);
        var parsed = await plugin.ParseAsync(Issue(_issuerKey));

        var act = () => plugin.ValidateAsync(parsed, new ValidationContext(), source.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("issuer")]
    [InlineData("type")]
    [InlineData("expiry")]
    public async Task ValidateAsync_WithParsedValueThatWasNotSigned_ReturnsInvalid(string changed)
    {
        var plugin = CreatePlugin();
        var parsed = await plugin.ParseAsync(Issue(_issuerKey));
        switch (changed)
        {
            case "issuer":
                parsed.Issuer = "https://other.example.com";
                break;
            case "type":
                parsed.Type = "https://credentials.example.com/other";
                break;
            default:
                parsed.ExpiresAt = parsed.ExpiresAt!.Value.AddYears(1);
                break;
        }

        var result = await plugin.ValidateAsync(parsed, new ValidationContext());

        result.IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(-1, 1440, true)]
    [InlineData(2, 1440, true)]
    [InlineData(10, 1440, false)]
    [InlineData(-1440, -1, false)]
    public async Task ValidateAsync_ChecksValidityPeriod(int issuedInMinutes, int expiresInMinutes, bool expectedValid)
    {
        var now = DateTimeOffset.UtcNow;
        var credential = Issue(_issuerKey, now.AddMinutes(issuedInMinutes), now.AddMinutes(expiresInMinutes));

        var result = await ValidateAsync(CreatePlugin(), credential);

        result.IsValid.Should().Be(expectedValid);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoreCredentialAsync_StoresOnlyCredentialsSignedByIssuer(bool forged)
    {
        var plugin = CreatePlugin();
        var wallet = CreateWallet(plugin);
        var parsed = await plugin.ParseAsync(Issue(forged ? _attackerKey : _issuerKey));

        var act = () => wallet.StoreCredentialAsync(parsed);

        await ShouldStoreOnlyAuthenticAsync(act, forged);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PollDeferredCredentialAsync_StoresOnlyCredentialsSignedByIssuer(bool forged)
    {
        var issued = new IssuanceResult
        {
            IsSuccessful = true,
            Credentials = [new StoredCredential { Format = "dc+sd-jwt", RawCredential = Issue(forged ? _attackerKey : _issuerKey) }]
        };
        var adapter = new Mock<IOid4VciAdapter>();
        adapter.Setup(a => a.PollDeferredCredentialAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(issued);
        var wallet = CreateWallet(CreatePlugin(), adapter.Object);

        var act = () => wallet.PollDeferredCredentialAsync("https://issuer.example.com/deferred", "tx-1", "token");

        await ShouldStoreOnlyAuthenticAsync(act, forged);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ValidateCredentialAsync_ChecksSignatureOfStoredCredential(bool forged)
    {
        var id = await _store.StoreAsync(
            new StoredCredential { Format = "dc+sd-jwt", RawCredential = Issue(forged ? _attackerKey : _issuerKey) });

        var result = await CreateWallet(CreatePlugin()).ValidateCredentialAsync(id);

        result.IsValid.Should().Be(!forged);
    }

    private async Task ShouldStoreOnlyAuthenticAsync(Func<Task> act, bool forged)
    {
        if (forged)
        {
            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*signature is not valid*");
        }
        else
        {
            await act.Should().NotThrowAsync();
        }

        (await _store.ListAllAsync()).Should().HaveCount(forged ? 0 : 1);
    }

    private GenericWallet CreateWallet(SdJwtVcFormatPlugin plugin, IOid4VciAdapter? adapter = null) =>
        new(_store, Mock.Of<IKeyManager>(), [plugin], new WalletOptions { Oid4VciAdapter = adapter });

    private SdJwtVcFormatPlugin CreatePlugin()
    {
        var resolver = new Mock<IJwtVcIssuerSigningKeyResolver>();
        resolver.Setup(r => r.ResolveSigningKeyAsync(It.IsAny<JwtSecurityToken>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ECDsaSecurityKey(_issuerKey));
        return new SdJwtVcFormatPlugin(resolver.Object);
    }

    private static async Task<ValidationResult> ValidateAsync(SdJwtVcFormatPlugin plugin, string credential) =>
        await plugin.ValidateAsync(await plugin.ParseAsync(credential), new ValidationContext());

    private static string Issue(ECDsa key, DateTimeOffset? issuedAt = null, DateTimeOffset? expiresAt = null)
    {
        var claims = new JwtPayload
        {
            ["iss"] = Issuer,
            ["vct"] = "https://credentials.example.com/pid",
            ["iat"] = (issuedAt ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds(),
            ["exp"] = (expiresAt ?? DateTimeOffset.UtcNow.AddDays(1)).ToUnixTimeSeconds(),
            ["family_name"] = "Doe"
        };
        return new SdIssuer(new ECDsaSecurityKey(key), SecurityAlgorithms.EcdsaSha256)
            .Issue(claims, new SdIssuanceOptions { DisclosureStructure = new { family_name = true } }, tokenType: "dc+sd-jwt")
            .Issuance;
    }
}
