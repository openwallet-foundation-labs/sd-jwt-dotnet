using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace SdJwt.Net.AgentTrust.AspNetCore.Tests;

/// <summary>
/// Runs requests through the services and middleware a host gets from the registration methods.
/// </summary>
public class HttpVerificationTests
{
    private const string Agent = "agent://alpha";
    private const string Audience = "https://api.example.com";

    private readonly ECDsaSecurityKey _issuerKey = new(ECDsa.Create(ECCurve.NamedCurves.nistP256));
    private readonly ECDsaSecurityKey _holderKey = new(ECDsa.Create(ECCurve.NamedCurves.nistP256));
    private readonly Recorder _receipts = new();

    private RequestDelegate Pipeline(
        Action<AgentTrustVerificationOptions>? configure = null, IPolicyEngine? policy = null, RequestDelegate? app = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IReceiptWriter>(_receipts);
        services.AddSingleton(policy ?? new DefaultPolicyEngine(new PolicyBuilder().Allow("*", "orders", "Read").Build()));
        services.AddAgentTrustVerification(o =>
        {
            o.Audience = Audience;
            o.TrustedIssuers = new Dictionary<string, SecurityKey> { [Agent] = _issuerKey };
            configure?.Invoke(o);
        });
        var builder = new ApplicationBuilder(services.BuildServiceProvider());
        builder.UseAgentTrustVerification();
        builder.Run(app ?? (context =>
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        }));
        return builder.Build();
    }

    private string Mint(Action<CapabilityTokenOptions>? configure = null)
    {
        var options = new CapabilityTokenOptions
        {
            Issuer = Agent,
            Audience = Audience,
            Capability = new CapabilityClaim { Tool = "orders", Action = "Read" },
            Context = new CapabilityContext { CorrelationId = "corr" }
        };
        configure?.Invoke(options);
        return new CapabilityTokenIssuer(_issuerKey, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore()).Mint(options).Token;
    }

    private static DefaultHttpContext Request(string? authorization, string method = "GET", string body = "")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("api.example.com");
        context.Request.Path = "/orders/1";
        context.Request.QueryString = new QueryString("?expand=lines");
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        if (authorization != null)
        {
            context.Request.Headers.Authorization = authorization;
        }

        return context;
    }

    private static async Task<DefaultHttpContext> SendAsync(RequestDelegate pipeline, DefaultHttpContext context)
    {
        await pipeline(context);
        return context;
    }

    private SenderConstraint DpopBinding
        => SenderConstraint.Dpop(Base64UrlEncoder.Encode(_holderKey.ComputeJwkThumbprint()));

    private string Proof(string token, string method = "GET", string uri = "https://api.example.com/orders/1")
        => DpopProofFactory.Create(new SigningCredentials(_holderKey, SecurityAlgorithms.EcdsaSha256), method, uri, token);

    [Fact]
    public async Task Request_WithValidToken_ReachesTheApplicationOnce()
    {
        var pipeline = Pipeline();
        var token = Mint();

        var first = await SendAsync(pipeline, Request($"Bearer {token}"));
        first.Response.StatusCode.Should().Be(204);
        first.GetVerifiedCapability()!.Tool.Should().Be("orders");
        first.GetAgentIssuer().Should().Be(Agent);
        first.GetCapabilityContext()!.CorrelationId.Should().Be("corr");

        var second = await SendAsync(pipeline, Request($"Bearer {token}"));
        second.Response.StatusCode.Should().Be(401);
        second.GetVerifiedCapability().Should().BeNull();
        _receipts.Written.Select(r => r.Decision).Should().Equal(ReceiptDecision.Allow, ReceiptDecision.Deny);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Basic abc")]
    [InlineData("Bearer")]
    [InlineData("Bearer ")]
    [InlineData("abc")]
    public async Task Request_WithoutASupportedCredential_GetsAChallengeWithoutAnError(string? authorization)
    {
        var context = await SendAsync(Pipeline(), Request(authorization));

        context.Response.StatusCode.Should().Be(401);
        context.Response.Headers.WWWAuthenticate.Should().HaveCount(2).And.NotContain(h => h!.Contains("error"));
    }

    [Fact]
    public async Task Request_WithTwoAuthorizationHeaders_IsABadRequest()
    {
        var context = Request(null);
        context.Request.Headers.Authorization = new[] { $"Bearer {Mint()}", $"Bearer {Mint()}" };

        (await SendAsync(Pipeline(), context)).Response.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task Request_ThatIsRejected_GetsTheStatusForTheReason()
    {
        var invalid = await SendAsync(Pipeline(), Request("Bearer not-a-token"));
        invalid.Response.StatusCode.Should().Be(401);
        invalid.Response.Headers.WWWAuthenticate.ToString().Should().Be("Bearer error=\"invalid_token\"");

        var denied = await SendAsync(Pipeline(), Request($"Bearer {Mint(o => o.Capability.Action = "Delete")}"));
        denied.Response.StatusCode.Should().Be(403);
        denied.Response.Headers.WWWAuthenticate.ToString().Should().Be("Bearer error=\"insufficient_scope\"");

        var unavailable = await SendAsync(Pipeline(policy: new BrokenEngine()), Request($"Bearer {Mint()}"));
        unavailable.Response.StatusCode.Should().Be(503);

        _receipts.Written.Should().HaveCount(3).And.OnlyContain(r => r.Decision == ReceiptDecision.Deny);
    }

    [Fact]
    public async Task Request_WhenTheReceiptIsNotWritten_DoesNotReachTheApplication()
    {
        _receipts.Fail = true;
        var reached = false;

        var context = await SendAsync(
            Pipeline(app: _ =>
            {
                reached = true;
                return Task.CompletedTask;
            }),
            Request($"Bearer {Mint()}"));

        context.Response.StatusCode.Should().Be(503);
        reached.Should().BeFalse();
    }

    [Fact]
    public async Task DpopBoundToken_IsAcceptedOnlyWithItsProof()
    {
        var pipeline = Pipeline();
        var token = Mint(o => o.SenderConstraint = DpopBinding);
        async Task<int> SendWith(string scheme, params string[] proofs)
        {
            var context = Request($"{scheme} {token}");
            if (proofs.Length > 0)
            {
                context.Request.Headers["DPoP"] = proofs;
            }

            return (await SendAsync(pipeline, context)).Response.StatusCode;
        }

        (await SendWith("Bearer")).Should().Be(401);
        (await SendWith("Bearer", Proof(token))).Should().Be(401);
        (await SendWith("DPoP")).Should().Be(401);
        (await SendWith("DPoP", Proof(token), Proof(token))).Should().Be(401);
        (await SendWith("DPoP", Proof(token, "POST"))).Should().Be(401);
        (await SendWith("DPoP", Proof(token, uri: "https://api.example.com/orders/2"))).Should().Be(401);
        (await SendWith("DPoP", Proof("other"))).Should().Be(401);
        (await SendWith("DPoP", Proof(token))).Should().Be(204);
    }

    [Fact]
    public async Task DpopProof_IsCheckedAgainstThePublicOrigin()
    {
        var pipeline = Pipeline(o => o.PublicOrigin = "https://public.example.com");
        var token = Mint(o => o.SenderConstraint = DpopBinding);
        var context = Request($"DPoP {token}");
        context.Request.Headers["DPoP"] = Proof(token, uri: "https://public.example.com/orders/1");

        (await SendAsync(pipeline, context)).Response.StatusCode.Should().Be(204);
    }

    [Fact]
    public async Task RequestBinding_CoversTheUrlAndTheBody()
    {
        const string body = """{"id":1}""";
        string BoundToken() => Mint(o => o.RequestBinding = new RequestBinding
        {
            Method = "POST",
            Uri = "https://api.example.com/orders/1?expand=lines",
            BodyHash = RequestBinding.ComputeHash(Encoding.UTF8.GetBytes(body))
        });
        string? received = null;
        var pipeline = Pipeline(o => o.RequireRequestBinding = true, app: async context =>
            received = await new StreamReader(context.Request.Body).ReadToEndAsync());

        (await SendAsync(pipeline, Request($"Bearer {BoundToken()}", "POST", body))).Response.StatusCode.Should().Be(200);
        received.Should().Be(body, "the application can still read the body");
        (await SendAsync(pipeline, Request($"Bearer {BoundToken()}", "POST", """{"id":2}"""))).Response.StatusCode.Should().NotBe(200);
        (await SendAsync(pipeline, Request($"Bearer {BoundToken()}", "PUT", body))).Response.StatusCode.Should().NotBe(200);
        (await SendAsync(pipeline, Request($"Bearer {Mint()}", "POST", body))).Response.StatusCode.Should().NotBe(200);
    }

    [Fact]
    public async Task Request_WithABodyAboveTheVerificationLimit_IsRejected()
    {
        var token = Mint(o => o.Capability.Limits = new CapabilityLimits { MaxPayloadBytes = 1000 });

        var context = await SendAsync(
            Pipeline(o => o.MaxVerifiedBodyBytes = 10), Request($"Bearer {token}", "POST", new string('a', 11)));

        context.Response.StatusCode.Should().Be(413);
    }

    [Fact]
    public async Task ConfigurePolicyRequest_AddsTheUser()
    {
        var policy = new CapturingEngine();
        await SendAsync(
            Pipeline(o => o.ConfigurePolicyRequest = (http, request) => request.UserId = http.Request.Method, policy),
            Request($"Bearer {Mint()}"));

        policy.Request!.UserId.Should().Be("GET");
        policy.Request.AgentId.Should().Be(Agent);
    }

    [Fact]
    public async Task AddAgentTrustVerification_WithoutAPolicy_DeniesEveryRequest()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAgentTrustVerification(o =>
        {
            o.Audience = Audience;
            o.TrustedIssuers = new Dictionary<string, SecurityKey> { [Agent] = _issuerKey };
        });
        var builder = new ApplicationBuilder(services.BuildServiceProvider());
        builder.UseAgentTrustVerification();

        (await SendAsync(builder.Build(), Request($"Bearer {Mint()}"))).Response.StatusCode.Should().Be(403);
    }

    public static TheoryData<Action<AgentTrustVerificationOptions>> UnusableOptions =>
    [
        o => o.Audience = "",
        o => o.TrustedIssuers = new Dictionary<string, SecurityKey>(),
        o => o.RequireToolManifestBinding = true,
        o => o.SecurityMode = AgentTrustSecurityMode.Regulated,
        o => o.MaxTokenLifetime = TimeSpan.Zero,
        o => o.PublicOrigin = "api.example.com",
        o => o.PublicOrigin = "https://api.example.com/path"
    ];

    [Theory]
    [MemberData(nameof(UnusableOptions))]
    public void UseAgentTrustVerification_WithUnusableOptions_Throws(Action<AgentTrustVerificationOptions> configure)
    {
        var act = () => Pipeline(configure);

        act.Should().Throw<OptionsValidationException>();
    }

    [Theory]
    [InlineData("orders", "Read", null, null)]
    [InlineData("Orders", "Read", null, 403)]
    [InlineData("orders", "Write", null, 403)]
    [InlineData("orders", "Read", "orders/2", 403)]
    [InlineData("orders", "Read", "orders/1", null)]
    public async Task RequireCapability_ComparesExactly(string tool, string action, string? resource, int? status)
    {
        var context = await SendAsync(Pipeline(), Request($"Bearer {Mint(o => o.Capability.Resource = "orders/1")}"));

        Authorize(context, new RequireCapabilityAttribute(tool, action) { Resource = resource }).Should().Be(status);
        Authorize(Request(null), new RequireCapabilityAttribute(tool, action)).Should().Be(401);
    }

    private static int? Authorize(HttpContext http, RequireCapabilityAttribute attribute)
    {
        var filter = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), []);
        attribute.OnAuthorization(filter);
        return (filter.Result as StatusCodeResult)?.StatusCode;
    }

    private sealed class Recorder : IReceiptWriter
    {
        public List<AuditReceipt> Written { get; } = [];

        public bool Fail
        {
            get; set;
        }

        public Task WriteAsync(AuditReceipt receipt, CancellationToken cancellationToken = default)
        {
            Written.Add(receipt);
            return Fail ? throw new IOException() : Task.CompletedTask;
        }
    }

    private sealed class BrokenEngine : IPolicyEngine
    {
        public Task<PolicyDecision> EvaluateAsync(PolicyRequest request, CancellationToken cancellationToken = default)
            => throw new HttpRequestException();
    }

    private sealed class CapturingEngine : IPolicyEngine
    {
        public PolicyRequest? Request
        {
            get; private set;
        }

        public Task<PolicyDecision> EvaluateAsync(PolicyRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(PolicyDecision.Permit());
        }
    }
}
