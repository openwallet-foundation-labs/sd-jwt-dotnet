using FluentAssertions;
using Moq;
using SdJwt.Net.Eudiw.TrustFramework;
using SdJwt.Net.Wallet;
using SdJwt.Net.Wallet.Core;
using SdJwt.Net.Wallet.Protocols;
using SdJwt.Net.Wallet.Storage;
using Xunit;

namespace SdJwt.Net.Eudiw.Tests;

/// <summary>
/// Tests that <see cref="EudiWallet"/> applies its checks to every credential before it is stored.
/// </summary>
public class EudiWalletTrustTests
{
    private readonly InMemoryCredentialStore _store = new();

    [Theory]
    [InlineData("https://attacker.de")]
    [InlineData("https://pid.de.attacker.example")]
    [InlineData("https://issuer.example.com")]
    [InlineData("")]
    [InlineData(null)]
    public async Task StoreCredentialAsync_WithoutTrustValidator_RejectsAnyIssuer(string? issuer)
    {
        var wallet = CreateWallet();

        var act = () => wallet.StoreCredentialAsync(CreateParsed(issuer));

        await act.Should().ThrowAsync<EudiTrustException>();
        await StoreShouldBeEmptyAsync();
    }

    [Fact]
    public async Task StoreCredentialAsync_ThroughCredentialManagerInterface_AppliesTrustCheck()
    {
        ICredentialManager wallet = CreateWallet();

        var act = () => wallet.StoreCredentialAsync(CreateParsed("https://attacker.de"));

        await act.Should().ThrowAsync<EudiTrustException>();
        await StoreShouldBeEmptyAsync();
    }

    [Fact]
    public async Task StoreCredentialAsync_ThroughBaseClass_AppliesArfCheck()
    {
        GenericWallet wallet = CreateWallet(validateIssuerTrust: false);
        var credential = CreateParsed("https://issuer.example.com");
        credential.Type = "unknown.type";

        var act = () => wallet.StoreCredentialAsync(credential);

        await act.Should().ThrowAsync<ArfComplianceException>();
        await StoreShouldBeEmptyAsync();
    }

    [Fact]
    public async Task AcceptCredentialOfferAsync_WithUntrustedIssuer_StoresNothing()
    {
        var wallet = CreateWallet(CreateAdapter(CreateStored()));

        var act = () => wallet.AcceptCredentialOfferAsync(
            new CredentialOfferInfo { CredentialIssuer = "https://attacker.de", CredentialConfigurationIds = ["pid"] },
            new TokenExchangeOptions(),
            keyId: "key-1");

        await act.Should().ThrowAsync<EudiTrustException>();
        await StoreShouldBeEmptyAsync();
    }

    [Fact]
    public async Task PollDeferredCredentialAsync_WithUntrustedIssuer_StoresNothing()
    {
        var wallet = CreateWallet(CreateAdapter(CreateStored()));

        var act = () => wallet.PollDeferredCredentialAsync("https://attacker.de/deferred", "tx-1", "token");

        await act.Should().ThrowAsync<EudiTrustException>();
        await StoreShouldBeEmptyAsync();
    }

    [Fact]
    public async Task PollDeferredCredentialAsync_WithOneInvalidCredential_StoresNone()
    {
        var wallet = CreateWallet(
            CreateAdapter(CreateStored(), CreateStored() with
            {
                Type = "unknown.type"
            }),
            validateIssuerTrust: false);

        var act = () => wallet.PollDeferredCredentialAsync("https://issuer.example.com/deferred", "tx-1", "token");

        await act.Should().ThrowAsync<ArfComplianceException>();
        await StoreShouldBeEmptyAsync();
    }

    [Fact]
    public async Task CreatePresentationAsync_ThroughBaseClass_AppliesArfCheck()
    {
        var id = await _store.StoreAsync(CreateStored() with
        {
            Type = "unknown.type",
            BoundKeyId = "key-1"
        });
        GenericWallet wallet = CreateWallet();

        var act = () => wallet.CreatePresentationAsync(id, ["family_name"], "https://verifier.example.com", "nonce");

        await act.Should().ThrowAsync<ArfComplianceException>();
    }

    [Fact]
    public async Task StoreCredentialAsync_WithTrustValidationDisabled_StoresCredential()
    {
        var wallet = CreateWallet(validateIssuerTrust: false);

        var stored = await wallet.StoreCredentialAsync(CreateParsed("https://issuer.example.com"));

        (await _store.GetAsync(stored.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task StoreCredentialAsync_WithTrustedResult_StoresCredentialThatValidatorSaw()
    {
        StoredCredential? seen = null;
        var validator = CreateValidator(EuTrustValidationResult.Trusted("DE"), credential => seen = credential);
        var wallet = CreateWallet(validator: validator);

        var stored = await wallet.StoreCredentialAsync(CreateParsed(issuer: null));

        seen!.RawCredential.Should().Be("raw-credential");
        (await _store.GetAsync(stored.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task StoreCredentialAsync_WithUntrustedResult_ThrowsWithReason()
    {
        var wallet = CreateWallet(validator: CreateValidator(EuTrustValidationResult.Untrusted("unknown certificate")));

        var act = () => wallet.StoreCredentialAsync(CreateParsed("https://pid-provider.bundesdruckerei.de"));

        await act.Should().ThrowAsync<EudiTrustException>().WithMessage("*unknown certificate*");
        await StoreShouldBeEmptyAsync();
    }

    [Fact]
    public async Task StoreCredentialAsync_WhenValidatorReturnsNull_Rejects()
    {
        var wallet = CreateWallet(validator: CreateValidator(null!));

        var act = () => wallet.StoreCredentialAsync(CreateParsed("https://issuer.example.com"));

        await act.Should().ThrowAsync<EudiTrustException>();
        await StoreShouldBeEmptyAsync();
    }

    [Fact]
    public async Task PollDeferredCredentialAsync_WithTrustedResult_StoresCredential()
    {
        var wallet = CreateWallet(
            CreateAdapter(CreateStored()), validator: CreateValidator(EuTrustValidationResult.Trusted("DE")));

        await wallet.PollDeferredCredentialAsync("https://issuer.example.com/deferred", "tx-1", "token");

        (await _store.ListAllAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task ValidateIssuerTrustAsync_WithOnlyAnIssuerUrl_ReturnsUntrusted()
    {
        var wallet = CreateWallet(validator: CreateValidator(EuTrustValidationResult.Trusted("DE")));

#pragma warning disable CS0618 // The obsolete overload must stay fail-closed
        var result = await wallet.ValidateIssuerTrustAsync("https://pid-provider.bundesdruckerei.de");
#pragma warning restore CS0618

        result.IsTrusted.Should().BeFalse();
    }

    private static IEuIssuerTrustValidator CreateValidator(
        EuTrustValidationResult result,
        Action<StoredCredential>? onValidate = null)
    {
        var validator = new Mock<IEuIssuerTrustValidator>();
        validator.Setup(v => v.ValidateAsync(It.IsAny<StoredCredential>(), It.IsAny<CancellationToken>()))
            .Callback((StoredCredential credential, CancellationToken _) => onValidate?.Invoke(credential))
            .ReturnsAsync(result);
        return validator.Object;
    }

    private EudiWallet CreateWallet(
        IOid4VciAdapter? adapter = null,
        bool validateIssuerTrust = true,
        IEuIssuerTrustValidator? validator = null) =>
        new(_store, Mock.Of<IKeyManager>(), eudiOptions: new EudiWalletOptions
        {
            Oid4VciAdapter = adapter,
            ValidateIssuerTrust = validateIssuerTrust,
            IssuerTrustValidator = validator
        });

    private static IOid4VciAdapter CreateAdapter(params StoredCredential[] issued)
    {
        var result = new IssuanceResult { IsSuccessful = true, Credentials = issued };
        var adapter = new Mock<IOid4VciAdapter>();
        adapter.Setup(a => a.ResolveIssuerMetadataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, object>
            {
                ["token_endpoint"] = "https://attacker.de/token",
                ["credential_endpoint"] = "https://attacker.de/credential"
            });
        adapter.Setup(a => a.ExchangeTokenAsync(
                It.IsAny<string>(), It.IsAny<TokenExchangeOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TokenResult { IsSuccessful = true, AccessToken = "token" });
        adapter.Setup(a => a.RequestCredentialAsync(
                It.IsAny<string>(), It.IsAny<CredentialRequestOptions>(), It.IsAny<IKeyManager>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
        adapter.Setup(a => a.PollDeferredCredentialAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
        return adapter.Object;
    }

    private static ParsedCredential CreateParsed(string? issuer) => new()
    {
        Format = "mso_mdoc",
        Type = EudiwConstants.Pid.DocType,
        Issuer = issuer,
        RawCredential = "raw-credential"
    };

    private static StoredCredential CreateStored() => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Format = "mso_mdoc",
        Type = EudiwConstants.Pid.DocType,
        Issuer = "https://attacker.de",
        RawCredential = "raw-credential"
    };

    private async Task StoreShouldBeEmptyAsync() => (await _store.ListAllAsync()).Should().BeEmpty();
}
