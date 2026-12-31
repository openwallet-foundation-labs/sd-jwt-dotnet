using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace SdJwt.Net.AgentTrust.Mcp.Tests;

public class McpTrustFlowTests
{
    private const string Agent = "agent://alpha";
    private const string Audience = "https://mcp.example.com";

    private readonly ECDsaSecurityKey _key = new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    private McpClientTrustInterceptor Client(Action<McpClientTrustOptions>? configure = null, IPolicyEngine? policy = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new CapabilityTokenIssuer(_key, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore()));
        services.AddSingleton(policy ?? AllowAll);
        services.AddMcpClientTrust(o =>
        {
            o.AgentId = Agent;
            o.ToolAudienceMapping = new Dictionary<string, string> { ["query"] = Audience, ["unmapped"] = Audience };
            o.ToolActionMapping = new Dictionary<string, string> { ["query"] = "Read" };
            configure?.Invoke(o);
        });
        return services.BuildServiceProvider().GetRequiredService<McpClientTrustInterceptor>();
    }

    private McpServerTrustGuard Server(Action<McpServerTrustOptions>? configure = null, IPolicyEngine? policy = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(policy ?? AllowAll);
        services.AddMcpServerTrust(o =>
        {
            o.Audience = Audience;
            o.TrustedIssuers = new Dictionary<string, SecurityKey> { [Agent] = _key };
            configure?.Invoke(o);
        });
        return services.BuildServiceProvider().GetRequiredService<McpServerTrustGuard>();
    }

    private static IPolicyEngine AllowAll => new DefaultPolicyEngine(new PolicyBuilder().Allow("*", "*", "*").Build());

    private static McpToolCall Call(string? action = null, string? resource = null) => new()
    {
        ToolName = "query",
        Action = action,
        Resource = resource,
        Arguments = new Dictionary<string, object> { ["sql"] = "select 1", ["limit"] = 5 }
    };

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public async Task Flow_WithBoundArguments_AcceptsOnlyThoseArguments()
    {
        var client = Client(o => o.BindArguments = true);
        var server = Server(o => o.RequireRequestBinding = true);
        async Task<CapabilityVerificationResult> Send(string arguments) => await server.VerifyToolCallAsync(new McpToolCallRequest
        {
            ToolName = "query",
            Token = (await client.BeforeToolCallAsync(Call())).Token!,
            Arguments = Json(arguments)
        });

        (await Send("""{ "limit": 5, "sql": "select 1" }""")).IsValid.Should().BeTrue("member order does not matter");
        (await Send("""{ "limit": 5, "sql": "drop table x" }""")).ErrorCode.Should().Be("request_binding_mismatch");
        (await Send("{}")).ErrorCode.Should().Be("request_binding_mismatch");
        var token = (await client.BeforeToolCallAsync(Call())).Token!;
        (await server.VerifyToolCallAsync("query", token)).IsValid.Should().BeFalse("the arguments were not checked");
    }

    [Fact]
    public async Task Flow_ComparesToolActionAndResource()
    {
        var server = Server(o => o.ToolActionMapping = new Dictionary<string, string> { ["query"] = "Read" });
        async Task<string?> Send(McpToolCall call, string tool = "query", string? resource = null)
            => (await server.VerifyToolCallAsync(new McpToolCallRequest
            {
                ToolName = tool,
                Token = (await Client().BeforeToolCallAsync(call)).Token!,
                Resource = resource
            })).ErrorCode;

        (await Send(Call())).Should().BeNull();
        (await Send(Call(), "Query")).Should().Be("tool_mismatch");
        (await Send(Call("Delete"))).Should().Be("action_mismatch");
        (await Send(Call(resource: "db/sales/*"), resource: "db/sales/orders")).Should().BeNull();
        (await Send(Call(resource: "db/sales/*"), resource: "db/hr/people")).Should().Be("resource_mismatch");
        (await Send(Call(resource: "db/sales/*"), resource: "db/sales/../hr")).Should().Be("resource_mismatch");
        (await Send(Call(resource: "db/sales/*"))).Should().Be("resource_unknown", "the tool must say what it reads");
        (await Send(Call(resource: "*"))).Should().BeNull();
    }

    [Fact]
    public async Task Flow_WithManifestHash_RejectsAChangedTool()
    {
        var client = Client(o => o.ToolManifestHashes = new Dictionary<string, string> { ["query"] = "v1" });
        McpServerTrustGuard ServerWith(string hash) => Server(o =>
        {
            o.RequireToolManifestBinding = true;
            o.ToolManifestHashes = new Dictionary<string, string> { ["query"] = hash };
        });

        (await ServerWith("v1").VerifyToolCallAsync("query", (await client.BeforeToolCallAsync(Call())).Token!)).IsValid.Should().BeTrue();
        (await ServerWith("v2").VerifyToolCallAsync("query", (await client.BeforeToolCallAsync(Call())).Token!)).ErrorCode
            .Should().Be("manifest_hash_mismatch");
    }

    [Fact]
    public async Task Flow_WithPayloadLimit_MeasuresTheArguments()
    {
        var limited = new Permit(new PolicyConstraints { Limits = new CapabilityLimits { MaxPayloadBytes = 10 } });
        var client = Client(policy: limited);
        async Task<string?> Send(string arguments) => (await Server().VerifyToolCallAsync(new McpToolCallRequest
        {
            ToolName = "query",
            Token = (await client.BeforeToolCallAsync(Call())).Token!,
            Arguments = Json(arguments)
        })).ErrorCode;

        (await Send("""{"a":1}""")).Should().BeNull();
        (await Send("""{"a":123456789}""")).Should().Be("payload_too_large");
    }

    [Fact]
    public async Task BeforeToolCallAsync_WithoutAnAction_Fails()
    {
        var result = await Client().BeforeToolCallAsync(new McpToolCall { ToolName = "unmapped" });

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("action");
        (await Client().BeforeToolCallAsync(new McpToolCall { ToolName = "other", Action = "Read" })).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task BeforeToolCallAsync_WithArgumentsThatCannotBeBound_Fails()
    {
        var result = await Client(o => o.BindArguments = true).BeforeToolCallAsync(new McpToolCall
        {
            ToolName = "query",
            Arguments = new Dictionary<string, object> { ["id"] = 9007199254740993 }
        });

        result.IsSuccess.Should().BeFalse();
        result.Token.Should().BeNull();
    }

    [Fact]
    public async Task Flow_WithNullArguments_TreatsThemAsEmpty()
    {
        var call = Call() with
        {
            Arguments = null
        };
        var result = await Server(o => o.RequireRequestBinding = true).VerifyToolCallAsync(new McpToolCallRequest
        {
            ToolName = "query",
            Token = (await Client(o => o.BindArguments = true).BeforeToolCallAsync(call)).Token!,
            Arguments = Json("null")
        });

        result.IsValid.Should().BeTrue(result.Error);
        RequestBinding.ComputeArgumentsHash(Json("null")).Should().Be(RequestBinding.ComputeArgumentsHash(null));
    }

    [Fact]
    public void Registration_Twice_Throws()
    {
        var services = new ServiceCollection();
        services.AddMcpServerTrust(_ => { });
        var act = () => services.AddMcpServerTrust(_ => { });

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task BeforeToolCallAsync_WithPolicyDenial_ReturnsNoToken()
    {
        var result = await Client(policy: new DefaultPolicyEngine([])).BeforeToolCallAsync(Call());

        result.IsSuccess.Should().BeFalse();
        result.Token.Should().BeNull();
    }

    [Fact]
    public async Task Registration_WithoutAPolicy_DeniesEveryCall()
    {
        var services = new ServiceCollection();
        services.AddMcpServerTrust(o =>
        {
            o.Audience = Audience;
            o.TrustedIssuers = new Dictionary<string, SecurityKey> { [Agent] = _key };
        });
        var guard = services.BuildServiceProvider().GetRequiredService<McpServerTrustGuard>();

        (await guard.VerifyToolCallAsync("query", (await Client().BeforeToolCallAsync(Call())).Token!)).FailureKind
            .Should().Be(CapabilityFailureKind.InsufficientScope);
    }

    [Fact]
    public void Constructors_WithUnusableOptions_Throw()
    {
        ((Action)(() => Client(o => o.AgentId = ""))).Should().Throw<ArgumentException>();
        ((Action)(() => Server(o => o.Audience = ""))).Should().Throw<ArgumentException>();
        ((Action)(() => Server(o => o.SecurityMode = AgentTrustSecurityMode.Regulated))).Should().Throw<ArgumentException>();
    }

    private sealed class Permit(PolicyConstraints constraints) : IPolicyEngine
    {
        public Task<PolicyDecision> EvaluateAsync(PolicyRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(PolicyDecision.Permit(constraints));
    }
}
