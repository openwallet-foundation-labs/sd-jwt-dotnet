using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.StatusList.Issuer;
using SdJwt.Net.StatusList.Models;
using SdJwt.Net.StatusList.Verifier;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace SdJwt.Net.StatusList.Tests.Verifier;

/// <summary>
/// Tests that <see cref="StatusListVerifier"/> caches only Status List Tokens that passed validation.
/// </summary>
public class StatusListVerifierCacheTests : TestBase
{
    private const string ListUri = "https://example.com/statuslists/1";

    [Theory]
    [InlineData(StatusListTokenFormat.Jwt)]
    [InlineData(StatusListTokenFormat.Cwt)]
    public async Task CheckStatusAsync_AfterResponseWithWrongSignature_FetchesAgainAndCachesValidToken(StatusListTokenFormat format)
    {
        using var untrustedKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var forged = await CreateTokenAsync(format, new ECDsaSecurityKey(untrustedKey));
        var valid = await CreateTokenAsync(format, IssuerSigningKey);
        var handler = new SequenceHandler(forged, valid);
        using var context = new CheckContext(handler, CreateOptions(format), IssuerSigningKey);

        await context.Invoking(c => c.CheckAsync()).Should().ThrowAsync<SecurityTokenException>();
        context.Cache.Count.Should().Be(0);

        (await context.CheckAsync()).Status.Should().Be(StatusType.Valid);
        (await context.CheckAsync()).Status.Should().Be(StatusType.Valid);
        handler.Requests.Should().Be(2);
    }

    [Theory]
    [InlineData(StatusListTokenFormat.Jwt)]
    [InlineData(StatusListTokenFormat.Cwt)]
    public async Task CheckStatusAsync_AfterMalformedResponseWithErrorsAllowed_FetchesAgain(StatusListTokenFormat format)
    {
        var valid = await CreateTokenAsync(format, IssuerSigningKey);
        var handler = new SequenceHandler(Encoding.ASCII.GetBytes("<html>error page</html>"), valid);
        var options = CreateOptions(format);
        options.FailOnStatusCheckError = false;
        using var context = new CheckContext(handler, options, IssuerSigningKey);

        (await context.CheckAsync()).StatusValue.Should().Be(-1);
        (await context.CheckAsync()).Status.Should().Be(StatusType.Valid);
        handler.Requests.Should().Be(2);
    }

    [Fact]
    public async Task CheckStatusAsync_AfterInvalidResponseWithETag_DoesNotSendConditionalRequest()
    {
        using var untrustedKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var forged = await CreateTokenAsync(StatusListTokenFormat.Jwt, new ECDsaSecurityKey(untrustedKey));
        var valid = await CreateTokenAsync(StatusListTokenFormat.Jwt, IssuerSigningKey);
        var handler = new SequenceHandler(forged, valid);
        var options = CreateOptions(StatusListTokenFormat.Jwt);
        options.FailOnStatusCheckError = false;
        using var context = new CheckContext(handler, options, IssuerSigningKey);

        await context.CheckAsync();
        await context.CheckAsync();

        handler.ConditionalRequests.Should().Be(0);
    }

    [Fact]
    public async Task CheckStatusAsync_WithValidResponse_CachesTokenAndETag()
    {
        var valid = await CreateTokenAsync(StatusListTokenFormat.Jwt, IssuerSigningKey);
        var handler = new SequenceHandler(valid);
        using var context = new CheckContext(handler, CreateOptions(StatusListTokenFormat.Jwt), IssuerSigningKey);

        await context.CheckAsync();

        context.Cache.Count.Should().Be(2);
    }

    [Fact]
    public async Task CheckStatusAsync_WithJwtTimeToLive_FetchesAgainWhenItEnds()
    {
        var token = Encoding.ASCII.GetBytes(await new StatusListManager(IssuerSigningKey, IssuerSigningAlgorithm)
            .CreateStatusListTokenAsync(ListUri, new byte[8], timeToLive: 1));
        var handler = new SequenceHandler(token);
        using var context = new CheckContext(handler, CreateOptions(StatusListTokenFormat.Jwt), IssuerSigningKey);

        await context.CheckAsync();
        await context.CheckAsync();
        handler.Requests.Should().Be(1);

        await Task.Delay(TimeSpan.FromSeconds(1.3));
        await context.CheckAsync();
        handler.Requests.Should().Be(2);
    }

    private static async Task<byte[]> CreateTokenAsync(StatusListTokenFormat format, SecurityKey key)
    {
        var manager = new StatusListManager(key, IssuerSigningAlgorithm);
        return format == StatusListTokenFormat.Cwt
            ? await manager.CreateStatusListCwtAsync(ListUri, new byte[8])
            : Encoding.ASCII.GetBytes(await manager.CreateStatusListTokenAsync(ListUri, new byte[8]));
    }

    private static StatusListOptions CreateOptions(StatusListTokenFormat format) => new()
    {
        EnableStatusChecking = true,
        TokenFormat = format,
        ValidateStatusListIssuer = false,
        RetryPolicy = new RetryPolicy { MaxRetries = 0 }
    };

    private sealed class CheckContext : IDisposable
    {
        private readonly HttpClient _httpClient;
        private readonly StatusListVerifier _verifier;
        private readonly StatusListOptions _options;
        private readonly SecurityKey _key;

        public CheckContext(HttpMessageHandler handler, StatusListOptions options, SecurityKey key)
        {
            _httpClient = new HttpClient(handler);
            _verifier = new StatusListVerifier(_httpClient, Cache);
            _options = options;
            _key = key;
        }

        public MemoryCache Cache { get; } = new(new MemoryCacheOptions());

        public Task<StatusCheckResult> CheckAsync() => _verifier.CheckStatusAsync(
            new StatusClaim { StatusList = new StatusListReference { Index = 0, Uri = ListUri } },
            _ => Task.FromResult(_key),
            _options);

        public void Dispose()
        {
            _verifier.Dispose();
            _httpClient.Dispose();
            Cache.Dispose();
        }
    }

    /// <summary>
    /// Returns the given bodies in order and then repeats the last one. Every response has its own ETag.
    /// </summary>
    private sealed class SequenceHandler(params byte[][] bodies) : HttpMessageHandler
    {
        public int Requests
        {
            get; private set;
        }

        public int ConditionalRequests
        {
            get; private set;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ConditionalRequests += request.Headers.IfNoneMatch.Count;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bodies[Math.Min(Requests, bodies.Length - 1)])
            };
            Requests++;
            response.Headers.ETag = new EntityTagHeaderValue($"\"{Requests}\"");
            return Task.FromResult(response);
        }
    }
}
