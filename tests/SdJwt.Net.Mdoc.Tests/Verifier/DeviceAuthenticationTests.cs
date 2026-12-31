using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FluentAssertions;
using SdJwt.Net.Mdoc.Cose;
using SdJwt.Net.Mdoc.Handover;
using SdJwt.Net.Mdoc.Holder;
using SdJwt.Net.Mdoc.Issuer;
using SdJwt.Net.Mdoc.Models;
using SdJwt.Net.Mdoc.Verifier;
using Xunit;

namespace SdJwt.Net.Mdoc.Tests.Verifier;

/// <summary>
/// Tests that <see cref="MdocVerifier"/> never reports device authentication it did not check.
/// </summary>
public class DeviceAuthenticationTests : TestBase
{
    private static readonly SessionTranscript Transcript = CreateTranscript("nonce");

    [Fact]
    public async Task VerifyDocument_WithSignedPresentation_ReturnsValid()
    {
        var document = await PresentAsync(DeviceKey);

        var result = CreateVerifier().VerifyDocument(document, Transcript);

        result.Errors.Should().BeEmpty();
        result.IsValid.Should().BeTrue();
        result.DeviceSignatureValid.Should().BeTrue();
    }

    [Fact]
    public async Task VerifyDocument_WithoutDeviceSigned_ReturnsInvalid()
    {
        var document = await PresentAsync(deviceKey: null);

        var result = CreateVerifier().VerifyDocument(document, Transcript);

        ShouldBeRejected(result, "Device authentication is missing");
    }

    [Fact]
    public async Task VerifyDocument_WithoutDeviceAuth_ReturnsInvalid()
    {
        var document = await PresentAsync(deviceKey: null);
        document.DeviceSigned = new DeviceSigned();

        var result = CreateVerifier().VerifyDocument(document, Transcript);

        ShouldBeRejected(result, "Device authentication is missing");
    }

    [Fact]
    public async Task VerifyDocument_WithEmptyDeviceAuth_ReturnsInvalid()
    {
        var document = await PresentAsync(deviceKey: null);
        document.DeviceSigned = new DeviceSigned { DeviceAuth = new DeviceAuth() };

        var result = CreateVerifier().VerifyDocument(document, Transcript);

        ShouldBeRejected(result, "Device authentication is missing");
    }

    [Fact]
    public async Task VerifyDocument_WithoutSessionTranscript_ReturnsInvalid()
    {
        var document = await PresentAsync(DeviceKey);

        var result = CreateVerifier().VerifyDocument(document);

        ShouldBeRejected(result, "session transcript");
    }

    [Fact]
    public async Task Verify_WithUnsignedDocumentAndNoSessionTranscript_ReturnsInvalid()
    {
        var response = new DeviceResponse { Documents = { await PresentAsync(deviceKey: null) } };

        var results = CreateVerifier().Verify(response);

        ShouldBeRejected(results.Should().ContainSingle().Subject, "Device authentication is missing");
    }

    [Fact]
    public async Task VerifyDocument_SignedForOtherSession_ReturnsInvalid()
    {
        var document = await PresentAsync(DeviceKey);

        var result = CreateVerifier().VerifyDocument(document, CreateTranscript("other-nonce"));

        ShouldBeRejected(result, "Device signature verification failed");
    }

    [Fact]
    public async Task VerifyDocument_SignedWithOtherKey_ReturnsInvalid()
    {
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var document = await PresentAsync(otherKey);

        var result = CreateVerifier().VerifyDocument(document, Transcript);

        ShouldBeRejected(result, "Device signature verification failed");
    }

    [Fact]
    public async Task VerifyDocument_WithDeviceSignatureCheckDisabled_AcceptsIssuedDocumentButDoesNotReportDeviceSignature()
    {
        var document = await PresentAsync(deviceKey: null);

        var result = CreateVerifier(verifyDeviceSignature: false).VerifyDocument(document);

        result.Errors.Should().BeEmpty();
        result.IsValid.Should().BeTrue();
        result.DeviceSignatureValid.Should().BeFalse();
        result.VerifiedClaims[MdlNamespace].Should().ContainKey("family_name");
    }

    [Fact]
    public void DeviceSignatureValid_WhenNothingWasChecked_IsFalse()
    {
        new MdocVerificationResult().DeviceSignatureValid.Should().BeFalse();
        MdocVerificationResult.Failure("error").DeviceSignatureValid.Should().BeFalse();
    }

    private static void ShouldBeRejected(MdocVerificationResult result, string error)
    {
        result.IsValid.Should().BeFalse();
        result.DeviceSignatureValid.Should().BeFalse();
        result.VerifiedClaims.Should().BeEmpty();
        result.Errors.Should().ContainSingle().Which.Should().Contain(error);
    }

    private static MdocVerifier CreateVerifier(bool verifyDeviceSignature = true) => new(new MdocVerificationOptions
    {
        VerifyCertificateChain = false,
        VerifyDeviceSignature = verifyDeviceSignature
    });

    private static SessionTranscript CreateTranscript(string nonce) => SessionTranscript.ForOpenId4Vp(
        "https://verifier.example.com", nonce, null, "https://verifier.example.com/response");

    /// <summary>
    /// Issues an mdoc for <see cref="TestBase.DeviceKey"/> and presents it, signed with <paramref name="deviceKey"/> if given.
    /// </summary>
    private async Task<Document> PresentAsync(ECDsa? deviceKey)
    {
        using var certificate = new CertificateRequest("CN=Test Issuer", IssuerSigningKey, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
        var issued = await new MdocIssuerBuilder()
            .WithDocType(MdlDocType)
            .WithIssuerKey(IssuerSigningKey)
            .WithIssuerCertificate(certificate.RawData)
            .WithDeviceKey(CoseKey.FromECDsa(DeviceKey))
            .AddClaim(MdlNamespace, "family_name", "Doe")
            .BuildAsync(new DefaultCoseCryptoProvider());

        var response = await new MdocPresenter().PresentAsync(
            issued,
            new Dictionary<string, List<string>> { [MdlNamespace] = new() { "family_name" } },
            deviceKey,
            sessionTranscript: Transcript);
        return DeviceResponse.FromCbor(response.ToCbor()).Documents.Single();
    }
}
