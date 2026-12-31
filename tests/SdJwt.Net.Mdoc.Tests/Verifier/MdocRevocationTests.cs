using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FluentAssertions;
using SdJwt.Net.Mdoc.Cose;
using SdJwt.Net.Mdoc.Issuer;
using SdJwt.Net.Mdoc.Models;
using SdJwt.Net.Mdoc.Verifier;
using Xunit;

namespace SdJwt.Net.Mdoc.Tests.Verifier;

/// <summary>
/// Tests for mdoc MSO revocation checking support.
/// </summary>
public class MdocRevocationTests : TestBase
{
    [Fact]
    public void MdocVerificationOptions_VerifyRevocation_DefaultsFalse()
    {
        // Arrange & Act
        var options = new MdocVerificationOptions();

        // Assert
        options.VerifyRevocation.Should().BeFalse();
        options.RevocationProvider.Should().BeNull();
    }

    [Fact]
    public void MdocVerificationOptions_VerifyRevocation_CanBeEnabled()
    {
        // Arrange
        var provider = new TestRevocationProvider(isRevoked: false);

        // Act
        var options = new MdocVerificationOptions
        {
            VerifyRevocation = true,
            RevocationProvider = provider
        };

        // Assert
        options.VerifyRevocation.Should().BeTrue();
        options.RevocationProvider.Should().NotBeNull();
    }

    [Fact]
    public void MdocVerificationResult_RevocationCheckPassed_DefaultsTrue()
    {
        // Arrange & Act
        var result = new MdocVerificationResult();

        // Assert
        result.RevocationCheckPassed.Should().BeTrue();
    }

    [Fact]
    public void MdocVerificationResult_Success_HasRevocationCheckPassedTrue()
    {
        // Arrange & Act
        var result = MdocVerificationResult.Success();

        // Assert
        result.RevocationCheckPassed.Should().BeTrue();
    }

    [Fact]
    public async Task IMdocRevocationProvider_IsRevokedAsync_ReturnsFalseForValidCredential()
    {
        // Arrange
        var provider = new TestRevocationProvider(isRevoked: false);

        // Act
        var result = await provider.IsRevokedAsync(Array.Empty<byte>(), "org.iso.18013.5.1.mDL");

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task IMdocRevocationProvider_IsRevokedAsync_ReturnsTrueForRevokedCredential()
    {
        // Arrange
        var provider = new TestRevocationProvider(isRevoked: true);

        // Act
        var result = await provider.IsRevokedAsync(Array.Empty<byte>(), "org.iso.18013.5.1.mDL");

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task VerifyDocument_WithProviderForIssuerAndDocType_StillCallsIt()
    {
        var (document, certificate) = await CreateDocumentAsync();
        var provider = new TestRevocationProvider(isRevoked: true);

        var result = Verify(document, provider);

        provider.IssuerCertificate.Should().Equal(certificate);
        provider.DocType.Should().Be(MdlDocType);
        result.IsValid.Should().BeFalse();
        result.RevocationCheckPassed.Should().BeFalse();
    }

    [Fact]
    public async Task VerifyDocument_WithContextProvider_PassesSignedStatus()
    {
        var status = Convert.FromHexString("a1617801");
        var (document, certificate) = await CreateDocumentAsync(status);
        var provider = new ContextRevocationProvider(_ => false);

        var result = Verify(document, provider);

        result.IsValid.Should().BeTrue();
        provider.Context!.Status.Should().Equal(status);
        provider.Context.IssuerCertificate.Should().Equal(certificate);
        provider.Context.DocType.Should().Be(MdlDocType);
    }

    [Fact]
    public async Task VerifyDocument_WithoutStatusElement_PassesNullStatus()
    {
        var (document, _) = await CreateDocumentAsync();
        var provider = new ContextRevocationProvider(_ => false);

        Verify(document, provider);

        provider.Context!.Status.Should().BeNull();
    }

    [Fact]
    public async Task VerifyDocument_WhenProviderThrows_ReturnsInvalid()
    {
        var (document, _) = await CreateDocumentAsync();

        var result = Verify(document, new ContextRevocationProvider(_ => throw new HttpRequestException("offline")));

        result.IsValid.Should().BeFalse();
        result.RevocationCheckPassed.Should().BeFalse();
        result.Errors.Should().ContainSingle().Which.Should().Contain("could not be completed").And.Contain("offline");
    }

    [Fact]
    public async Task VerifyDocument_WhenProviderIsCanceled_ReturnsInvalid()
    {
        var (document, _) = await CreateDocumentAsync();

        var result = Verify(document, new ContextRevocationProvider(_ => throw new TaskCanceledException()));

        result.IsValid.Should().BeFalse();
        result.RevocationCheckPassed.Should().BeFalse();
    }

    [Fact]
    public async Task VerifyDocument_WhenProviderImplementsNoCheck_ReturnsInvalid()
    {
        var (document, _) = await CreateDocumentAsync();

        var result = Verify(document, new EmptyRevocationProvider());

        result.IsValid.Should().BeFalse();
        result.RevocationCheckPassed.Should().BeFalse();
    }

    [Fact]
    public async Task VerifyDocument_WithoutProvider_ReportsRevocationCheckAsNotPassed()
    {
        var (document, _) = await CreateDocumentAsync();

        var result = Verify(document, null);

        result.IsValid.Should().BeFalse();
        result.RevocationCheckPassed.Should().BeFalse();
    }

    private static MdocVerificationResult Verify(Document document, IMdocRevocationProvider? provider)
    {
        return new MdocVerifier(new MdocVerificationOptions
        {
            VerifyCertificateChain = false,
            VerifyDeviceSignature = false,
            VerifyRevocation = true,
            RevocationProvider = provider
        }).VerifyDocument(document);
    }

    private async Task<(Document Document, byte[] Certificate)> CreateDocumentAsync(byte[]? status = null)
    {
        using var certificate = new CertificateRequest("CN=Test Issuer", IssuerSigningKey, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
        var builder = new MdocIssuerBuilder()
            .WithDocType(MdlDocType)
            .WithIssuerKey(IssuerSigningKey)
            .WithIssuerCertificate(certificate.RawData)
            .AddClaim(MdlNamespace, "family_name", "Doe");
        if (status != null)
        {
            builder.WithStatus(status);
        }

        return (await builder.BuildAsync(new DefaultCoseCryptoProvider()), certificate.RawData);
    }

    private sealed class EmptyRevocationProvider : IMdocRevocationProvider
    {
    }

    private sealed class ContextRevocationProvider(Func<MdocRevocationContext, bool> check) : IMdocRevocationProvider
    {
        public MdocRevocationContext? Context
        {
            get; private set;
        }

        public Task<bool> IsRevokedAsync(MdocRevocationContext context, CancellationToken cancellationToken = default)
        {
            Context = context;
            return Task.FromResult(check(context));
        }
    }

    private sealed class TestRevocationProvider : IMdocRevocationProvider
    {
        private readonly bool _isRevoked;

        public TestRevocationProvider(bool isRevoked)
        {
            _isRevoked = isRevoked;
        }

        public byte[]? IssuerCertificate
        {
            get; private set;
        }

        public string? DocType
        {
            get; private set;
        }

        public Task<bool> IsRevokedAsync(byte[] issuerCertificate, string docType, CancellationToken cancellationToken = default)
        {
            IssuerCertificate = issuerCertificate;
            DocType = docType;
            return Task.FromResult(_isRevoked);
        }
    }
}
