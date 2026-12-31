using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using System.Security.Cryptography;
using Xunit;

namespace SdJwt.Net.AgentTrust.Policy.Tests;

public class PolicyMatchingTests
{
    private static async Task<bool> PermitsAsync(PolicyBuilder builder, PolicyRequest request)
        => (await new DefaultPolicyEngine(builder.Build()).EvaluateAsync(request)).IsPermitted;

    private static PolicyRequest Request(string agent = "agent://a", string tool = "crm", string action = "Read") => new()
    {
        AgentId = agent,
        Tool = tool,
        Action = action
    };

    [Theory]
    [InlineData("Delete\n")]
    [InlineData("Delete")]
    [InlineData("DELETE")]
    [InlineData("*")]
    public async Task EvaluateAsync_WithVariantsOfADeniedAction_Denies(string action)
    {
        var builder = new PolicyBuilder().Allow("*", "*", "*").Deny("*", "crm", "Delete*");

        (await PermitsAsync(builder, Request(action: action))).Should().BeFalse();
    }

    [Theory]
    [InlineData("crm", "Read", true)]
    [InlineData("CRM", "Read", false)]
    [InlineData("crm\n", "Read", false)]
    [InlineData("crm", "*", false)]
    public async Task EvaluateAsync_WithExactAllowRule_PermitsOnlyThatValue(string tool, string action, bool permitted)
    {
        (await PermitsAsync(new PolicyBuilder().Allow("agent://*", "crm", "Read"), Request(tool: tool, action: action)))
            .Should().Be(permitted);
    }

    [Theory]
    [InlineData("a*c*e", "abcde", true)]
    [InlineData("a*c*e", "abcdef", false)]
    [InlineData("**", "", true)]
    [InlineData("*b", "ab", true)]
    [InlineData("*ab", "aab", true)]
    [InlineData("a", "", false)]
    public async Task EvaluateAsync_WithWildcards_MatchesWholeValue(string pattern, string value, bool permitted)
    {
        (await PermitsAsync(new PolicyBuilder().Allow("*", pattern, "*"), Request(tool: value))).Should().Be(permitted);
    }

    [Theory]
    [InlineData("public/1", true)]
    [InlineData("secret/1", false)]
    [InlineData("secret/", false)]
    [InlineData(null, false)]
    public async Task EvaluateAsync_WithDeniedResource_DeniesRequestsThatIncludeIt(string? resource, bool permitted)
    {
        var engine = new DefaultPolicyEngine(
        [
            new PolicyRule { AgentPattern = "*", ToolPattern = "*", ActionPattern = "*", Effect = PolicyEffect.Allow },
            new PolicyRule
            {
                AgentPattern = "*", ToolPattern = "*", ActionPattern = "*", ResourcePattern = "secret/1",
                Effect = PolicyEffect.Deny, Priority = 1
            }
        ]);

        (await engine.EvaluateAsync(Request() with
        {
            Resource = resource
        })).IsPermitted.Should().Be(permitted);
    }

    [Theory]
    [InlineData("customers/1", true)]
    [InlineData("customers/", true)]
    [InlineData("customers/../admin", false)]
    [InlineData("customers/%2e%2E/admin", false)]
    [InlineData("customers/..\\admin", false)]
    public async Task EvaluateAsync_WithResourcePattern_DoesNotAllowTraversal(string resource, bool permitted)
    {
        var engine = new DefaultPolicyEngine(
        [
            new PolicyRule
            {
                AgentPattern = "*", ToolPattern = "*", ActionPattern = "*", ResourcePattern = "customers/*",
                Effect = PolicyEffect.Allow
            }
        ]);

        (await engine.EvaluateAsync(Request() with
        {
            Resource = resource
        })).IsPermitted.Should().Be(permitted);
    }

    public static TheoryData<PolicyRule> IncompleteRules =>
    [
        new PolicyRule { ToolPattern = "*", ActionPattern = "*", Effect = PolicyEffect.Deny },
        new PolicyRule { AgentPattern = "*", ActionPattern = "*", Effect = PolicyEffect.Deny },
        new PolicyRule { AgentPattern = "*", ToolPattern = "*", Effect = PolicyEffect.Deny },
        new PolicyRule { AgentPattern = "*", ToolPattern = "*", ActionPattern = "*" }
    ];

    [Theory]
    [MemberData(nameof(IncompleteRules))]
    public void Constructor_WithIncompleteRule_Throws(PolicyRule rule)
    {
        var act = () => new DefaultPolicyEngine([rule]);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task AllowDelegation_AppliesOnlyToThatDelegatorDepthAndAction()
    {
        var builder = new PolicyBuilder()
            .Allow("agent://b", "crm", "Write")
            .AllowDelegation("agent://a", "agent://b", 1, c => c.AllowAction("Read"));
        PolicyRequest Delegated(string from, string action, int depth = 1) => Request("agent://b", action: action) with
        {
            DelegationChain = new DelegationChain { DelegatedBy = from, Depth = depth, MaxDepth = 3 }
        };

        (await PermitsAsync(builder, Delegated("agent://a", "Read"))).Should().BeTrue();
        (await PermitsAsync(builder, Delegated("agent://c", "Read"))).Should().BeFalse("another agent delegated it");
        (await PermitsAsync(builder, Delegated("agent://a", "Read", 2))).Should().BeFalse("it is too deep");
        (await PermitsAsync(builder, Delegated("agent://a", "Write"))).Should().BeFalse("the action was not delegated");
        (await PermitsAsync(builder, Request("agent://b", action: "Read"))).Should().BeFalse("nothing was delegated");
        (await PermitsAsync(builder, Request("agent://b", action: "Write"))).Should().BeTrue("the agent has its own rule");
    }

    [Fact]
    public async Task EvaluateAsync_NamesTheRuleAndTheDecision()
    {
        var decision = await new DefaultPolicyEngine(new PolicyBuilder().Allow("*", "crm", "Read").Build()).EvaluateAsync(Request());

        decision.PolicyId.Should().Be("allow:*:crm:Read");
        decision.DecisionId.Should().NotBeNullOrEmpty();
    }
}

public class PolicyEnforcedPipelineTests
{
    private const string Agent = "agent://a";
    private const string Audience = "https://tool.example.com";

    private readonly ECDsaSecurityKey _key = new(ECDsa.Create(ECCurve.NamedCurves.nistP256));
    private readonly MemoryNonceStore _store = new();
    private readonly RecordingWriter _receipts = new();

    private CapabilityTokenIssuer Issuer => new(_key, SecurityAlgorithms.EcdsaSha256, _store);

    private static CapabilityTokenOptions Options() => new()
    {
        Issuer = Agent,
        Audience = Audience,
        Capability = new CapabilityClaim
        {
            Tool = "crm",
            Action = "Read",
            Limits = new CapabilityLimits { MaxResults = 50 }
        },
        Context = new CapabilityContext { CorrelationId = "corr" }
    };

    private AgentTrustVerificationContext Context => new()
    {
        ExpectedAudience = Audience,
        TrustedIssuers = new Dictionary<string, SecurityKey> { [Agent] = _key }
    };

    private Task<CapabilityVerificationResult> VerifyAsync(string token, Func<PolicyDecision> decide, IReceiptWriter? writer = null)
        => new PolicyEnforcedVerifier(new CapabilityTokenVerifier(_store), new Engine(decide), writer ?? _receipts)
            .VerifyAsync(token, Context);

    private Task<CapabilityTokenResult> MintAsync(Func<PolicyDecision> decide, CapabilityTokenOptions? options = null)
        => new PolicyEnforcedMinter(new Engine(decide), _receipts).MintAsync(Issuer, options ?? Options());

    private static PolicyDecision WithObligation(PolicyObligation obligation)
    {
        var decision = PolicyDecision.Permit();
        decision.Obligations = [obligation];
        return decision;
    }

    public static TheoryData<string, Func<PolicyDecision>> Refusals => new()
    {
        { "policy_engine_error", () => throw new TimeoutException() },
        { "policy_denied", () => null! },
        { "approval_required", () => new PolicyDecision { IsPermitted = true, Effect = DecisionEffect.RequireApproval } },
        { "step_up_required", () => new PolicyDecision { IsPermitted = true, Effect = DecisionEffect.StepUpRequired } },
        { "policy_denied", () => new PolicyDecision { IsPermitted = false, Effect = DecisionEffect.Permit } },
        { "approval_required", () => WithObligation(new PolicyObligation { RequireApproval = true }) },
        { "proof_of_possession_required", () => WithObligation(new PolicyObligation { RequireProofOfPossession = true }) },
        { "request_binding_required", () => WithObligation(new PolicyObligation { RequireRequestBinding = true }) },
        { "tool_manifest_required", () => WithObligation(new PolicyObligation { RequireToolManifestBinding = true }) },
        { "disclosure_required", () => WithObligation(new PolicyObligation { RequiredDisclosures = ["ctx.workflowId"] }) },
        { "disclosure_required", () => PolicyDecision.Permit(new PolicyConstraints { RequiredDisclosures = ["cap.unknown"] }) }
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Pipeline_WithoutAClearPermit_DeniesBothSides(string code, Func<PolicyDecision> decide)
    {
        var act = () => MintAsync(decide);
        (await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>()).Which.ErrorCode.Should().Be(code);

        var token = Issuer.Mint(Options()).Token;
        var result = await VerifyAsync(token, decide);
        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be(code);
        result.FailureKind.Should().Be(code == "policy_engine_error"
            ? CapabilityFailureKind.Unavailable
            : CapabilityFailureKind.InsufficientScope);

        _receipts.Written.Should().HaveCount(2).And.OnlyContain(r => r.Decision == ReceiptDecision.Deny && r.Tool == "crm");
        (await VerifyAsync(token, () => PolicyDecision.Permit())).IsValid.Should().BeTrue("a denial does not use up the token");
    }

    [Fact]
    public async Task Obligations_AreNotMetByIncompleteBindings()
    {
        static PolicyDecision Binding() => WithObligation(new PolicyObligation { RequireRequestBinding = true });
        static PolicyDecision Manifest() => WithObligation(new PolicyObligation { RequireToolManifestBinding = true });
        var options = Options();
        options.RequestBinding = new RequestBinding { Method = "tools/call", Uri = Audience, McpToolId = "crm" };
        var act = () => MintAsync(Binding, options);
        (await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>()).Which.ErrorCode.Should().Be("request_binding_required");

        Task<CapabilityVerificationResult> Verify(string token, Func<PolicyDecision> decide) => new PolicyEnforcedVerifier(
            new CapabilityTokenVerifier(_store), new Engine(decide), _receipts).VerifyAsync(token, Context with
            {
                McpCall = new McpCallBinding { ToolName = "crm", ArgumentsHash = RequestBinding.ComputeArgumentsHash(null) },
                ToolManifestHashes = new Dictionary<string, string> { ["crm"] = "hash" }
            });
        (await Verify(Issuer.Mint(options).Token, Binding)).ErrorCode.Should().Be("request_binding_required");
        (await Verify(Issuer.Mint(Options()).Token, Manifest)).ErrorCode.Should().Be("tool_manifest_required");

        options.RequestBinding = RequestBinding.ForMcpToolCall(Audience, "crm", null);
        options.Capability.ToolManifestHash = "hash";
        (await Verify((await MintAsync(Binding, options)).Token, Binding)).IsValid.Should().BeTrue();
        (await Verify(Issuer.Mint(options).Token, Manifest)).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task MintAsync_LowersLifetimeAndLimitsToThePolicy()
    {
        var minted = await MintAsync(() => PolicyDecision.Permit(new PolicyConstraints
        {
            MaxTokenLifetime = TimeSpan.FromSeconds(10),
            Limits = new CapabilityLimits { MaxResults = 100, MaxPayloadBytes = 5 }
        }));
        var result = await new CapabilityTokenVerifier(_store).VerifyAsync(minted.Token, Context);

        (result.ExpiresAt - result.IssuedAt).Should().Be(TimeSpan.FromSeconds(10));
        result.Capability!.Limits.Should().Be(new CapabilityLimits { MaxResults = 50, MaxPayloadBytes = 5 });
        _receipts.Written.Should().ContainSingle(r => r.Decision == ReceiptDecision.Allow && r.TokenId == minted.TokenId);
    }

    [Fact]
    public async Task VerifyAsync_WithPolicyLimits_ReturnsTheLowerOfBoth()
    {
        var result = await VerifyAsync(Issuer.Mint(Options()).Token, () => PolicyDecision.Permit(new PolicyConstraints
        {
            Limits = new CapabilityLimits { MaxResults = 5 }
        }));

        result.Capability!.Limits!.MaxResults.Should().Be(5);
    }

    [Fact]
    public async Task VerifyAsync_WithLifetimeAboveThePolicy_IsRejected()
    {
        var result = await VerifyAsync(Issuer.Mint(Options()).Token, () => PolicyDecision.Permit(new PolicyConstraints
        {
            MaxTokenLifetime = TimeSpan.FromSeconds(10)
        }));

        result.ErrorCode.Should().Be("policy_lifetime_exceeded");
    }

    [Fact]
    public async Task VerifyAsync_WhenTheReceiptCannotBeWritten_FailsClosed()
    {
        var result = await VerifyAsync(Issuer.Mint(Options()).Token, () => PolicyDecision.Permit(), new FailingWriter());

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be("receipt_unavailable");
    }

    [Fact]
    public async Task VerifyAsync_WithInvalidToken_WritesADenialReceipt()
    {
        await VerifyAsync("not-a-token", () => PolicyDecision.Permit());

        _receipts.Written.Should().ContainSingle(r => r.Decision == ReceiptDecision.Deny);
    }

    private sealed class Engine(Func<PolicyDecision> decide) : IPolicyEngine
    {
        public Task<PolicyDecision> EvaluateAsync(PolicyRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(decide());
    }

    private sealed class RecordingWriter : IReceiptWriter
    {
        public List<AuditReceipt> Written { get; } = [];

        public Task WriteAsync(AuditReceipt receipt, CancellationToken cancellationToken = default)
        {
            Written.Add(receipt);
            return Task.CompletedTask;
        }
    }

    private sealed class FailingWriter : IReceiptWriter
    {
        public Task WriteAsync(AuditReceipt receipt, CancellationToken cancellationToken = default) => throw new IOException();
    }
}
