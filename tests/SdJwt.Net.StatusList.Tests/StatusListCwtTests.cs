using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using PeterO.Cbor;
using SdJwt.Net.StatusList.Issuer;
using SdJwt.Net.StatusList.Models;
using SdJwt.Net.StatusList.Verifier;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Xunit;

namespace SdJwt.Net.StatusList.Tests;

/// <summary>
/// Tests for Status List Tokens in CWT format (RFC 10100 Sections 4.3, 5.2 and 6.3).
/// </summary>
public class StatusListCwtTests : TestBase
{
    private const string ListUri = "https://example.com/statuslists/1";

    // RFC 10100 Section 5.2 example
    private const string RfcStatusListToken =
        "d2845820a2012610781a6170706c69636174696f6e2f7374617475736c6973742b637774a1044231325850a502782168747470733a2f2f6578616d706c652e636f6d2f7374617475736c697374732f31061a648c5bea041a8898dfea19fffe19a8c019fffda2646269747301636c73744a78dadbb918000217015d584093fa4d01032b18c35e2fe1101b77fd6cc9440022caa4694450c4e4e9feab4e99d1fa6d9772ce2bf3a12e0323ded7c982c5e101a5e67f0cbc1e2b6f57ce99c279";

    // The RFC does not print this key. It is the only P-256 key that verifies all of its ES256 examples.
    private static SecurityKey RfcKey => new ECDsaSecurityKey(ECDsa.Create(new ECParameters
    {
        Curve = ECCurve.NamedCurves.nistP256,
        Q = new ECPoint
        {
            X = Convert.FromHexString("2371d69bfd03b3574f308f885a67f8981987f9869e0156cf56eeef076ec2c57a"),
            Y = Convert.FromHexString("e8dfdde44963f5bb3586d815de890928875b1c4a6481398096e60a25e9b39f53")
        }
    }));

    private StatusListManager CreateManager() => new(IssuerSigningKey, IssuerSigningAlgorithm);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(8, 1)]
    [InlineData(10, 0)]
    [InlineData(15, 1)]
    public async Task CheckStatusAsync_WithRfcExample_ReturnsPublishedStatus(int index, int expected)
    {
        var options = CreateOptions();
        options.MaxStatusListAge = TimeSpan.Zero;

        var result = await CheckAsync(Convert.FromHexString(RfcStatusListToken), options, RfcKey, index);

        result.StatusValue.Should().Be(expected);
    }

    [Fact]
    public async Task CreateStatusListCwtAsync_WithAllClaims_FollowsRfcStructure()
    {
        var token = await CreateManager().CreateStatusListCwtAsync(
            ListUri, new byte[] { 1, 0, 0, 1, 1, 1, 0, 1, 1, 1, 0, 0, 0, 1, 0, 1 }, validUntil: DateTime.UtcNow.AddHours(1),
            timeToLive: 43200, aggregationUri: "https://example.com/all", issuer: TrustedIssuer);

        var cose = CBORObject.DecodeFromBytes(token);
        cose.TagCount.Should().Be(1);
        cose.HasMostOuterTag(18).Should().BeTrue();
        var protectedHeader = CBORObject.DecodeFromBytes(cose[0].GetByteString());
        protectedHeader[1].AsInt32().Should().Be(-7);
        protectedHeader[16].AsString().Should().Be("application/statuslist+cwt");
        Encoding.UTF8.GetString(cose[1][4].GetByteString()).Should().Be("issuer-key-1");
        var claims = CBORObject.DecodeFromBytes(cose[2].GetByteString());
        claims[1].AsString().Should().Be(TrustedIssuer);
        claims[2].AsString().Should().Be(ListUri);
        claims[4].Type.Should().Be(CBORType.Integer);
        claims[6].Type.Should().Be(CBORType.Integer);
        claims[65534].AsInt32().Should().Be(43200);
        claims[65533]["bits"].AsInt32().Should().Be(1);
        claims[65533]["lst"].Type.Should().Be(CBORType.ByteString);
        claims[65533]["aggregation_uri"].AsString().Should().Be("https://example.com/all");
    }

    public static IEnumerable<object[]> SigningKeys()
    {
        yield return new object[] { new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256)), "ES256", 18 };
        yield return new object[] { new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP384)), "ES384", 18 };
        yield return new object[] { new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP521)), "ES512", 18 };
        yield return new object[] { new RsaSecurityKey(RSA.Create(2048)), "PS256", 18 };
        yield return new object[] { new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)), "HS256", 17 };
    }

    [Theory]
    [MemberData(nameof(SigningKeys))]
    public async Task CreateStatusListCwtAsync_WithSupportedAlgorithm_CanBeVerified(SecurityKey key, string algorithm, int tag)
    {
        var token = await new StatusListManager(key, algorithm).CreateStatusListCwtAsync(ListUri, new byte[] { 0, 2 }, bits: 2);

        CBORObject.DecodeFromBytes(token).HasMostOuterTag(tag).Should().BeTrue();
        (await CheckAsync(token, CreateOptions(), key, 1)).Status.Should().Be(StatusType.Suspended);
    }

    [Fact]
    public async Task CreateStatusListCwtAsync_WithAlgorithmWithoutCoseMapping_ThrowsNotSupportedException()
    {
        var manager = new StatusListManager(new RsaSecurityKey(RSA.Create(2048)), "RS256");

        var act = () => manager.CreateStatusListCwtAsync(ListUri, new byte[1]);

        await act.Should().ThrowAsync<NotSupportedException>();
    }

    [Fact]
    public async Task CreateStatusListCwtAsync_WithNonPositiveTtl_ThrowsArgumentException()
    {
        var act = () => CreateManager().CreateStatusListCwtAsync(ListUri, new byte[1], timeToLive: 0);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task UpdateStatusListCwtAsync_WithRevocation_KeepsOtherClaims()
    {
        var manager = CreateManager();
        var token = await manager.CreateStatusListCwtAsync(
            ListUri, new byte[8], validUntil: DateTime.UtcNow.AddHours(1), timeToLive: 60, issuer: TrustedIssuer);

        var updated = await manager.UpdateStatusListCwtAsync(token, new Dictionary<int, StatusType> { [3] = StatusType.Invalid });

        (await CheckAsync(updated, CreateOptions(), IssuerSigningKey, 3)).Status.Should().Be(StatusType.Invalid);
        (await CheckAsync(updated, CreateOptions(), IssuerSigningKey, 2)).Status.Should().Be(StatusType.Valid);
        var (before, after) = (ReadClaims(token), ReadClaims(updated));
        foreach (var label in new[] { 1, 2, 4, 65534 })
        {
            after[label].Should().Be(before[label]);
        }
    }

    [Fact]
    public async Task CheckStatusAsync_WithCwtFormat_RequestsOnlyCwt()
    {
        var token = await CreateManager().CreateStatusListCwtAsync(ListUri, new byte[8]);
        var handler = new CwtHandler(token);

        await CheckAsync(handler, CreateOptions(), IssuerSigningKey, 0);

        handler.AcceptedMediaTypes.Should().Equal(StatusListConstants.CwtMediaType);
    }

    [Fact]
    public async Task CheckStatusAsync_WithCaching_FetchesOncePerTimeToLive()
    {
        var token = await CreateManager().CreateStatusListCwtAsync(ListUri, new byte[] { 1 }, timeToLive: 1);
        var handler = new CwtHandler(token);
        var options = CreateOptions();
        options.CacheStatusLists = true;
        using var httpClient = new HttpClient(handler);
        using var verifier = new StatusListVerifier(httpClient);
        Task<StatusCheckResult> Check() => verifier.CheckStatusAsync(Reference(0), _ => Task.FromResult(IssuerSigningKey), options);

        await Check();
        (await Check()).Status.Should().Be(StatusType.Invalid);
        handler.Requests.Should().Be(1);

        await Task.Delay(TimeSpan.FromSeconds(1.3));
        await Check();
        handler.Requests.Should().Be(2);
    }

    [Fact]
    public async Task FetchStatusListCwtAsync_ReturnsBinaryToken()
    {
        var token = await CreateManager().CreateStatusListCwtAsync(ListUri, new byte[8]);
        var handler = new CwtHandler(token);
        using var httpClient = new HttpClient(handler);
        using var fetcher = new HttpStatusListFetcher(httpClient);

        (await fetcher.FetchStatusListCwtAsync(ListUri)).Should().Equal(token);
        handler.AcceptedMediaTypes.Should().Equal(StatusListConstants.CwtMediaType);
    }

    [Fact]
    public async Task CheckStatusAsync_WithMatchingIssuer_Succeeds()
    {
        var token = await CreateManager().CreateStatusListCwtAsync(ListUri, new byte[1], issuer: TrustedIssuer);
        var options = CreateOptions();
        options.ValidateStatusListIssuer = true;
        options.CredentialIssuer = TrustedIssuer;

        (await CheckAsync(token, options, IssuerSigningKey)).Status.Should().Be(StatusType.Valid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://other.example.com")]
    public async Task CheckStatusAsync_WithWrongIssuer_Throws(string? issuer)
    {
        var token = await CreateManager().CreateStatusListCwtAsync(ListUri, new byte[1], issuer: issuer);
        var options = CreateOptions();
        options.ValidateStatusListIssuer = true;
        options.CredentialIssuer = TrustedIssuer;

        await AssertRejectedAsync(token, "*issuer*", options);
    }

    [Fact]
    public async Task CheckStatusAsync_WithCertificateChain_ExposesX5Chain()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var rootRequest = new CertificateRequest("CN=Root", rootKey, HashAlgorithmName.SHA256);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(2));
        using var certificate = new CertificateRequest("CN=Status Issuer", key, HashAlgorithmName.SHA256)
            .Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), new byte[] { 1 });
        var manager = new StatusListManager(new ECDsaSecurityKey(key) { KeyId = "k1" }, "ES256", new[] { certificate });
        var token = await manager.CreateStatusListCwtAsync(ListUri, new byte[] { 1 }, issuer: TrustedIssuer);
        StatusListCwtKeyContext? seen = null;
        var options = CreateOptions();
        options.CwtSigningKeyResolver = context =>
        {
            seen = context;
            return Task.FromResult<SecurityKey>(new X509SecurityKey(context.CertificateChain[0]));
        };

        var result = await CheckAsync(token, options, IssuerSigningKey);

        result.Status.Should().Be(StatusType.Invalid);
        seen!.CertificateChain.Should().ContainSingle().Which.RawData.Should().Equal(certificate.RawData);
        seen.Issuer.Should().Be(TrustedIssuer);
        seen.Subject.Should().Be(ListUri);
        Encoding.UTF8.GetString(seen.KeyId!).Should().Be("k1");
    }

    [Fact]
    public async Task CheckStatusAsync_WithTamperedPayload_Throws()
    {
        var cose = CBORObject.DecodeFromBytes(await CreateManager().CreateStatusListCwtAsync(ListUri, new byte[] { 1 })).Untag();
        var other = CBORObject.DecodeFromBytes(await CreateManager().CreateStatusListCwtAsync(ListUri, new byte[] { 0 })).Untag();
        cose[2] = other[2];

        await AssertRejectedAsync(cose.WithTag(18).EncodeToBytes(), "*signature*");
    }

    [Fact]
    public async Task CheckStatusAsync_WithAnotherKey_Throws()
    {
        var token = await CreateManager().CreateStatusListCwtAsync(ListUri, new byte[1]);

        var act = () => CheckAsync(token, CreateOptions(), new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256)));

        await act.Should().ThrowAsync<SecurityTokenException>().WithMessage("*signature*");
    }

    [Fact]
    public async Task CheckStatusAsync_WithMacKeyedByPublicKey_Throws()
    {
        // Algorithm confusion: a MAC computed with the issuer's public key as the shared secret
        var publicKey = ((ECDsaSecurityKey)IssuerSigningKey).ECDsa.ExportSubjectPublicKeyInfo();
        var token = await new StatusListManager(new SymmetricSecurityKey(publicKey), "HS256").CreateStatusListCwtAsync(ListUri, new byte[1]);

        await AssertRejectedAsync(token, "*");
    }

    [Fact]
    public async Task CheckStatusAsync_WithP384KeyUnderEs256_Throws()
    {
        var key = new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP384));

        var act = async () => await CheckAsync(Sign(Header(), Claims(), key.ECDsa), CreateOptions(), key);

        await act.Should().ThrowAsync<SecurityTokenException>().WithMessage("*signature*");
    }

    [Fact]
    public async Task CheckStatusAsync_WithMinimalToken_Succeeds()
    {
        // Guards the rejection tests below: they change one thing in this accepted token
        (await CheckAsync(Sign(Header(), Claims()), CreateOptions(), IssuerSigningKey)).Status.Should().Be(StatusType.Valid);
    }

    [Fact]
    public async Task CheckStatusAsync_WithContentFormatIdAsType_Succeeds()
    {
        var token = Sign(Header().Set(16, 279), Claims());

        (await CheckAsync(token, CreateOptions(), IssuerSigningKey)).Status.Should().Be(StatusType.Valid);
    }

    [Fact]
    public async Task CheckStatusAsync_WithFullySpecifiedAlgorithm_Succeeds()
    {
        // ESP256 (-9) replaces the deprecated ES256 (-7) identifier in RFC 9864
        var token = Sign(Header().Set(1, -9), Claims());

        (await CheckAsync(token, CreateOptions(), IssuerSigningKey)).Status.Should().Be(StatusType.Valid);
    }

    [Fact]
    public async Task CheckStatusAsync_WithFractionalTimes_Succeeds()
    {
        var token = Sign(Header(), Claims().Set(6, Now + 0.5).Set(4, Now + 60.5));

        (await CheckAsync(token, CreateOptions(), IssuerSigningKey)).Status.Should().Be(StatusType.Valid);
    }

    public static IEnumerable<object[]> InvalidHeaders()
    {
        yield return new object[] { "missing typ", Without(Header(), 16) };
        yield return new object[] { "wrong typ", Header().Set(16, "application/cwt") };
        yield return new object[] { "short typ", Header().Set(16, "statuslist+cwt") };
        yield return new object[] { "wrong content format", Header().Set(16, 61) };
        yield return new object[] { "missing alg", Without(Header(), 1) };
        yield return new object[] { "unknown alg", Header().Set(1, -8) };
        yield return new object[] { "text alg", Header().Set(1, "ES256") };
        yield return new object[] { "unknown critical header", Header().Set(99, 1).Set(2, CBORObject.NewArray().Add(99)) };
        yield return new object[] { "absent critical header", Header().Set(2, CBORObject.NewArray().Add(33)) };
        yield return new object[] { "empty crit", Header().Set(2, CBORObject.NewArray()) };
    }

    [Theory]
    [MemberData(nameof(InvalidHeaders))]
    public async Task CheckStatusAsync_WithInvalidProtectedHeader_Throws(string reason, CBORObject header)
    {
        reason.Should().NotBeEmpty();
        await AssertRejectedAsync(Sign(header, Claims()), "*");
    }

    public static IEnumerable<object[]> InvalidClaims()
    {
        yield return new object[] { "missing sub", Without(Claims(), 2) };
        yield return new object[] { "other sub", Claims().Set(2, "https://example.com/statuslists/2") };
        yield return new object[] { "missing iat", Without(Claims(), 6) };
        yield return new object[] { "text iat", Claims().Set(6, "now") };
        yield return new object[] { "infinite iat", Claims().Set(6, double.PositiveInfinity) };
        yield return new object[] { "old iat", Claims().Set(6, Now - 172800) };
        yield return new object[] { "expired", Claims().Set(4, Now - 3600) };
        yield return new object[] { "text exp", Claims().Set(4, "never") };
        yield return new object[] { "not yet valid", Claims().Set(5, Now + 3600) };
        yield return new object[] { "zero ttl", Claims().Set(65534, 0) };
        yield return new object[] { "negative ttl", Claims().Set(65534, -5) };
        yield return new object[] { "text ttl", Claims().Set(65534, "60") };
        yield return new object[] { "missing status list", Without(Claims(), 65533) };
        yield return new object[] { "text status list", Claims().Set(65533, "x") };
        yield return new object[] { "invalid bits", Claims().Set(65533, List(3, new byte[] { 0x78 })) };
        yield return new object[] { "text lst", Claims().Set(65533, List(1, "eNrbuRgAAhcBXQ")) };
        yield return new object[] { "empty lst", Claims().Set(65533, List(1, Array.Empty<byte>())) };
    }

    [Theory]
    [MemberData(nameof(InvalidClaims))]
    public async Task CheckStatusAsync_WithInvalidClaims_Throws(string reason, CBORObject claims)
    {
        reason.Should().NotBeEmpty();
        await AssertRejectedAsync(Sign(Header(), claims), "*");
    }

    [Fact]
    public async Task CheckStatusAsync_WithWrongEnvelope_Throws()
    {
        var token = Sign(Header(), Claims());
        var untagged = CBORObject.DecodeFromBytes(token).Untag();
        var detached = CBORObject.DecodeFromBytes(token).Untag();
        detached[2] = CBORObject.Null;
        var duplicated = CBORObject.DecodeFromBytes(token).Untag();
        duplicated[1].Set(16, "application/cwt");

        await AssertRejectedAsync(untagged.EncodeToBytes(), "*");
        await AssertRejectedAsync(untagged.WithTag(17).EncodeToBytes(), "*");
        await AssertRejectedAsync(untagged.WithTag(18).WithTag(61).EncodeToBytes(), "*");
        await AssertRejectedAsync(untagged.WithTag(61).WithTag(18).EncodeToBytes(), "*");
        await AssertRejectedAsync(detached.WithTag(18).EncodeToBytes(), "*");
        await AssertRejectedAsync(duplicated.WithTag(18).EncodeToBytes(), "*");
        await AssertRejectedAsync(token.Concat(new byte[] { 0 }).ToArray(), "*");
        await AssertRejectedAsync(token.Take(40).ToArray(), "*");
        await AssertRejectedAsync(Encoding.ASCII.GetBytes("eyJhbGciOiJFUzI1NiJ9.e30.AA"), "*");
        await AssertRejectedAsync(Array.Empty<byte>(), "*");
    }

    [Fact]
    public void FromCbor_WithRfcReferencedToken_ReadsStatusReference()
    {
        // The status claim (65535) of the RFC 10100 Section 6.3 example
        var claim = StatusClaim.FromCbor(Convert.FromHexString(
            "a16b7374617475735f6c697374a2636964780063757269782168747470733a2f2f6578616d706c652e636f6d2f7374617475736c697374732f31"));

        claim.StatusList!.Index.Should().Be(0);
        claim.StatusList.Uri.Should().Be(ListUri);
    }

    [Fact]
    public void ToCbor_WithReference_MatchesRfcEncoding()
    {
        Convert.ToHexString(Reference(0).ToCbor()).ToLowerInvariant().Should().Be(
            "a16b7374617475735f6c697374a2636964780063757269782168747470733a2f2f6578616d706c652e636f6d2f7374617475736c697374732f31");
    }

    [Theory]
    [InlineData("a0")] // no status mechanism
    [InlineData("01")] // not a map
    [InlineData("a16b7374617475735f6c69737401")] // status_list is not a map
    [InlineData("a16b7374617475735f6c697374a16369647800")] // no uri
    [InlineData("a16b7374617475735f6c697374a2636964782063757269616a")] // negative idx
    [InlineData("ff")] // malformed CBOR
    public void FromCbor_WithInvalidStatus_ThrowsFormatException(string hex)
    {
        var act = () => StatusClaim.FromCbor(Convert.FromHexString(hex));

        act.Should().Throw<FormatException>();
    }

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private static CBORObject Header() => CBORObject.NewMap().Set(1, -7).Set(16, "application/statuslist+cwt");

    private static CBORObject Claims() => CBORObject.NewMap()
        .Set(2, ListUri).Set(6, Now).Set(65533, List(1, Convert.FromHexString("78da63000000010001")));

    private static CBORObject Without(CBORObject map, int label)
    {
        map.Remove(label).Should().BeTrue();
        return map;
    }

    private static CBORObject List(int bits, object lst) => CBORObject.NewMap().Set("bits", bits).Set("lst", lst);

    private static CBORObject ReadClaims(byte[] token) =>
        CBORObject.DecodeFromBytes(CBORObject.DecodeFromBytes(token)[2].GetByteString());

    /// <summary>Signs independently of the library so malformed tokens still carry a valid signature.</summary>
    private byte[] Sign(CBORObject header, CBORObject claims, ECDsa? key = null)
    {
        var (protectedBytes, payload) = (header.EncodeToBytes(), claims.EncodeToBytes());
        var toSign = CBORObject.NewArray().Add("Signature1").Add(protectedBytes).Add(Array.Empty<byte>()).Add(payload);
        var signature = (key ?? ((ECDsaSecurityKey)IssuerSigningKey).ECDsa).SignData(toSign.EncodeToBytes(), HashAlgorithmName.SHA256);
        return CBORObject.NewArray().Add(protectedBytes).Add(CBORObject.NewMap()).Add(payload).Add(signature).WithTag(18).EncodeToBytes();
    }

    private async Task AssertRejectedAsync(byte[] token, string message, StatusListOptions? options = null)
    {
        var act = () => CheckAsync(token, options ?? CreateOptions(), IssuerSigningKey);

        await act.Should().ThrowAsync<SecurityTokenException>().WithMessage(message);
    }

    private static StatusClaim Reference(int index) => new() { StatusList = new StatusListReference { Index = index, Uri = ListUri } };

    private static Task<StatusCheckResult> CheckAsync(byte[] token, StatusListOptions options, SecurityKey key, int index = 0) =>
        CheckAsync(new CwtHandler(token), options, key, index);

    private static async Task<StatusCheckResult> CheckAsync(CwtHandler handler, StatusListOptions options, SecurityKey key, int index)
    {
        using var httpClient = new HttpClient(handler);
        using var verifier = new StatusListVerifier(httpClient);
        return await verifier.CheckStatusAsync(Reference(index), _ => Task.FromResult(key), options);
    }

    private static StatusListOptions CreateOptions() => new()
    {
        EnableStatusChecking = true,
        TokenFormat = StatusListTokenFormat.Cwt,
        ValidateStatusListIssuer = false,
        CacheStatusLists = false,
        RetryPolicy = new RetryPolicy { MaxRetries = 0 }
    };

    private sealed class CwtHandler(byte[] body) : HttpMessageHandler
    {
        public string[] AcceptedMediaTypes { get; private set; } = Array.Empty<string>();

        public int Requests
        {
            get; private set;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            AcceptedMediaTypes = request.Headers.Accept.Select(a => a.MediaType!).ToArray();
            var content = new ByteArrayContent(body);
            content.Headers.ContentType = new MediaTypeHeaderValue(StatusListConstants.CwtMediaType);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
