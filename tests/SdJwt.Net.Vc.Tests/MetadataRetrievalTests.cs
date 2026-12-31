using FluentAssertions;
using SdJwt.Net.Vc.Metadata;
using System.Net;
using System.Text;
using Xunit;

namespace SdJwt.Net.Vc.Tests;

/// <summary>
/// Tests for the HTTP retrieval and URL validation rules in SD-JWT VC draft-28 sections 3, 4 and 7.1.
/// </summary>
public class MetadataRetrievalTests
{
    private const string Vct = "https://types.example.com/pid";
    private const string Issuer = "https://issuer.example.com";

    [Theory]
    [InlineData("""{ "path": ["name"], "display": "Name", "svg_id": 7 }""")]
    [InlineData("""{ "path": ["names", null], "display": [{ "locale": 1 }], "svg_id": "names" }""")]
    public async Task ResolveAsync_WithNonConformingClaimDisplayAndSvgId_IgnoresThem(string claim)
    {
        using var client = CreateClient($$"""{ "vct": "{{Vct}}", "claims": [{{claim}}] }""");

        var result = await new TypeMetadataResolver(client).ResolveAsync(Vct);

        var resolved = result.Metadata.Claims.Should().ContainSingle().Subject;
        resolved.Display.Should().BeNull();
        resolved.SvgId.Should().BeNull();
    }

    [Theory]
    [InlineData("https://localhost/pid")]
    [InlineData("https://api.localhost/pid")]
    [InlineData("https://10.0.0.5/pid")]
    [InlineData("https://100.64.0.1/pid")]
    [InlineData("https://169.254.169.254/pid")]
    [InlineData("https://0.0.0.0/pid")]
    [InlineData("https://[::1]/pid")]
    [InlineData("https://[fd00::1]/pid")]
    [InlineData("https://[::ffff:10.0.0.5]/pid")]
    public async Task ResolveAsync_WithInternalHost_ThrowsWithoutRequest(string url)
    {
        var handler = new RespondingHandler($$"""{ "vct": "{{url}}", "issuer": "{{url}}", "jwks": { "keys": [{ "kty": "EC" }] } }""");
        using var client = new HttpClient(handler);

        var resolveType = () => new TypeMetadataResolver(client).ResolveAsync(url);
        var resolveIssuer = () => new JwtVcIssuerMetadataResolver(client).ResolveAsync(url);

        await resolveType.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not allowed*");
        await resolveIssuer.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not allowed*");
        handler.Requests.Should().Be(0);
    }

    [Theory]
    [InlineData("https://issuer.example.com/a/../b")]
    [InlineData("https://issuer.example.com/./b")]
    [InlineData("https://issuer.example.com/a/%2e%2E/b")]
    [InlineData("https://issuer.example.com/a/..")]
    public async Task ResolveAsync_WithDotSegmentsInIssuer_Throws(string issuer)
    {
        using var client = CreateClient($$"""{ "issuer": "{{issuer}}", "jwks": { "keys": [{ "kty": "EC" }] } }""");

        var act = () => new JwtVcIssuerMetadataResolver(client).ResolveAsync(issuer);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*dot-segments*");
    }

    [Theory]
    [InlineData("http://issuer.example.com/metadata")]
    [InlineData("https://127.0.0.1/metadata")]
    public async Task ResolveAsync_WhenRedirectedToUnsafeUrl_Throws(string finalUrl)
    {
        using var client = CreateClient(
            $$"""{ "vct": "{{Vct}}", "issuer": "{{Issuer}}", "jwks": { "keys": [{ "kty": "EC" }] } }""", new Uri(finalUrl));

        var resolveType = () => new TypeMetadataResolver(client).ResolveAsync(Vct);
        var resolveIssuer = () => new JwtVcIssuerMetadataResolver(client).ResolveAsync(Issuer);

        await resolveType.Should().ThrowAsync<InvalidOperationException>();
        await resolveIssuer.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task ResolveAsync_WithResponseOverSizeLimit_StopsReading()
    {
        var stream = new EndlessStream();
        using var client = new HttpClient(new RespondingHandler(new StreamContent(stream) { Headers = { ContentType = new("application/json") } }));
        var options = new TypeMetadataResolverOptions { MaxResponseBytes = 1000 };

        var act = () => new TypeMetadataResolver(client, options).ResolveAsync(Vct);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*size limit*");
        stream.BytesRead.Should().BeLessThan(1_000_000);
    }

    [Fact]
    public async Task ResolveAsync_WithPrivateHostAllowed_Succeeds()
    {
        const string url = "https://10.0.0.5/pid";
        using var client = CreateClient($$"""{ "vct": "{{url}}" }""");

        var result = await new TypeMetadataResolver(client, new TypeMetadataResolverOptions { AllowPrivateHosts = true }).ResolveAsync(url);

        result.Metadata.Vct.Should().Be(url);
    }

    [Fact]
    public async Task MetadataHttpClient_WhenNameResolvesToInternalAddress_RefusesToConnect()
    {
        using var client = MetadataHttpClientFactory.Create();

        var act = () => client.GetAsync("https://localhost:9/");

        await act.Should().ThrowAsync<HttpRequestException>().WithMessage("*not allowed*");
    }

    private static HttpClient CreateClient(string body, Uri? finalUri = null) => new(new RespondingHandler(body, finalUri));

    private sealed class EndlessStream : MemoryStream
    {
        public long BytesRead
        {
            get; private set;
        }

        public override bool CanSeek => false;

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            BytesRead += count;
            return Task.FromResult(count);
        }
    }

    private sealed class RespondingHandler(HttpContent content, Uri? finalUri = null) : HttpMessageHandler
    {
        public RespondingHandler(string body, Uri? finalUri = null)
            : this(new StringContent(body, Encoding.UTF8, "application/json"), finalUri)
        {
        }

        public int Requests
        {
            get; private set;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = finalUri == null ? request : new HttpRequestMessage(HttpMethod.Get, finalUri),
                Content = content
            });
        }
    }
}
