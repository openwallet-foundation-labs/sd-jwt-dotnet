using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace SdJwt.Net.AgentTrust.AspNetCore.Tests;

/// <summary>
/// Runs requests through a real web server and the routing, authorization and error handling around the middleware.
/// </summary>
public sealed class HostedVerificationTests : IAsyncDisposable
{
    private const string Agent = "agent://alpha";
    private const string Audience = "https://api.example.com";

    private readonly ECDsaSecurityKey _issuerKey = new(ECDsa.Create(ECCurve.NamedCurves.nistP256));
    private readonly ECDsaSecurityKey _holderKey = new(ECDsa.Create(ECCurve.NamedCurves.nistP256));
    private readonly HttpClient _client = new();
    private WebApplication? _app;

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        if (_app != null)
        {
            await _app.DisposeAsync();
        }
    }

    private async Task StartAsync(
        Action<WebApplication> configureApp,
        Action<AgentTrustVerificationOptions>? configure = null,
        Action<WebApplicationBuilder>? configureBuilder = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IPolicyEngine>(new DefaultPolicyEngine(new PolicyBuilder().Allow("*", "*", "*").Build()));
        builder.Services.AddAgentTrustVerification(o =>
        {
            o.Audience = Audience;
            o.TrustedIssuers = new Dictionary<string, SecurityKey> { [Agent] = _issuerKey };
            configure?.Invoke(o);
        });
        configureBuilder?.Invoke(builder);
        _app = builder.Build();
        configureApp(_app);
        await _app.StartAsync();
        _client.BaseAddress = new Uri(_app.Urls.Single());
    }

    private string Mint(string action = "Read", Action<CapabilityTokenOptions>? configure = null)
    {
        var options = new CapabilityTokenOptions
        {
            Issuer = Agent,
            Audience = Audience,
            Capability = new CapabilityClaim { Tool = "crm", Action = action },
            Context = new CapabilityContext { CorrelationId = "corr" }
        };
        configure?.Invoke(options);
        return new CapabilityTokenIssuer(_issuerKey, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore()).Mint(options).Token;
    }

    private async Task<HttpResponseMessage> SendAsync(
        string path, string token, HttpMethod? method = null, HttpContent? content = null, string scheme = "Bearer", string? proof = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue(scheme, token);
        if (proof != null)
        {
            request.Headers.Add("DPoP", proof);
        }

        return await _client.SendAsync(request);
    }

    [Theory]
    [InlineData("Read", null, HttpStatusCode.Forbidden)]
    [InlineData("Delete", null, HttpStatusCode.OK)]
    [InlineData("Delete", "customers/*", HttpStatusCode.OK)]
    [InlineData("Delete", "orders/*", HttpStatusCode.Forbidden)]
    public async Task RequireCapability_OnAMinimalApi_IsEnforced(string action, string? resource, HttpStatusCode expected)
    {
        await StartAsync(app =>
        {
            app.UseAgentTrustVerification();
            app.MapGet("/customers", [RequireCapability("crm", "Delete", Resource = "customers/1")] () => "done");
        }, o => o.ExcludedPaths = ["/customers"]);

        (await SendAsync("/customers", Mint(action, o => o.Capability.Resource = resource))).StatusCode.Should().Be(expected);
        (await _client.GetAsync("/customers")).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a requirement is not excluded");
    }

    [Theory]
    [InlineData("/people/a%40b.example")]
    [InlineData("/people/a%3Ab%2Bc%27d")]
    [InlineData("/people/a%20b%C3%A9?q=x%2Fy")]
    [InlineData("/people/plain")]
    public async Task EncodedPath_MatchesTheSignedUrl(string path)
    {
        await StartAsync(app =>
        {
            app.UseAgentTrustVerification();
            app.MapGet("/people/{id}", (string id) => id);
        }, o => o.PublicOrigin = "https://public.example.com");
        var url = "https://public.example.com" + path;
        var bound = Mint(configure: o => o.RequestBinding = new RequestBinding { Method = "GET", Uri = url });
        (await SendAsync(path, bound)).StatusCode.Should().Be(HttpStatusCode.OK);

        var token = Mint(configure: o =>
            o.SenderConstraint = SenderConstraint.Dpop(Base64UrlEncoder.Encode(_holderKey.ComputeJwkThumbprint())));
        var proof = DpopProofFactory.Create(new SigningCredentials(_holderKey, SecurityAlgorithms.EcdsaSha256), "GET", url, token);
        (await SendAsync(path, token, scheme: "DPoP", proof: proof)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task DpopScheme_WithATokenThatIsNotBound_IsRejected()
    {
        await StartAsync(app =>
        {
            app.UseAgentTrustVerification();
            app.MapGet("/", () => "done");
        });

        (await SendAsync("/", Mint(), scheme: "DPoP", proof: "garbage")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CertificateBoundToken_WithoutACertificate_GetsABearerChallenge()
    {
        await StartAsync(app =>
        {
            app.UseAgentTrustVerification();
            app.MapGet("/", () => "done");
        });
        var token = Mint(configure: o => o.SenderConstraint = SenderConstraint.Mtls(RequestBinding.ComputeHash([1])));

        var response = await SendAsync("/", token);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.Should().ContainSingle(h => h.Scheme == "Bearer");
    }

    [Theory]
    [InlineData(false, false, HttpStatusCode.ServiceUnavailable)]
    [InlineData(false, true, HttpStatusCode.ServiceUnavailable)]
    [InlineData(true, false, HttpStatusCode.Forbidden)]
    public async Task BodyReadBeforeTheMiddleware_DoesNotEscapeTheLimit(bool buffered, bool chunked, HttpStatusCode expected)
    {
        await StartAsync(app =>
        {
            app.Use(async (context, next) =>
            {
                if (buffered)
                {
                    context.Request.EnableBuffering();
                }

                await context.Request.Body.CopyToAsync(Stream.Null);
                await next(context);
            });
            app.UseAgentTrustVerification();
            app.MapPost("/", () => "done");
        });
        var token = Mint(configure: o => o.Capability.Limits = new CapabilityLimits { MaxPayloadBytes = 5 });
        using var content = new StringContent(new string('a', 100));
        if (chunked)
        {
            content.Headers.ContentLength = null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "/") { Content = content };
        request.Headers.TransferEncodingChunked = chunked ? true : null;
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        (await _client.SendAsync(request)).StatusCode.Should().Be(expected);
    }

    [Fact]
    public async Task ServerBodyLimit_GivesPayloadTooLarge()
    {
        await StartAsync(app =>
        {
            app.UseAgentTrustVerification();
            app.MapPost("/", () => "done");
        }, configureBuilder: b => b.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 10));
        var token = Mint(configure: o => o.Capability.Limits = new CapabilityLimits { MaxPayloadBytes = 1000 });

        (await SendAsync("/", token, HttpMethod.Post, new ByteArrayContent(Encoding.UTF8.GetBytes(new string('a', 100)))))
            .StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task ErrorPages_KeepTheStatusOfTheFailure()
    {
        await StartAsync(app =>
        {
            app.UseExceptionHandler("/error");
            app.UseStatusCodePagesWithReExecute("/error");
            app.UseAgentTrustVerification();
            app.MapGet("/fail", string () => throw new InvalidOperationException());
            app.MapGet("/error", () => "error page");
        });

        var failed = await SendAsync("/fail", Mint());
        failed.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await failed.Content.ReadAsStringAsync()).Should().Be("error page");
        (await SendAsync("/missing", Mint())).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.GetAsync("/fail")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AgentTrustPolicy_WithoutAnAuthenticationScheme_AnswersWithTheRightStatus()
    {
        await StartAsync(app =>
        {
            app.UseAgentTrustVerification();
            app.UseAuthorization();
            app.MapGet("/delete", () => "done").RequireAuthorization("delete");
            app.MapGet("/public", () => "done").RequireAuthorization("delete");
        }, o => o.ExcludedPaths = ["/public"], b => b.Services.AddAuthorizationBuilder()
            .AddAgentTrustPolicy("delete", "crm", "Delete").AddAgentTrustPolicy("read", "crm", "Read"));

        (await SendAsync("/delete", Mint("Delete"))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync("/delete", Mint())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.GetAsync("/public")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void AddAgentTrustJwks_WhenAResolverIsRegistered_Throws()
    {
        var services = new ServiceCollection();
        var issuers = new Dictionary<string, string> { [Agent] = "https://keys.example.com/jwks" };
        services.AddAgentTrustJwks(issuers);

        var act = () => services.AddAgentTrustJwks(issuers);

        act.Should().Throw<InvalidOperationException>();
    }
}
