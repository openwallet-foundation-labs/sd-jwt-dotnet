using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Mdoc.Cose;
using SdJwt.Net.Mdoc.Issuer;
using SdJwt.Net.Mdoc.Models;
using SdJwt.Net.Mdoc.Verifier;
using SdJwt.Net.Vc.Metadata;
using Xunit;

namespace SdJwt.Net.NetStandard.Tests;

/// <summary>
/// Tests that the netstandard2.1 build trusts only the configured certificates.
/// </summary>
public sealed class CertificateTrustTests : IDisposable
{
    private readonly ECDsa _rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _otherRootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly X509Certificate2 _root;
    private readonly X509Certificate2 _otherRoot;

    public CertificateTrustTests()
    {
        _root = CreateRoot(_rootKey);
        _otherRoot = CreateRoot(_otherRootKey);
    }

    public void Dispose()
    {
        _root.Dispose();
        _otherRoot.Dispose();
        _rootKey.Dispose();
        _otherRootKey.Dispose();
        _leafKey.Dispose();
    }

    [Theory]
    [InlineData(typeof(X5cIssuerSigningKeyResolver))]
    [InlineData(typeof(MdocVerifier))]
    public void Libraries_AreTheNetStandardBuild(Type type)
    {
        type.Assembly.GetCustomAttribute<TargetFrameworkAttribute>()!.FrameworkName
            .Should().Be(".NETStandard,Version=v2.1");
    }

    [Fact]
    public void X5c_WithChainToTrustedRoot_ReturnsKey()
    {
        using var leaf = CreateLeaf(_root, _rootKey);

        CreateResolver(_root).ResolveSigningKey([leaf]).Should().NotBeNull();
    }

    [Fact]
    public void X5c_WithIntermediateToTrustedRoot_ReturnsKey()
    {
        using var intermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var intermediate = CreateIntermediate(intermediateKey);
        using var leaf = CreateLeaf(intermediate, intermediateKey);

        CreateResolver(_root).ResolveSigningKey([leaf, intermediate]).Should().NotBeNull();
    }

    [Fact]
    public void X5c_WithCertificateThatOnlyTheOperatingSystemTrusts_Throws()
    {
        using var publicRoot = GetOperatingSystemRoot();

        var act = () => CreateResolver(_root).ResolveSigningKey([publicRoot]);

        act.Should().Throw<SecurityTokenException>();
    }

    [Fact]
    public void X5c_WithRootOfTheSameNameButAnotherKey_Throws()
    {
        using var leaf = CreateLeaf(_otherRoot, _otherRootKey);

        var act = () => CreateResolver(_root).ResolveSigningKey([leaf, _otherRoot]);

        act.Should().Throw<SecurityTokenException>();
    }

    [Fact]
    public void X5c_WithMissingIntermediate_Throws()
    {
        using var intermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var intermediate = CreateIntermediate(intermediateKey);
        using var leaf = CreateLeaf(intermediate, intermediateKey);

        var act = () => CreateResolver(_root).ResolveSigningKey([leaf]);

        act.Should().Throw<SecurityTokenException>();
    }

    [Fact]
    public void X5c_WithExpiredCertificate_Throws()
    {
        using var leaf = CreateLeaf(_root, _rootKey, notAfter: DateTimeOffset.UtcNow.AddMinutes(-1));

        var act = () => CreateResolver(_root).ResolveSigningKey([leaf]);

        act.Should().Throw<SecurityTokenException>();
    }

    [Fact]
    public async Task Mdoc_WithSelfSignedCertificateAndNoTrustedIssuers_IsInvalid()
    {
        using var certificate = CreateRoot(_leafKey);

        (await VerifyMdocAsync(certificate)).Should().BeFalse();
    }

    [Fact]
    public async Task Mdoc_WithChainToTrustedIssuer_IsValid()
    {
        using var leaf = CreateLeaf(_root, _rootKey);

        (await VerifyMdocAsync(leaf, _root)).Should().BeTrue();
    }

    [Fact]
    public async Task Mdoc_WithTrustedSigningCertificate_IsValid()
    {
        using var leaf = CreateLeaf(_root, _rootKey);

        (await VerifyMdocAsync(leaf, leaf)).Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mdoc_WithExpiredSigningCertificate_IsInvalid(bool trustSigningCertificate)
    {
        using var leaf = CreateLeaf(_root, _rootKey, notAfter: DateTimeOffset.UtcNow.AddMinutes(-1));

        (await VerifyMdocAsync(leaf, trustSigningCertificate ? leaf : _root)).Should().BeFalse();
    }

    [Fact]
    public async Task Mdoc_WithChainToAnotherRoot_IsInvalid()
    {
        using var leaf = CreateLeaf(_otherRoot, _otherRootKey);

        (await VerifyMdocAsync(leaf, _root)).Should().BeFalse();
    }

    private async Task<bool> VerifyMdocAsync(X509Certificate2 certificate, params X509Certificate2[] trustedIssuers)
    {
        using var deviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var document = await new MdocIssuerBuilder()
            .WithDocType("org.iso.18013.5.1.mDL")
            .WithIssuerKey(CoseKey.FromECDsa(_leafKey))
            .WithIssuerCertificate(certificate.RawData)
            .WithDeviceKey(CoseKey.FromECDsa(deviceKey))
            .AddClaim("org.iso.18013.5.1", "family_name", "Doe")
            .BuildAsync(new DefaultCoseCryptoProvider());
        var verifier = new MdocVerifier(new MdocVerificationOptions
        {
            VerifyDeviceSignature = false,
            TrustedIssuers = trustedIssuers.Select(issuer => issuer.RawData).ToList()
        });

        var result = verifier.VerifyDocument(document);

        result.IssuerSignatureValid.Should().BeTrue(string.Join("; ", result.Errors));
        result.IsValid.Should().Be(result.CertificateChainValid, string.Join("; ", result.Errors));
        return result.CertificateChainValid;
    }

    private static X5cIssuerSigningKeyResolver CreateResolver(X509Certificate2 trustedRoot)
    {
        var options = new X5cIssuerSigningKeyResolverOptions { CheckRevocation = false };
        options.TrustedRoots.Add(trustedRoot);
        return new X5cIssuerSigningKeyResolver(options);
    }

    /// <summary>
    /// Finds a root that the operating system trusts, to stand in for a certificate from any public authority.
    /// </summary>
    private static X509Certificate2 GetOperatingSystemRoot()
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly);
        return store.Certificates.First(certificate =>
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            return chain.Build(certificate);
        });
    }

    private static X509Certificate2 CreateRoot(ECDsa key)
    {
        var request = new CertificateRequest("CN=Test Root", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddYears(1));
    }

    private X509Certificate2 CreateIntermediate(ECDsa key)
    {
        var request = new CertificateRequest("CN=Test Intermediate", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        return Sign(request, _root, _rootKey, DateTimeOffset.UtcNow.AddDays(30));
    }

    private X509Certificate2 CreateLeaf(X509Certificate2 issuer, ECDsa issuerKey, DateTimeOffset? notAfter = null) =>
        Sign(
            new CertificateRequest("CN=Test Issuer", _leafKey, HashAlgorithmName.SHA256),
            issuer,
            issuerKey,
            notAfter ?? DateTimeOffset.UtcNow.AddDays(30));

    private static X509Certificate2 Sign(
        CertificateRequest request,
        X509Certificate2 issuer,
        ECDsa issuerKey,
        DateTimeOffset notAfter) =>
        request.Create(
            issuer.SubjectName,
            X509SignatureGenerator.CreateForECDsa(issuerKey),
            DateTimeOffset.UtcNow.AddDays(-10),
            notAfter,
            RandomNumberGenerator.GetBytes(16));
}
