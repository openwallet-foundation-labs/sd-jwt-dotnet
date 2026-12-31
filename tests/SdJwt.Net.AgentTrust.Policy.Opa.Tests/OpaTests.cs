using FluentAssertions;
using SdJwt.Net.AgentTrust.Policy;
using SdJwt.Net.AgentTrust.Policy.Opa;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Net;
using System.Text.Json;
using Xunit;

namespace SdJwt.Net.AgentTrust.Policy.Opa.Tests;

public class OpaOptionsTests
{
    [Fact]
    public void Defaults_ShouldHaveExpectedValues()
    {
        var options = new OpaOptions();

        options.BaseUrl.Should().Be("http://localhost:8181");
        options.PolicyPath.Should().Be("/v1/data/agenttrust/allow");
        options.Timeout.Should().Be(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Properties_ShouldBeConfigurable()
    {
        var options = new OpaOptions
        {
            BaseUrl = "https://opa:8181",
            PolicyPath = "/v1/data/custom/policy",
            Timeout = TimeSpan.FromSeconds(10)
        };

        options.BaseUrl.Should().Be("https://opa:8181");
        options.PolicyPath.Should().Be("/v1/data/custom/policy");
        options.Timeout.Should().Be(TimeSpan.FromSeconds(10));
    }
}

public class OpaServiceExtensionsTests
{
    [Fact]
    public void AddAgentTrustOpaPolicy_RegistersRequiredServices()
    {
        var services = new ServiceCollection();
        services.AddAgentTrustOpaPolicy(opt =>
        {
            opt.BaseUrl = "https://opa:8181";
        });

        var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<OpaOptions>>();
        options.Value.BaseUrl.Should().Be("https://opa:8181");

        var engine = provider.GetService<IPolicyEngine>();
        engine.Should().NotBeNull();
        engine.Should().BeOfType<OpaHttpPolicyEngine>();
    }
}

public class OpaTransportTests
{
    [Theory]
    [InlineData("http://opa:8181", false, false)]
    [InlineData("http://opa:8181", true, true)]
    [InlineData("http://localhost:8181", false, true)]
    [InlineData("https://opa:8181", false, true)]
    public void Options_RequireHttpsExceptOnLoopback(string url, bool allowInsecure, bool valid)
    {
        var services = new ServiceCollection();
        services.AddAgentTrustOpaPolicy(o =>
        {
            o.BaseUrl = url;
            o.AllowInsecureHttp = allowInsecure;
        });
        var act = () => services.BuildServiceProvider().GetRequiredService<IOptions<OpaOptions>>().Value;

        if (valid)
        {
            act.Should().NotThrow();
        }
        else
        {
            act.Should().Throw<OptionsValidationException>();
        }
    }
}

public class OpaHttpPolicyEngineTests
{
    [Fact]
    public async Task EvaluateAsync_WithNullRequest_ThrowsArgumentNullException()
    {
        var services = new ServiceCollection();
        services.AddAgentTrustOpaPolicy(opt =>
        {
            opt.BaseUrl = "https://opa:8181";
        });
        var provider = services.BuildServiceProvider();
        var engine = provider.GetRequiredService<IPolicyEngine>();

        var act = async () => await engine.EvaluateAsync(null!);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    private static readonly PolicyRequest Request = new()
    {
        AgentId = "agent://test",
        UserId = "user-1",
        Tool = "Weather",
        Action = "Read",
        DelegationChain = new DelegationChain { DelegatedBy = "agent://parent", Depth = 1, MaxDepth = 2 }
    };

    private static IPolicyEngine Engine(HttpMessageHandler handler, TimeSpan? timeout = null)
    {
        var services = new ServiceCollection();
        services.AddAgentTrustOpaPolicy(opt =>
        {
            opt.BaseUrl = "https://opa:8181";
            opt.Timeout = timeout ?? opt.Timeout;
        });
        services.AddHttpClient(OpaHttpPolicyEngine.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider().GetRequiredService<IPolicyEngine>();
    }

    private static Task<PolicyDecision> EvaluateAsync(string body, HttpStatusCode status = HttpStatusCode.OK)
        => Engine(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) })))
            .EvaluateAsync(Request);

    [Theory]
    [InlineData("""{"result":true}""", true, null)]
    [InlineData("""{"result":false}""", false, "opa_denied")]
    [InlineData("""{"result":{"allow":true}}""", true, null)]
    [InlineData("""{"result":{"allow":false,"denialCode":"after_hours"}}""", false, "after_hours")]
    [InlineData("{}", false, "opa_undefined")]
    [InlineData("""{"result":{}}""", false, "policy_engine_error")]
    [InlineData("""{"result":"true"}""", false, "policy_engine_error")]
    [InlineData("""{"result":{"allow":"true"}}""", false, "policy_engine_error")]
    [InlineData("""{"result":{"allow":true,"constraints":{"maxLifetime":5}}}""", false, "policy_engine_error")]
    [InlineData("""{"result":{"allow":true,"obligations":[{"requireProof":true}]}}""", false, "policy_engine_error")]
    [InlineData("""{"result":{"allow":true,"constraint":{"limits":{"maxResults":5}}}}""", false, "policy_engine_error")]
    [InlineData("""{"result":{"allow":true,"obligation":[]}}""", false, "policy_engine_error")]
    [InlineData("""{"result":{"allow":false,"note":"x"}}""", false, "opa_denied")]
    [InlineData("not json", false, "policy_engine_error")]
    public async Task EvaluateAsync_ReadsTheResult(string body, bool permitted, string? code)
    {
        var decision = await EvaluateAsync(body);

        decision.IsPermitted.Should().Be(permitted);
        decision.DenialCode.Should().Be(code);
    }

    [Fact]
    public async Task EvaluateAsync_ReadsConstraintsAndObligations()
    {
        var decision = await EvaluateAsync("""
            {
              "decision_id": "d-1",
              "result": {
                "allow": true,
                "policyId": "p-1",
                "constraints": { "maxTokenLifetime": "00:00:30", "limits": { "maxResults": 5 }, "requiredDisclosures": ["ctx.workflowId"] },
                "obligations": [ { "requireProofOfPossession": true } ]
              }
            }
            """);

        decision.IsPermitted.Should().BeTrue();
        decision.DecisionId.Should().Be("d-1");
        decision.PolicyId.Should().Be("p-1");
        decision.Constraints!.MaxTokenLifetime.Should().Be(TimeSpan.FromSeconds(30));
        decision.Constraints.Limits!.MaxResults.Should().Be(5);
        decision.Constraints.RequiredDisclosures.Should().Equal("ctx.workflowId");
        decision.Obligations.Should().ContainSingle(o => o.RequireProofOfPossession);
    }

    [Fact]
    public async Task EvaluateAsync_SendsTheRequestAsInput()
    {
        string? path = null;
        string? sent = null;
        await Engine(new Handler(async (request, ct) =>
        {
            path = request.RequestUri!.AbsolutePath;
            sent = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage { Content = new StringContent("{}") };
        })).EvaluateAsync(Request);

        path.Should().Be("/v1/data/agenttrust/allow");
        var input = JsonDocument.Parse(sent!).RootElement.GetProperty("input");
        input.GetProperty("agentId").GetString().Should().Be("agent://test");
        input.GetProperty("userId").GetString().Should().Be("user-1");
        input.GetProperty("delegatedBy").GetString().Should().Be("agent://parent");
        input.GetProperty("delegationDepth").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task EvaluateAsync_WhenOpaFails_Denies()
    {
        (await EvaluateAsync("""{"result":true}""", HttpStatusCode.InternalServerError)).IsPermitted.Should().BeFalse();
        var unreachable = await Engine(new Handler((_, _) => throw new HttpRequestException())).EvaluateAsync(Request);
        unreachable.DenialCode.Should().Be("policy_engine_error");
        var slow = await Engine(new Handler(Never), TimeSpan.FromMilliseconds(50)).EvaluateAsync(Request);
        slow.DenialCode.Should().Be("policy_engine_error");
    }

    [Fact]
    public async Task EvaluateAsync_WhenTheCallerCancels_Throws()
    {
        using var cancelled = new CancellationTokenSource(50);
        var act = () => Engine(new Handler(Never)).EvaluateAsync(Request, cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private static async Task<HttpResponseMessage> Never(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return new HttpResponseMessage();
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }
}
