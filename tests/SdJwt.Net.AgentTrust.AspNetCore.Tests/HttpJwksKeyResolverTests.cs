using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace SdJwt.Net.AgentTrust.AspNetCore.Tests;

public sealed class HttpJwksKeyResolverTests : IDisposable
{
    private const string Issuer = "agent://alpha";
    private const string Endpoint = "https://keys.example.com/jwks";

    private readonly Server _server = new();
    private readonly Clock _clock = new();

    public void Dispose() => _server.Dispose();

    private HttpJwksKeyResolver Resolver(HttpJwksKeyResolverOptions? options = null)
        => new(new Dictionary<string, string> { [Issuer] = Endpoint }, _server, options, timeProvider: _clock);

    private static Dictionary<string, string> Key(string id, string? use = null)
    {
        var parameters = ECDsa.Create(ECCurve.NamedCurves.nistP256).ExportParameters(false);
        var key = new Dictionary<string, string>
        {
            ["kty"] = "EC",
            ["crv"] = "P-256",
            ["kid"] = id,
            ["x"] = Base64UrlEncoder.Encode(parameters.Q.X!),
            ["y"] = Base64UrlEncoder.Encode(parameters.Q.Y!)
        };
        if (use != null)
        {
            key["use"] = use;
        }

        return key;
    }

    private void Publish(params Dictionary<string, string>[] keys) => _server.Body = JsonSerializer.Serialize(new
    {
        keys
    });

    [Fact]
    public async Task ResolveKeyAsync_FetchesOnceAndCaches()
    {
        Publish(Key("k1"));
        var resolver = Resolver();

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => resolver.ResolveKeyAsync(Issuer, "k1")));

        (await resolver.ResolveKeyAsync(Issuer, "k1")).Should().NotBeNull();
        _server.Requests.Should().Be(1);
    }

    [Fact]
    public async Task ResolveKeyAsync_WithRotatedKey_FetchesAgainButNotForEachUnknownKey()
    {
        Publish(Key("k1"));
        var resolver = Resolver();
        await resolver.ResolveKeyAsync(Issuer, "k1");
        Publish(Key("k2"));

        (await resolver.ResolveKeyAsync(Issuer, "k2")).Should().BeNull("the last request was just now");
        _clock.Advance(TimeSpan.FromSeconds(31));
        (await resolver.ResolveKeyAsync(Issuer, "k2")).Should().NotBeNull();
        (await resolver.ResolveKeyAsync(Issuer, "k1")).Should().BeNull("the issuer withdrew it");
        (await resolver.ResolveKeyAsync(Issuer, "unknown")).Should().BeNull();
        _server.Requests.Should().Be(2);
    }

    [Fact]
    public async Task ResolveKeyAsync_WhenTheEndpointFails_UsesTheCacheForALimitedTime()
    {
        Publish(Key("k1"));
        var resolver = Resolver();
        await resolver.ResolveKeyAsync(Issuer, "k1");
        _server.Status = HttpStatusCode.InternalServerError;

        _clock.Advance(TimeSpan.FromMinutes(90));
        (await resolver.ResolveKeyAsync(Issuer, "k1")).Should().NotBeNull();
        _clock.Advance(TimeSpan.FromMinutes(31));
        var act = () => resolver.ResolveKeyAsync(Issuer, "k1");
        await act.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task ResolveKeysAsync_KeepsOnlyPublicSignatureKeys()
    {
        var privateKey = Key("private");
        privateKey["d"] = "AAAA";
        var symmetric = new Dictionary<string, string> { ["kty"] = "oct", ["kid"] = "secret", ["k"] = "AAAA" };
        Publish(Key("sig", "sig"), Key("enc", "enc"), privateKey, symmetric);

        (await Resolver().ResolveKeysAsync(Issuer)).Select(k => k.KeyId).Should().Equal("sig");
    }

    [Theory]
    [InlineData("""{"error":"unavailable"}""")]
    [InlineData("""{"keys":{}}""")]
    [InlineData("[]")]
    [InlineData("not json")]
    public async Task ResolveKeysAsync_WithUnusableDocument_Throws(string body)
    {
        _server.Body = body;
        var act = () => Resolver().ResolveKeysAsync(Issuer);

        await act.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task ResolveKeyAsync_WhenTheIssuerPublishesNoKeys_StopsTrustingTheCachedOnes()
    {
        Publish(Key("k1"));
        var resolver = Resolver();
        await resolver.ResolveKeyAsync(Issuer, "k1");
        Publish();
        _clock.Advance(TimeSpan.FromMinutes(61));

        (await resolver.ResolveKeyAsync(Issuer, "k1")).Should().BeNull();
        (await resolver.ResolveKeysAsync(Issuer)).Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveKeyAsync_WhenCallersGoAway_StillMakesOneRequest()
    {
        Publish(Key("k1"));
        var resolver = Resolver();
        for (var i = 0; i < 5; i++)
        {
            using var cancelled = new CancellationTokenSource(1);
            var act = () => resolver.ResolveKeyAsync(Issuer, "k1", cancelled.Token);
            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        (await resolver.ResolveKeyAsync(Issuer, "k1")).Should().NotBeNull();
        _server.Requests.Should().Be(1);
    }

    [Fact]
    public async Task ResolveKeyAsync_DuringAnOutage_DoesNotWaitForTheEndpoint()
    {
        Publish(Key("k1"));
        var resolver = Resolver();
        await resolver.ResolveKeyAsync(Issuer, "k1");
        _server.Status = HttpStatusCode.InternalServerError;
        _clock.Advance(TimeSpan.FromMinutes(61));
        await resolver.ResolveKeyAsync(Issuer, "k1");

        _server.Delay = Timeout.InfiniteTimeSpan;
        _clock.Advance(TimeSpan.FromMinutes(1));
        (await resolver.ResolveKeyAsync(Issuer, "k1").WaitAsync(TimeSpan.FromSeconds(5))).Should().NotBeNull();
    }

    [Fact]
    public async Task ResolveKeysAsync_WithOversizedDocument_Throws()
    {
        Publish(Key("k1"));
        var act = () => Resolver(new HttpJwksKeyResolverOptions { MaxResponseBytes = 10 }).ResolveKeysAsync(Issuer);

        await act.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task ResolveKeysAsync_AfterARedirect_Throws()
    {
        Publish(Key("k1"));
        _server.FinalAddress = "https://other.example.com/jwks";
        var act = () => Resolver().ResolveKeysAsync(Issuer);

        await act.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task ResolveKeysAsync_WithUnknownIssuer_MakesNoRequest()
    {
        (await Resolver().ResolveKeysAsync("agent://other")).Should().BeEmpty();
        _server.Requests.Should().Be(0);
    }

    [Theory]
    [InlineData("http://keys.example.com/jwks", false)]
    [InlineData("/jwks", false)]
    [InlineData("http://localhost:5000/jwks", true)]
    public void Constructor_RequiresHttpsExceptOnLoopback(string endpoint, bool valid)
    {
        var act = () => new HttpJwksKeyResolver(new Dictionary<string, string> { [Issuer] = endpoint }, _server);

        if (valid)
        {
            act.Should().NotThrow();
        }
        else
        {
            act.Should().Throw<ArgumentException>();
        }
    }

    [Fact]
    public async Task Verifier_WithResolver_AcceptsATokenFromTheIssuer()
    {
        var key = new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256)) { KeyId = "k1" };
        var parameters = key.ECDsa.ExportParameters(false);
        var published = Key("k1");
        published["x"] = Base64UrlEncoder.Encode(parameters.Q.X!);
        published["y"] = Base64UrlEncoder.Encode(parameters.Q.Y!);
        Publish(published);
        var token = new CapabilityTokenIssuer(key, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore()).Mint(new CapabilityTokenOptions
        {
            Issuer = Issuer,
            Audience = "https://api.example.com",
            Capability = new CapabilityClaim { Tool = "orders", Action = "Read" },
            Context = new CapabilityContext { CorrelationId = "corr" }
        }).Token;
        var context = new AgentTrustVerificationContext { ExpectedAudience = "https://api.example.com", KeyResolver = Resolver() };

        var result = await new CapabilityTokenVerifier(new MemoryNonceStore()).VerifyAsync(token, context);

        result.IsValid.Should().BeTrue(result.Error);
    }

    private sealed class Server : HttpMessageHandler, IHttpClientFactory
    {
        private int _requests;

        public string Body { get; set; } = "";

        public string? FinalAddress
        {
            get; set;
        }

        public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(100);

        public int Requests => _requests;

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            await Task.Delay(Delay, cancellationToken);
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent(Body),
                RequestMessage = FinalAddress == null ? request : new HttpRequestMessage(HttpMethod.Get, FinalAddress)
            };
        }
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public void Advance(TimeSpan time) => _now += time;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
