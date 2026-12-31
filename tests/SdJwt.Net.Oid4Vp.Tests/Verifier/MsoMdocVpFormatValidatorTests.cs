using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Mdoc.Cose;
using SdJwt.Net.Mdoc.Handover;
using SdJwt.Net.Mdoc.Holder;
using SdJwt.Net.Mdoc.Issuer;
using SdJwt.Net.Mdoc.Models;
using SdJwt.Net.Mdoc.Verifier;
using SdJwt.Net.Oid4Vp.Models;
using SdJwt.Net.Oid4Vp.Models.Dcql;
using SdJwt.Net.Oid4Vp.Models.Dcql.Formats;
using SdJwt.Net.Oid4Vp.Verifier.Formats;
using Xunit;

namespace SdJwt.Net.Oid4Vp.Tests.Verifier;

public class MsoMdocVpFormatValidatorTests
{
    private const string Doctype = "org.iso.18013.5.1.mDL";
    private const string ClientId = "x509_san_dns:verifier.example.com";
    private const string Nonce = "request-nonce";
    private const string MdocNonce = "wallet-nonce";
    private const string ResponseUri = "https://verifier.example.com/response";
    private const string Origin = "https://verifier.example.com";

    [Fact]
    public async Task ValidateAsync_WithEmptyPresentation_ShouldFail()
    {
        var validator = new MsoMdocVpFormatValidator(new MdocVerifier());
        var query = CreateMdocQuery("org.iso.18013.5.1.mDL");

        var result = await validator.ValidateAsync(string.Empty, query, new VpFormatValidationContext());

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("mso_mdoc");
    }

    [Fact]
    public async Task ValidateAsync_WithInvalidDeviceResponseCbor_ShouldFail()
    {
        var validator = new MsoMdocVpFormatValidator(new MdocVerifier());
        var query = CreateMdocQuery("org.iso.18013.5.1.mDL");

        var result = await validator.ValidateAsync(
            Base64UrlEncoder.Encode(new byte[] { 0x01, 0x02, 0x03 }),
            query,
            new VpFormatValidationContext());

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("DeviceResponse");
    }

    [Fact]
    public async Task ValidateAsync_WithMismatchedDoctype_ShouldFailBeforeMdocVerification()
    {
        var validator = new MsoMdocVpFormatValidator(new MdocVerifier());
        var query = CreateMdocQuery("org.iso.18013.5.1.mDL");
        var response = new DeviceResponse
        {
            Documents =
            [
                new Document { DocType = "org.iso.18013.5.1.pid" }
            ]
        };

        var result = await validator.ValidateAsync(
            Base64UrlEncoder.Encode(response.ToCbor()),
            query,
            new VpFormatValidationContext());

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("doctype");
    }

    [Theory]
    [InlineData(MdocNonce)]
    [InlineData(null)]
    public async Task ValidateAsync_SignedForThisRequest_ShouldSucceed(string? mdocNonce)
    {
        var presentation = await PresentAsync(SessionTranscript.ForOpenId4Vp(ClientId, Nonce, mdocNonce, ResponseUri));
        var context = CreateContext();
        context.MdocGeneratedNonce = mdocNonce;

        var result = await ValidateAsync(presentation, context);

        result.Error.Should().BeNull();
        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData(ClientId)]
    [InlineData(null)]
    public async Task ValidateAsync_SignedForThisOrigin_ShouldSucceed(string? clientId)
    {
        var presentation = await PresentAsync(SessionTranscript.ForOpenId4VpDcApi(Origin, Nonce, clientId));

        var result = await ValidateAsync(presentation, new VpFormatValidationContext
        {
            ExpectedNonce = Nonce,
            ExpectedOrigin = Origin,
            ExpectedClientId = clientId
        });

        result.Error.Should().BeNull();
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ValidateAsync_WithUnsignedPresentation_ShouldFail()
    {
        var presentation = await PresentAsync(transcript: null);

        var result = await ValidateAsync(presentation, CreateContext());

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("Device authentication is missing");
    }

    [Fact]
    public async Task ValidateAsync_WithUnsignedPresentationAndNoRequestValues_ShouldFail()
    {
        var presentation = await PresentAsync(transcript: null);

        var result = await ValidateAsync(presentation, new VpFormatValidationContext());

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ValidateAsync_WhenVerifierSkipsDeviceSignatures_ShouldStillRequireHolderBinding()
    {
        var presentation = await PresentAsync(transcript: null);

        var result = await ValidateAsync(presentation, CreateContext(), verifyDeviceSignature: false);

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("holder binding");
    }

    [Fact]
    public async Task ValidateAsync_WhenHolderBindingIsNotRequired_ShouldAcceptUnsignedPresentation()
    {
        var presentation = await PresentAsync(transcript: null);
        var context = new VpFormatValidationContext { RequireCryptographicHolderBinding = false };

        var result = await ValidateAsync(presentation, context, verifyDeviceSignature: false);

        result.Error.Should().BeNull();
        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("client")]
    [InlineData("nonce")]
    [InlineData("mdoc nonce")]
    [InlineData("response URI")]
    public async Task ValidateAsync_SignedForOtherRequest_ShouldFail(string difference)
    {
        var presentation = await PresentAsync(SessionTranscript.ForOpenId4Vp(
            difference == "client" ? "other" : ClientId,
            difference == "nonce" ? "other" : Nonce,
            difference == "mdoc nonce" ? "other" : MdocNonce,
            difference == "response URI" ? "https://other.example.com/response" : ResponseUri));

        var result = await ValidateAsync(presentation, CreateContext());

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("Device signature");
    }

    [Fact]
    public async Task ValidateAsync_SignedForOtherOrigin_ShouldFail()
    {
        var presentation = await PresentAsync(
            SessionTranscript.ForOpenId4VpDcApi("https://other.example.com", Nonce, ClientId));

        var result = await ValidateAsync(presentation, new VpFormatValidationContext
        {
            ExpectedNonce = Nonce,
            ExpectedOrigin = Origin,
            ExpectedClientId = ClientId
        });

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("Device signature");
    }

    [Theory]
    [InlineData(nameof(VpFormatValidationContext.ExpectedNonce))]
    [InlineData(nameof(VpFormatValidationContext.ExpectedClientId))]
    [InlineData(nameof(VpFormatValidationContext.ExpectedResponseUri))]
    public async Task ValidateAsync_WithoutRequestValue_ShouldNameTheMissingValue(string property)
    {
        var presentation = await PresentAsync(SessionTranscript.ForOpenId4Vp(ClientId, Nonce, MdocNonce, ResponseUri));
        var context = CreateContext();
        typeof(VpFormatValidationContext).GetProperty(property)!.SetValue(context, string.Empty);

        var result = await ValidateAsync(presentation, context);

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain(property);
    }

    [Fact]
    public async Task ValidateAsync_WithResponseUriAndOrigin_ShouldFail()
    {
        var presentation = await PresentAsync(SessionTranscript.ForOpenId4Vp(ClientId, Nonce, MdocNonce, ResponseUri));
        var context = CreateContext();
        context.ExpectedOrigin = Origin;

        var result = await ValidateAsync(presentation, context);

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain(nameof(VpFormatValidationContext.ExpectedOrigin));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ValidateAsync_WithRevocationProvider_ReportsItsOutcome(bool isRevoked, bool expectedValid)
    {
        var validator = CreateValidator(_ => Task.FromResult(isRevoked));

        var result = await validator.ValidateAsync(
            await PresentForThisRequestAsync(), CreateMdocQuery(Doctype), CreateContext());

        result.IsValid.Should().Be(expectedValid, result.Error);
    }

    [Fact]
    public async Task ValidateAsync_WhenProviderTimesOut_ShouldFail()
    {
        using var source = new CancellationTokenSource();
        var validator = CreateValidator(_ => throw new TaskCanceledException());

        var result = await validator.ValidateAsync(
            await PresentForThisRequestAsync(), CreateMdocQuery(Doctype), CreateContext(), source.Token);

        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("could not be completed");
    }

    [Fact]
    public async Task ValidateAsync_WhenCallerCancelsDuringRevocationCheck_ThrowsOperationCanceled()
    {
        var presentation = await PresentForThisRequestAsync();
        using var source = new CancellationTokenSource();
        var validator = CreateValidator(async token =>
        {
            source.Cancel();
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            return false;
        });

        var act = () => validator.ValidateAsync(
            presentation, CreateMdocQuery(Doctype), CreateContext(), source.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ValidateAsync_WhileRevocationCheckIsPending_DoesNotBlockCaller()
    {
        var presentation = await PresentForThisRequestAsync();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var validator = CreateValidator(_ => gate.Task);

        try
        {
            // The outer task ends when ValidateAsync returns control to its caller
            var pending = await Task.Factory.StartNew(
                () => validator.ValidateAsync(presentation, CreateMdocQuery(Doctype), CreateContext()),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).WaitAsync(TimeSpan.FromSeconds(5));

            pending.IsCompleted.Should().BeFalse();
            gate.SetResult(false);
            (await pending).IsValid.Should().BeTrue();
        }
        finally
        {
            gate.TrySetResult(false);
        }
    }

    private static MsoMdocVpFormatValidator CreateValidator(Func<CancellationToken, Task<bool>> isRevoked)
    {
        return new MsoMdocVpFormatValidator(new MdocVerifier(new MdocVerificationOptions
        {
            VerifyCertificateChain = false,
            VerifyRevocation = true,
            RevocationProvider = new DelegateRevocationProvider(isRevoked)
        }));
    }

    private static Task<string> PresentForThisRequestAsync() =>
        PresentAsync(SessionTranscript.ForOpenId4Vp(ClientId, Nonce, MdocNonce, ResponseUri));

    private static VpFormatValidationContext CreateContext() => new()
    {
        ExpectedClientId = ClientId,
        ExpectedNonce = Nonce,
        ExpectedResponseUri = ResponseUri,
        MdocGeneratedNonce = MdocNonce
    };

    private static Task<VpFormatValidationResult> ValidateAsync(
        string presentation,
        VpFormatValidationContext context,
        bool verifyDeviceSignature = true)
    {
        var verifier = new MdocVerifier(new MdocVerificationOptions
        {
            VerifyCertificateChain = false,
            VerifyDeviceSignature = verifyDeviceSignature
        });
        return new MsoMdocVpFormatValidator(verifier).ValidateAsync(presentation, CreateMdocQuery(Doctype), context);
    }

    /// <summary>
    /// Issues an mdoc and presents it, with a device signature if <paramref name="transcript"/> is given.
    /// </summary>
    private static async Task<string> PresentAsync(SessionTranscript? transcript)
    {
        using var issuerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var deviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=Test Issuer", issuerKey, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
        var document = await new MdocIssuerBuilder()
            .WithDocType(Doctype)
            .WithIssuerKey(issuerKey)
            .WithIssuerCertificate(certificate.RawData)
            .WithDeviceKey(CoseKey.FromECDsa(deviceKey))
            .AddClaim("org.iso.18013.5.1", "family_name", "Doe")
            .BuildAsync(new DefaultCoseCryptoProvider());

        var response = await new MdocPresenter().PresentAsync(
            document,
            new Dictionary<string, List<string>> { ["org.iso.18013.5.1"] = new() { "family_name" } },
            deviceKey,
            sessionTranscript: transcript);
        return Base64UrlEncoder.Encode(response.ToCbor());
    }

    private static DcqlCredentialQuery CreateMdocQuery(string doctype)
    {
        return new DcqlCredentialQuery
        {
            Id = "mdl",
            Format = Oid4VpConstants.MsoMdocFormat,
            Meta = new MsoMdocMeta
            {
                DoctypeValue = doctype
            }
        };
    }

    private sealed class DelegateRevocationProvider(Func<CancellationToken, Task<bool>> isRevoked) : IMdocRevocationProvider
    {
        public Task<bool> IsRevokedAsync(MdocRevocationContext context, CancellationToken cancellationToken = default) =>
            isRevoked(cancellationToken);
    }
}
