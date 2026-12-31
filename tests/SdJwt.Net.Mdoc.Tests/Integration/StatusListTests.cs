using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using PeterO.Cbor;
using SdJwt.Net.Mdoc.Cose;
using SdJwt.Net.Mdoc.Holder;
using SdJwt.Net.Mdoc.Issuer;
using SdJwt.Net.Mdoc.Models;
using SdJwt.Net.Mdoc.Verifier;
using SdJwt.Net.StatusList.Issuer;
using SdJwt.Net.StatusList.Models;
using SdJwt.Net.StatusList.Verifier;
using Xunit;

namespace SdJwt.Net.Mdoc.Tests.Integration;

/// <summary>
/// End-to-end tests for mdoc credentials that reference a CWT status list.
/// </summary>
public class StatusListTests : TestBase
{
    private const string ListUri = "https://example.com/statuslists/1";
    private const int CredentialIndex = 3;

    [Fact]
    public async Task Verify_WithValidStatus_ReturnsValid()
    {
        var result = await IssuePresentAndVerifyAsync(StatusType.Valid);

        result.Errors.Should().BeEmpty();
        result.IsValid.Should().BeTrue();
        result.RevocationCheckPassed.Should().BeTrue();
    }

    [Theory]
    [InlineData(StatusType.Invalid)]
    [InlineData(StatusType.Suspended)]
    public async Task Verify_WithRevokedOrSuspendedStatus_ReturnsInvalid(StatusType status)
    {
        var result = await IssuePresentAndVerifyAsync(status);

        ShouldBeRejected(result);
        result.Errors.Should().ContainSingle().Which.Should().Contain("revoked");
    }

    [Fact]
    public async Task Verify_WhenStatusListIsUnavailable_ReturnsInvalid()
    {
        var result = await IssuePresentAndVerifyAsync(StatusType.Valid, httpStatus: HttpStatusCode.NotFound);

        ShouldBeIncomplete(result);
    }

    [Fact]
    public async Task Verify_WhenStatusListIsSignedByUntrustedKey_ReturnsInvalid()
    {
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var result = await IssuePresentAndVerifyAsync(StatusType.Valid, listKey: otherKey);

        ShouldBeIncomplete(result);
    }

    [Fact]
    public async Task Verify_WhenIndexIsOutsideStatusList_ReturnsInvalid()
    {
        var status = new StatusClaim { StatusList = new StatusListReference { Index = 5000, Uri = ListUri } }.ToCbor();

        var result = await IssuePresentAndVerifyAsync(StatusType.Valid, status);

        ShouldBeIncomplete(result);
    }

    [Fact]
    public async Task Verify_WhenOnlyIdentifierListIsReferenced_ReturnsInvalid()
    {
        var status = CBORObject.NewMap()
            .Add("identifier_list", CBORObject.NewMap().Add("id", new byte[] { 1 }).Add("uri", ListUri))
            .EncodeToBytes();

        var result = await IssuePresentAndVerifyAsync(StatusType.Valid, status);

        ShouldBeIncomplete(result);
    }

    [Fact]
    public async Task Verify_WhenStatusCheckingIsDisabled_ReturnsInvalid()
    {
        var result = await IssuePresentAndVerifyAsync(StatusType.Valid, configure: o => o.EnableStatusChecking = false);

        ShouldBeRejected(result);
    }

    [Fact]
    public async Task Verify_WhenListFailsAndErrorsAreNotThrown_ReturnsInvalid()
    {
        var result = await IssuePresentAndVerifyAsync(
            StatusType.Valid, httpStatus: HttpStatusCode.NotFound, configure: o => o.FailOnStatusCheckError = false);

        ShouldBeRejected(result);
    }

    [Fact]
    public async Task Verify_WhenCallerCancelsDuringFetch_ThrowsOperationCanceled()
    {
        using var source = new CancellationTokenSource();
        var handler = new HangingHandler(onRequest: source.Cancel);

        var act = () => IssuePresentAndVerifyAsync(StatusType.Valid, handler: handler, cancellationToken: source.Token)
            .WaitAsync(TimeSpan.FromSeconds(10));

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private static void ShouldBeRejected(MdocVerificationResult result)
    {
        result.IsValid.Should().BeFalse();
        result.RevocationCheckPassed.Should().BeFalse();
        result.VerifiedClaims.Should().BeEmpty();
    }

    private static void ShouldBeIncomplete(MdocVerificationResult result)
    {
        ShouldBeRejected(result);
        result.Errors.Should().ContainSingle().Which.Should().Contain("could not be completed");
    }

    private async Task<MdocVerificationResult> IssuePresentAndVerifyAsync(
        StatusType status,
        byte[]? statusReference = null,
        ECDsa? listKey = null,
        HttpStatusCode httpStatus = HttpStatusCode.OK,
        Action<StatusListOptions>? configure = null,
        HttpMessageHandler? handler = null,
        CancellationToken cancellationToken = default)
    {
        // Issuer: publish the list and sign an mdoc that points to it
        var values = new byte[8];
        values[CredentialIndex] = (byte)status;
        var token = await new StatusListManager(new ECDsaSecurityKey(listKey ?? IssuerSigningKey), SecurityAlgorithms.EcdsaSha256)
            .CreateStatusListCwtAsync(ListUri, values, bits: 2);
        using var certificate = new CertificateRequest("CN=Test Issuer", IssuerSigningKey, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
        var document = await new MdocIssuerBuilder()
            .WithDocType(MdlDocType)
            .WithIssuerKey(IssuerSigningKey)
            .WithIssuerCertificate(certificate.RawData)
            .WithDeviceKey(CoseKey.FromECDsa(DeviceKey))
            .AddClaim(MdlNamespace, "family_name", "Doe")
            .AddClaim(MdlNamespace, "given_name", "John")
            .WithStatus(statusReference ?? new StatusClaim
            {
                StatusList = new StatusListReference { Index = CredentialIndex, Uri = ListUri }
            }.ToCbor())
            .BuildAsync(new DefaultCoseCryptoProvider());

        // Holder: disclose one element
        var presentation = (await new MdocPresenter().PresentAsync(
            document, new Dictionary<string, List<string>> { [MdlNamespace] = new() { "family_name" } })).ToCbor();

        // Verifier
        using var httpClient = new HttpClient(handler ?? new StubHandler(token, httpStatus))
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        using var statusVerifier = new StatusListVerifier(httpClient);
        var statusOptions = new StatusListOptions
        {
            EnableStatusChecking = true,
            TokenFormat = StatusListTokenFormat.Cwt,
            ValidateStatusListIssuer = false,
            CwtSigningKeyResolver = _ => Task.FromResult<SecurityKey>(new ECDsaSecurityKey(IssuerSigningKey)),
            RetryPolicy = new RetryPolicy { MaxRetries = 0 }
        };
        configure?.Invoke(statusOptions);
        var verifier = new MdocVerifier(new MdocVerificationOptions
        {
            TrustedIssuers = { certificate.RawData },
            VerifyDeviceSignature = false,
            VerifyRevocation = true,
            RevocationProvider = new StatusListRevocationProvider(statusVerifier, statusOptions)
        });

        var results = await verifier.VerifyAsync(DeviceResponse.FromCbor(presentation), cancellationToken: cancellationToken);
        return results.Should().ContainSingle().Subject;
    }

    /// <summary>
    /// The adapter shown in the SdJwt.Net.Mdoc README.
    /// </summary>
    private sealed class StatusListRevocationProvider(StatusListVerifier verifier, StatusListOptions options)
        : IMdocRevocationProvider
    {
        public async Task<bool> IsRevokedAsync(MdocRevocationContext context, CancellationToken cancellationToken = default)
        {
            if (context.Status == null)
                throw new InvalidOperationException("The mdoc has no status reference.");

            var result = await verifier.CheckStatusAsync(
                StatusClaim.FromCbor(context.Status),
                _ => throw new SecurityTokenException("Set CwtSigningKeyResolver to resolve the signing key."),
                options,
                null,
                cancellationToken);
            return !result.IsValid;
        }
    }

    private sealed class StubHandler(byte[] body, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
    }

    private sealed class HangingHandler(Action onRequest) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onRequest();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }
    }
}
