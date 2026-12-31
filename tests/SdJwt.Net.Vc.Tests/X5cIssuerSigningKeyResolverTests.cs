using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Issuer;
using SdJwt.Net.Vc.Metadata;
using SdJwt.Net.Vc.Verifier;
using Xunit;

namespace SdJwt.Net.Vc.Tests;

/// <summary>
/// Tests for X5cIssuerSigningKeyResolver.
/// </summary>
public class X5cIssuerSigningKeyResolverTests
{
    [Fact]
    public void Constructor_WithNullOptions_UsesDefaults()
    {
        // Act
        var resolver = new X5cIssuerSigningKeyResolver(null);

        // Assert
        resolver.Should().NotBeNull();
    }

    [Fact]
    public void Constructor_WithOptions_DoesNotThrow()
    {
        // Arrange
        var options = new X5cIssuerSigningKeyResolverOptions
        {
            ValidateCertificateChain = false,
            CheckRevocation = false
        };

        // Act
        var resolver = new X5cIssuerSigningKeyResolver(options);

        // Assert
        resolver.Should().NotBeNull();
    }

    [Fact]
    public async Task ResolveSigningKeyAsync_WithNullToken_ThrowsArgumentNullException()
    {
        // Arrange
        var resolver = new X5cIssuerSigningKeyResolver();

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => resolver.ResolveSigningKeyAsync(null!));
    }

    [Fact]
    public async Task ResolveSigningKeyAsync_WithMissingX5cHeader_ThrowsSecurityTokenException()
    {
        // Arrange
        var resolver = new X5cIssuerSigningKeyResolver();
        var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = new ECDsaSecurityKey(ecdsa);
        var header = new JwtHeader(new SigningCredentials(key, SecurityAlgorithms.EcdsaSha256));
        var payload = new JwtPayload("issuer", "audience", null, null, DateTime.UtcNow.AddHours(1));
        var token = new JwtSecurityToken(header, payload);

        // Act & Assert
        var ex = await Assert.ThrowsAsync<SecurityTokenException>(
            () => resolver.ResolveSigningKeyAsync(token));
        ex.Message.Should().Contain("x5c");
    }

    [Fact]
    public async Task ResolveSigningKeyAsync_WithValidX5cHeader_ReturnsCertificatePublicKey()
    {
        // Arrange
        var options = new X5cIssuerSigningKeyResolverOptions
        {
            ValidateCertificateChain = false
        };
        var resolver = new X5cIssuerSigningKeyResolver(options);

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(
            "CN=Test", ecdsa, HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddHours(1));

        var base64Cert = Convert.ToBase64String(cert.RawData);

        var header = new JwtHeader();
        header["alg"] = "ES256";
        header["x5c"] = new List<object> { base64Cert };
        var payload = new JwtPayload("issuer", "audience", null, null, DateTime.UtcNow.AddHours(1));
        var token = new JwtSecurityToken(header, payload);

        // Act
        var result = await resolver.ResolveSigningKeyAsync(token);

        // Assert
        result.Should().BeOfType<ECDsaSecurityKey>()
            .Which.ECDsa.ExportSubjectPublicKeyInfo().Should().Equal(ecdsa.ExportSubjectPublicKeyInfo());
    }

    [Fact]
    public void ResolveSigningKey_WithTrustedChain_ReturnsLeafKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (root, leaf) = IssueCertificate(key);
        var options = new X5cIssuerSigningKeyResolverOptions { CheckRevocation = false };
        options.TrustedRoots.Add(root);

        var result = new X5cIssuerSigningKeyResolver(options).ResolveSigningKey(new[] { leaf });

        result.Should().BeOfType<ECDsaSecurityKey>()
            .Which.ECDsa.ExportSubjectPublicKeyInfo().Should().Equal(key.ExportSubjectPublicKeyInfo());
    }

    [Fact]
    public void ResolveSigningKey_WithUntrustedOrEmptyChain_ThrowsSecurityTokenException()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var options = new X5cIssuerSigningKeyResolverOptions { CheckRevocation = false };
        options.TrustedRoots.Add(IssueCertificate(key).Root);
        var resolver = new X5cIssuerSigningKeyResolver(options);

        // Same names, but signed by another root key
        var untrusted = () => resolver.ResolveSigningKey(new[] { IssueCertificate(key).Leaf });
        var empty = () => resolver.ResolveSigningKey(Array.Empty<X509Certificate2>());

        untrusted.Should().Throw<SecurityTokenException>();
        empty.Should().Throw<SecurityTokenException>();
    }

    private static (X509Certificate2 Root, X509Certificate2 Leaf) IssueCertificate(ECDsa key)
    {
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Root", rootKey, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        var root = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(2));
        var leaf = new CertificateRequest("CN=Issuer", key, HashAlgorithmName.SHA256)
            .Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), new byte[] { 1 });
        return (root, leaf);
    }

    [Fact]
    public void X5cIssuerSigningKeyResolverOptions_DefaultValues_AreCorrect()
    {
        // Act
        var options = new X5cIssuerSigningKeyResolverOptions();

        // Assert
        options.ValidateCertificateChain.Should().BeTrue();
        options.CheckRevocation.Should().BeTrue();
        options.RevocationMode.Should().Be(X509RevocationMode.Online);
        options.ClockSkew.Should().Be(TimeSpan.FromMinutes(5));
        options.ValidationTime.Should().BeNull();
        options.TrustedRoots.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public async Task ResolveSigningKeyAsync_WithInvalidBase64InX5c_ThrowsSecurityTokenException()
    {
        // Arrange
        var options = new X5cIssuerSigningKeyResolverOptions
        {
            ValidateCertificateChain = false
        };
        var resolver = new X5cIssuerSigningKeyResolver(options);

        var header = new JwtHeader();
        header["alg"] = "ES256";
        header["x5c"] = new List<object> { "not-valid-base64!@#$" };
        var payload = new JwtPayload("issuer", "audience", null, null, DateTime.UtcNow.AddHours(1));
        var token = new JwtSecurityToken(header, payload);

        // Act & Assert
        var ex = await Assert.ThrowsAsync<SecurityTokenException>(
            () => resolver.ResolveSigningKeyAsync(token));
        ex.Message.Should().Contain("Base64");
    }

    [Theory]
    [InlineData(SecurityAlgorithms.EcdsaSha256)]
    [InlineData(SecurityAlgorithms.RsaSha256)]
    public async Task VerifyAsync_WithCredentialSignedByX5cCertificate_Succeeds(string algorithm)
    {
        // Arrange
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var rootRequest = new CertificateRequest("CN=Root", rootKey, HashAlgorithmName.SHA256);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(2));
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rsa = RSA.Create(2048);
        var useEcdsa = algorithm == SecurityAlgorithms.EcdsaSha256;
        SecurityKey signingKey = useEcdsa ? new ECDsaSecurityKey(ecdsa) : new RsaSecurityKey(rsa);
        var request = useEcdsa
            ? new CertificateRequest("CN=Issuer", ecdsa, HashAlgorithmName.SHA256)
            : new CertificateRequest("CN=Issuer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.Create(
            root.SubjectName, X509SignatureGenerator.CreateForECDsa(rootKey),
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), new byte[] { 1 });
        var issuance = new SdIssuer(signingKey, algorithm).Issue(
            new JwtPayload { ["vct"] = "https://example.com/vct", ["iss"] = "https://issuer.example.com" },
            new SdIssuanceOptions { SigningCertificateChain = new[] { certificate } }, null, "dc+sd-jwt").Issuance;
        var options = new X5cIssuerSigningKeyResolverOptions { CheckRevocation = false };
        options.TrustedRoots.Add(root);
        var verifier = new SdJwtVcVerifier(new X5cIssuerSigningKeyResolver(options));

        // Act
        var result = await verifier.VerifyAsync(issuance, new TokenValidationParameters
        {
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateLifetime = false
        });

        // Assert
        result.VerifiableCredentialType.Should().Be("https://example.com/vct");
    }
}
