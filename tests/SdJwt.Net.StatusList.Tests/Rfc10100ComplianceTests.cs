using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.StatusList.Issuer;
using SdJwt.Net.StatusList.Models;
using SdJwt.Net.StatusList.Verifier;
using System.Collections;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Xunit;

namespace SdJwt.Net.StatusList.Tests;

/// <summary>
/// Tests for Token Status List (TSL) behavior required by RFC 10100.
/// </summary>
public class Rfc10100ComplianceTests : TestBase
{
    private const string ListUri = "https://example.com/statuslists/1";

    private StatusListManager CreateManager() => new(IssuerSigningKey, IssuerSigningAlgorithm);

    private static JsonElement ReadPayload(string token)
    {
        using var document = JsonDocument.Parse(Base64UrlEncoder.Decode(token.Split('.')[1]));
        return document.RootElement.Clone();
    }

    [Fact]
    public void SpecificationVersion_ReferencesRfc10100()
    {
        StatusListConstants.SpecificationVersion.Should().Be("RFC 10100");
    }

    [Fact]
    public async Task CreateStatusListTokenAsync_WithTimeClaims_EncodesThemAsJsonNumbers()
    {
        var token = await CreateManager().CreateStatusListTokenAsync(
            ListUri, new byte[8], validUntil: DateTime.UtcNow.AddHours(1), timeToLive: 43200);

        var payload = ReadPayload(token);

        payload.GetProperty("iat").ValueKind.Should().Be(JsonValueKind.Number);
        payload.GetProperty("exp").ValueKind.Should().Be(JsonValueKind.Number);
        payload.GetProperty("ttl").ValueKind.Should().Be(JsonValueKind.Number);
        payload.GetProperty("ttl").GetInt32().Should().Be(43200);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task CreateStatusListTokenAsync_WithNonPositiveTtl_ThrowsArgumentException(int ttl)
    {
        var act = () => CreateManager().CreateStatusListTokenAsync(ListUri, new byte[8], timeToLive: ttl);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(4, 16)]
    public async Task CreateStatusListTokenAsync_WithStatusWiderThanBits_ThrowsArgumentException(int bits, byte status)
    {
        var act = () => CreateManager().CreateStatusListTokenAsync(ListUri, new[] { status }, bits);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task SuspendTokensAsync_OnRevokedTokenInOneBitList_ThrowsInsteadOfReinstating()
    {
        var manager = CreateManager();
        var token = await manager.CreateStatusListTokenAsync(ListUri, new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 }, bits: 1);

        var act = () => manager.SuspendTokensAsync(token, new[] { 0 });

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public void SetCredentialStatus_WithStatusWiderThanBits_ThrowsArgumentException()
    {
        var manager = CreateManager();
        var bits = new BitArray(8);

        var act = () => manager.SetCredentialStatus(bits, 0, StatusType.Suspended, 1);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task UpdateStatusAsync_WithNotCheckedStatus_ThrowsArgumentException()
    {
        var manager = CreateManager();
        var token = await manager.CreateStatusListTokenAsync(ListUri, new byte[8], bits: 8);

        var act = () => manager.UpdateStatusAsync(token, new Dictionary<int, StatusType> { [0] = StatusType.NotChecked });

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task RevokeTokensAsync_WithIssuer_PreservesIssuer()
    {
        var manager = CreateManager();
        var token = await manager.CreateStatusListTokenAsync(ListUri, new byte[8], issuer: TrustedIssuer);

        var updated = await manager.RevokeTokensAsync(token, new[] { 3 });

        new JwtSecurityTokenHandler().ReadJwtToken(updated).Issuer.Should().Be(TrustedIssuer);
    }

    [Fact]
    public async Task RevokeTokensAsync_WithExpiration_PreservesExactExpiration()
    {
        var manager = CreateManager();
        var token = await manager.CreateStatusListTokenAsync(
            ListUri, new byte[8], validUntil: DateTime.UtcNow.AddHours(1), timeToLive: 60);

        var updated = await manager.RevokeTokensAsync(token, new[] { 3 });

        ReadPayload(updated).GetProperty("exp").ToString().Should().Be(ReadPayload(token).GetProperty("exp").ToString());
    }

    [Fact]
    public async Task CheckStatusAsync_RequestsOnlyJwtFormat()
    {
        var token = await CreateManager().CreateStatusListTokenAsync(ListUri, new byte[8]);
        var handler = new RecordingHandler(token);
        using var httpClient = new HttpClient(handler);
        using var verifier = new StatusListVerifier(httpClient);

        var result = await verifier.CheckStatusAsync(
            new StatusClaim { StatusList = new StatusListReference { Index = 0, Uri = ListUri } },
            _ => Task.FromResult(IssuerSigningKey),
            new StatusListOptions { EnableStatusChecking = true, ValidateStatusListIssuer = false });

        result.Status.Should().Be(StatusType.Valid);
        handler.AcceptedMediaTypes.Should().Equal(StatusListConstants.JwtMediaType);
    }

    [Fact]
    public async Task FetchStatusListAsync_RequestsOnlyJwtFormat()
    {
        var handler = new RecordingHandler("token");
        using var httpClient = new HttpClient(handler);
        using var fetcher = new HttpStatusListFetcher(httpClient);

        await fetcher.FetchStatusListAsync(ListUri);

        handler.AcceptedMediaTypes.Should().Equal(StatusListConstants.JwtMediaType);
    }

    [Theory]
    [InlineData(1, "eNrt3AENwCAMAEGogklACtKQPg9LugC9k_ACvreiogEAAKkeCQAAAAAAAAAAAAAAAAAAAIBylgQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAXG9IAAAAAAAAAPwsJAAAAAAAAAAAAAAAvhsSAAAAAAAAAAAA7KpLAAAAAAAAAAAAAAAAAAAAAJsLCQAAAAAAAAAAADjelAAAAAAAAAAAKjDMAQAAAACAZC8L2AEb", "0=1,1993=1,25460=1,159495=1,495669=1,554353=1,645645=1,723232=1,854545=1,934534=1,1000345=1")]
    [InlineData(2, "eNrt2zENACEQAEEuoaBABP5VIO01fCjIHTMStt9ovGVIAAAAAABAbiEBAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEB5WwIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAID0ugQAAAAAAAAAAAAAAAAAQG12SgAAAAAAAAAAAAAAAAAAAAAAAAAAAOCSIQEAAAAAAAAAAAAAAAAAAAAAAAD8ExIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAwJEuAQAAAAAAAAAAAAAAAAAAAAAAAMB9SwIAAAAAAAAAAAAAAAAAAACoYUoAAAAAAAAAAAAAAEBqH81gAQw", "0=1,1993=2,25460=1,159495=3,495669=1,554353=1,645645=2,723232=1,854545=1,934534=2,1000345=3")]
    [InlineData(4, "eNrt0EENgDAQADAIHwImkIIEJEwCUpCEBBQRHOy35Li1EjoOQGabAgAAAAAAAAAAAAAAAAAAACC1SQEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABADrsCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAADoxaEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIIoCgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACArpwKAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAGhqVkAzlwIAAAAAiGVRAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABx3AoAgLpVAQAAAAAAAAAAAAAAwM89rwMAAAAAAAAAAAjsA9xMBMA", "0=1,1993=2,35460=3,459495=4,595669=5,754353=6,845645=7,923232=8,924445=9,934534=10,1004534=11,1000345=12,1030203=13,1030204=14,1030205=15")]
    public void GetCredentialStatus_WithAppendixCVector_ReturnsPublishedStatuses(int bits, string lst, string expected)
    {
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            new JwtHeader(new SigningCredentials(IssuerSigningKey, IssuerSigningAlgorithm)),
            new JwtPayload { ["status_list"] = new Dictionary<string, object> { ["bits"] = bits, ["lst"] = lst } }));

        var decoded = StatusListManager.GetBitsFromToken(token);

        decoded.Length.Should().Be((1 << 20) * bits);
        decoded.Cast<bool>().Count(bit => bit).Should().Be(
            expected.Split(',').Sum(e => System.Numerics.BitOperations.PopCount(uint.Parse(e.Split('=')[1]))));
        foreach (var entry in expected.Split(',').Select(e => e.Split('=')))
        {
            ((int)CreateManager().GetCredentialStatus(decoded, int.Parse(entry[0]), bits))
                .Should().Be((int)StatusTypeExtensions.FromValue(int.Parse(entry[1])), "index {0}", entry[0]);
        }
    }

    [Fact]
    public async Task CheckStatusAsync_AfterTransientNetworkError_RetriesRequest()
    {
        var token = await CreateManager().CreateStatusListTokenAsync(ListUri, new byte[] { 1 });
        using var httpClient = new HttpClient(new FailingOnceHandler(token));
        using var verifier = new StatusListVerifier(httpClient);

        var result = await verifier.CheckStatusAsync(
            new StatusClaim { StatusList = new StatusListReference { Index = 0, Uri = ListUri } },
            _ => Task.FromResult(IssuerSigningKey),
            CreateOptions());

        result.Status.Should().Be(StatusType.Invalid);
    }

    [Fact]
    public async Task FetchStatusListAsync_AfterTransientNetworkError_RetriesRequest()
    {
        using var httpClient = new HttpClient(new FailingOnceHandler("token"));
        using var fetcher = new HttpStatusListFetcher(httpClient);

        var token = await fetcher.FetchStatusListAsync(ListUri, CreateOptions());

        token.Should().Be("token");
    }

    private async Task<StatusCheckResult> CheckFirstStatusAsync(string token, StatusListOptions options)
    {
        using var httpClient = new HttpClient(new RecordingHandler(token));
        using var verifier = new StatusListVerifier(httpClient);
        return await verifier.CheckStatusAsync(
            new StatusClaim { StatusList = new StatusListReference { Index = 0, Uri = ListUri } },
            _ => Task.FromResult(IssuerSigningKey),
            options);
    }

    [Fact]
    public async Task CheckStatusAsync_WithListOverDecompressionLimit_Throws()
    {
        var token = await CreateManager().CreateStatusListTokenAsync(ListUri, new byte[1_000_000]);
        var options = CreateOptions();
        options.MaxDecompressedBytes = 1000;

        var act = () => CheckFirstStatusAsync(token, options);

        (await act.Should().ThrowAsync<Exception>()).Which.ToString().Should().Contain("Decompressed Status List exceeds");
    }

    [Fact]
    public async Task CheckStatusAsync_WithResponseOverSizeLimit_Throws()
    {
        var token = await CreateManager().CreateStatusListTokenAsync(ListUri, new byte[] { 0 });
        var options = CreateOptions();
        options.MaxResponseBytes = 10;

        var act = () => CheckFirstStatusAsync(token, options);

        (await act.Should().ThrowAsync<Exception>()).Which.ToString().Should().Contain("Status List Token exceeds");
    }

    [Fact]
    public async Task CreateStatusListTokenAsync_WithCertificateChain_CanBeVerifiedThroughX5cHeader()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = IssueCertificate(key);
        var manager = new StatusListManager(new ECDsaSecurityKey(key), SecurityAlgorithms.EcdsaSha256, new[] { certificate });
        var created = await manager.CreateStatusListTokenAsync(ListUri, new byte[] { 0 });
        var options = CreateOptions();
        string? presentedCertificate = null;
        options.SigningKeyResolver = jwt =>
        {
            presentedCertificate = JsonDocument.Parse(Base64UrlEncoder.Decode(jwt.RawHeader))
                .RootElement.GetProperty("x5c")[0].GetString();
            return Task.FromResult<SecurityKey>(new ECDsaSecurityKey(certificate.GetECDsaPublicKey()!));
        };

        var result = await CheckFirstStatusAsync(await manager.RevokeTokensAsync(created, new[] { 0 }), options);

        result.Status.Should().Be(StatusType.Invalid);
        presentedCertificate.Should().Be(Convert.ToBase64String(certificate.RawData));
    }

    [Fact]
    public void Constructor_WithSelfSignedCertificate_ThrowsArgumentException()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = CreateRequest("CN=Root", key).CreateSelfSigned(NotBefore, NotAfter);

        var act = () => new StatusListManager(new ECDsaSecurityKey(key), SecurityAlgorithms.EcdsaSha256, new[] { certificate });

        act.Should().Throw<ArgumentException>().WithMessage("*self-signed*");
    }

    [Fact]
    public void Constructor_WithCertificateForAnotherKey_ThrowsArgumentException()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = IssueCertificate(otherKey);

        var act = () => new StatusListManager(new ECDsaSecurityKey(key), SecurityAlgorithms.EcdsaSha256, new[] { certificate });

        act.Should().Throw<ArgumentException>().WithMessage("*public key*");
    }

    private static readonly DateTimeOffset NotBefore = DateTimeOffset.UtcNow.AddDays(-1);
    private static readonly DateTimeOffset NotAfter = DateTimeOffset.UtcNow.AddDays(1);

    private static CertificateRequest CreateRequest(string subject, ECDsa key) => new(subject, key, HashAlgorithmName.SHA256);

    private static X509Certificate2 IssueCertificate(ECDsa key)
    {
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var rootRequest = CreateRequest("CN=Root", rootKey);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var root = rootRequest.CreateSelfSigned(NotBefore.AddDays(-1), NotAfter.AddDays(1));
        return CreateRequest("CN=Status Issuer", key).Create(root, NotBefore, NotAfter, new byte[] { 1 });
    }

    private static StatusListOptions CreateOptions() => new()
    {
        EnableStatusChecking = true,
        ValidateStatusListIssuer = false,
        CacheStatusLists = false,
        RetryPolicy = new RetryPolicy { MaxRetries = 1, BaseDelay = TimeSpan.FromMilliseconds(1) }
    };

    private sealed class FailingOnceHandler(string body) : HttpMessageHandler
    {
        private bool _failed;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!_failed)
            {
                _failed = true;
                throw new HttpRequestException("connection reset");
            }

            var content = new StringContent(body, Encoding.ASCII, StatusListConstants.JwtMediaType);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class RecordingHandler(string body) : HttpMessageHandler
    {
        public string[] AcceptedMediaTypes { get; private set; } = Array.Empty<string>();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            AcceptedMediaTypes = request.Headers.Accept.Select(a => a.MediaType!).ToArray();
            var content = new StringContent(body, Encoding.ASCII);
            content.Headers.ContentType = new MediaTypeHeaderValue(StatusListConstants.JwtMediaType);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
