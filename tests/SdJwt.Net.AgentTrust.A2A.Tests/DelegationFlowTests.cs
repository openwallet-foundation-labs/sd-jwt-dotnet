using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;
using System.Security.Cryptography;
using Xunit;

namespace SdJwt.Net.AgentTrust.A2A.Tests;

/// <summary>
/// A user agent grants authority to a coordinator, which delegates to a worker, which calls a tool.
/// </summary>
public class DelegationFlowTests
{
    private const string User = "agent://user";
    private const string Coordinator = "agent://coordinator";
    private const string Worker = "agent://worker";
    private const string Tool = "https://tool.example.com";

    private static readonly string Certificate = RequestBinding.ComputeHash([1, 2, 3]);

    private readonly Dictionary<string, SecurityKey> _keys = new[] { User, Coordinator, Worker }
        .ToDictionary(a => a, _ => (SecurityKey)new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256)));

    private readonly MemoryNonceStore _nonceStore = new();

    private DelegationChainValidator Validator => new(new CapabilityTokenVerifier(_nonceStore), 3);

    private CapabilityTokenIssuer IssuerFor(string agent) => new(_keys[agent], SecurityAlgorithms.EcdsaSha256, _nonceStore);

    private string Root(Action<CapabilityTokenOptions>? configure = null)
    {
        var options = new CapabilityTokenOptions
        {
            Issuer = User,
            Audience = Coordinator,
            Capability = new CapabilityClaim { Tool = "crm", Action = "Read", Resource = "customers/" },
            Context = new CapabilityContext { CorrelationId = "corr", TenantId = "tenant-1" }
        };
        configure?.Invoke(options);
        return IssuerFor(User).Mint(options).Token;
    }

    private async Task<string> DelegateAsync(
        string agent, string audience, string[] parents, Action<A2ADelegationOptions>? configure = null, IPolicyEngine? policy = null)
    {
        var options = new A2ADelegationOptions
        {
            ParentTokens = parents,
            TrustedIssuers = _keys,
            Issuer = agent,
            Audience = audience,
            Capability = new CapabilityClaim { Tool = "crm", Action = "Read", Resource = "customers/1" },
            Context = new CapabilityContext { CorrelationId = "corr" }
        };
        configure?.Invoke(options);
        var issuer = new A2ADelegationIssuer(IssuerFor(agent), policy ?? AllowAll, Validator);
        return (await issuer.DelegateAsync(options)).Token;
    }

    private static IPolicyEngine AllowAll => new DefaultPolicyEngine(new PolicyBuilder().Allow("*", "*", "*").Build());

    /// <summary>
    /// Mints a child without the checks of the delegation issuer, as a dishonest agent would.
    /// </summary>
    private string Forge(string agent, string audience, string parent, string parentId, Action<CapabilityTokenOptions>? configure = null)
    {
        var options = new CapabilityTokenOptions
        {
            Issuer = agent,
            Audience = audience,
            Capability = new CapabilityClaim { Tool = "crm", Action = "Read", Resource = "customers/1" },
            Context = new CapabilityContext { CorrelationId = "corr", TenantId = "tenant-1" },
            Lifetime = TimeSpan.FromSeconds(30),
            Delegation = new DelegationBinding
            {
                ParentTokenId = parentId,
                ParentTokenHash = DelegationBinding.ComputeTokenHash(parent),
                Depth = 1,
                RootIssuer = User,
                DelegatedBy = User,
                DelegatedTo = agent
            }
        };
        configure?.Invoke(options);
        return IssuerFor(agent).Mint(options).Token;
    }

    private static string TokenId(string token)
        => new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(token[..token.IndexOf('~')]).Id;

    [Fact]
    public async Task ValidateChainAsync_WithThreeAgents_Succeeds()
    {
        var root = Root();
        var second = await DelegateAsync(Coordinator, Worker, [root], o => o.Capability.Resource = "customers/*");
        var third = await DelegateAsync(Worker, Tool, [root, second]);

        var result = await Validator.ValidateChainAsync([root, second, third], _keys, Tool);

        result.IsValid.Should().BeTrue(result.Error);
        result.Depth.Should().Be(2);
        result.RootIssuer.Should().Be(User);
        result.Verification!.Delegation!.DelegatedBy.Should().Be(Coordinator);
        result.Verification.Context!.TenantId.Should().Be("tenant-1");
    }

    [Fact]
    public async Task ValidateChainAsync_WhenReplayed_IsRejected()
    {
        var root = Root();
        string[] chain = [root, await DelegateAsync(Coordinator, Tool, [root])];

        (await Validator.ValidateChainAsync(chain, _keys, Tool)).IsValid.Should().BeTrue();
        (await Validator.ValidateChainAsync(chain, _keys, Tool)).ErrorCode.Should().Be("replay_detected");
    }

    [Fact]
    public async Task ValidateChainAsync_WithParentInvocationLimit_CountsAllChildren()
    {
        var root = Root(o => o.Capability.Limits = new CapabilityLimits { MaxInvocations = 1 });
        Task<string> Child() => DelegateAsync(
            Coordinator, Tool, [root], o => o.Capability.Limits = new CapabilityLimits { MaxInvocations = 1 });

        (await Validator.ValidateChainAsync([root, await Child()], _keys, Tool)).IsValid.Should().BeTrue();
        (await Validator.ValidateChainAsync([root, await Child()], _keys, Tool)).ErrorCode
            .Should().Be("invocation_limit_exceeded");
    }

    [Fact]
    public async Task ValidateChainAsync_WithReplayedChild_DoesNotUseUpTheParentLimit()
    {
        var limits = new CapabilityLimits { MaxInvocations = 2 };
        var root = Root(o => o.Capability.Limits = limits);
        Task<string> Child() => DelegateAsync(Coordinator, Tool, [root], o => o.Capability.Limits = limits);
        string[] first = [root, await Child()];

        (await Validator.ValidateChainAsync(first, _keys, Tool)).IsValid.Should().BeTrue();
        for (var i = 0; i < 3; i++)
        {
            (await Validator.ValidateChainAsync(first, _keys, Tool)).ErrorCode.Should().Be("replay_detected");
        }

        (await Validator.ValidateChainAsync([root, await Child()], _keys, Tool)).IsValid.Should().BeTrue();
        (await Validator.ValidateChainAsync([root, await Child()], _keys, Tool)).ErrorCode.Should().Be("invocation_limit_exceeded");
    }

    [Fact]
    public async Task ValidateChainAsync_WithTrustedRoots_RejectsAChainStartedByAnotherAgent()
    {
        var validator = new DelegationChainValidator(new CapabilityTokenVerifier(_nonceStore), trustedRoots: [User]);
        var root = Root();
        var own = Forge(Coordinator, Tool, root, TokenId(root), o => o.Delegation = null);

        (await validator.ValidateChainAsync([own], _keys, Tool)).ErrorCode.Should().Be("untrusted_root");
        (await validator.ValidateChainAsync([root, await DelegateAsync(Coordinator, Tool, [root])], _keys, Tool)).IsValid
            .Should().BeTrue();
        var strict = await Validator.ValidateChainAsync([own], new AgentTrustVerificationContext
        {
            ExpectedAudience = Tool,
            TrustedIssuers = _keys,
            SecurityMode = AgentTrustSecurityMode.Enterprise
        });
        strict.ErrorCode.Should().Be("trusted_roots_not_configured");
        strict.Verification!.FailureKind.Should().Be(CapabilityFailureKind.Configuration);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("eyJhbGciOiJkaXIiLCJlbmMiOiJBMTI4R0NNIn0.YQ.YQ.YQ.YQ~")]
    public async Task ValidateChainAsync_WithUnreadableLeaf_IsAnInvalidToken(string leaf)
    {
        foreach (var chain in new[] { new[] { leaf }, [Root(), leaf], [leaf, Root()] })
        {
            var result = await Validator.ValidateChainAsync(chain, _keys, Tool);

            result.IsValid.Should().BeFalse();
            result.Verification!.FailureKind.Should().Be(CapabilityFailureKind.InvalidToken);
        }
    }

    [Fact]
    public async Task DelegateAsync_WithSlowPolicy_DoesNotOutliveTheParent()
    {
        var root = Root(o => o.Lifetime = TimeSpan.FromSeconds(4));
        string[] chain = [root, await DelegateAsync(Coordinator, Tool, [root], policy: new SlowPolicy(TimeSpan.FromSeconds(1.5)))];
        (await Validator.ValidateChainAsync(chain, _keys, Tool)).IsValid.Should().BeTrue();

        var act = () => DelegateAsync(Coordinator, Tool, [root], policy: new SlowPolicy(TimeSpan.FromSeconds(3)));
        (await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>()).Which.ErrorCode.Should().Be("parent_expired");
        await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>("the parent is only valid within the clock tolerance");
    }

    [Fact]
    public async Task DelegateAsync_BeyondTheValidatorsDepth_IsDenied()
    {
        var validator = new DelegationChainValidator(new CapabilityTokenVerifier(_nonceStore), 1);
        var root = Root(o => o.Delegation = new DelegationBinding { MaxDepth = 5 });
        var second = await DelegateAsync(Coordinator, Worker, [root]);

        var act = () => new A2ADelegationIssuer(IssuerFor(Worker), AllowAll, validator).DelegateAsync(new A2ADelegationOptions
        {
            ParentTokens = [root, second],
            TrustedIssuers = _keys,
            Issuer = Worker,
            Audience = Tool,
            Capability = new CapabilityClaim { Tool = "crm", Action = "Read", Resource = "customers/1" },
            Context = new CapabilityContext { CorrelationId = "corr" }
        });

        (await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>()).Which.ErrorCode.Should().Be("attenuation_failed");
    }

    private sealed class SlowPolicy(TimeSpan delay) : IPolicyEngine
    {
        public async Task<PolicyDecision> EvaluateAsync(PolicyRequest request, CancellationToken cancellationToken = default)
        {
            await Task.Delay(delay, cancellationToken);
            return PolicyDecision.Permit();
        }
    }

    [Fact]
    public async Task ValidateChainAsync_WithUnrelatedParent_IsRejected()
    {
        var child = await DelegateAsync(Coordinator, Tool, [Root()]);

        (await Validator.ValidateChainAsync([Root(), child], _keys, Tool)).ErrorCode.Should().Be("invalid_delegation");
    }

    [Fact]
    public async Task ValidateChainAsync_WithBrokenLinkInTheMiddle_IsRejected()
    {
        var root = Root();
        var second = await DelegateAsync(Coordinator, Worker, [root]);
        var third = await DelegateAsync(Worker, Tool, [root, second]);

        (await Validator.ValidateChainAsync([Root(), second, third], _keys, Tool)).ErrorCode.Should().Be("invalid_delegation");
        (await Validator.ValidateChainAsync([second, third], _keys, Tool)).ErrorCode.Should().Be("delegation_chain_required");
    }

    public static TheoryData<string, Action<CapabilityTokenOptions>> WiderChildren => new()
    {
        { "action", o => o.Capability.Action = "Delete" },
        { "tool", o => o.Capability.Tool = "admin" },
        { "resource", o => o.Capability.Resource = "orders/1" },
        { "no resource", o => o.Capability.Resource = null },
        { "traversal", o => o.Capability.Resource = "customers/../orders" },
        { "encoded traversal", o => o.Capability.Resource = "customers/%2E%2e/orders" },
        { "no limit", o => o.Capability.Limits = null },
        { "higher limit", o => o.Capability.Limits = new CapabilityLimits { MaxResults = 11 } },
        { "tenant", o => o.Context.TenantId = "tenant-2" },
        { "no tenant", o => o.Context.TenantId = null },
        { "lifetime", o => o.Lifetime = TimeSpan.FromSeconds(120) },
        { "root", o => o.Delegation!.RootIssuer = Coordinator },
        { "delegator", o => o.Delegation!.DelegatedBy = Coordinator },
        { "depth", o => o.Delegation!.Depth = 2 },
        { "max depth", o => o.Delegation!.MaxDepth = 9 },
        { "tool id", o => o.Capability.ToolId = "admin" },
        { "no purpose", o => o.Capability.Purpose = null },
        { "no holder key", o => o.SenderConstraint = null },
        { "parent hash", o => o.Delegation!.ParentTokenHash = "other" }
    };

    [Theory]
    [MemberData(nameof(WiderChildren))]
    public async Task ValidateChainAsync_WithChildThatExceedsItsParent_IsRejected(string name, Action<CapabilityTokenOptions> widen)
    {
        var root = Root(o =>
        {
            o.Capability.Limits = new CapabilityLimits { MaxResults = 10 };
            o.Capability.Purpose = "support";
            o.SenderConstraint = SenderConstraint.Mtls(Certificate);
            o.Delegation = new DelegationBinding { MaxDepth = 3 };
        });
        string Child(Action<CapabilityTokenOptions>? change) => Forge(Coordinator, Tool, root, TokenId(root), o =>
        {
            o.Capability.Limits = new CapabilityLimits { MaxResults = 10 };
            o.Capability.Purpose = "support";
            o.SenderConstraint = SenderConstraint.Mtls(Certificate);
            change?.Invoke(o);
        });
        var context = new AgentTrustVerificationContext
        {
            ExpectedAudience = Tool,
            TrustedIssuers = _keys,
            ProofMaterial = new ProofMaterial { MtlsCertificateThumbprint = Certificate }
        };

        (await Validator.ValidateChainAsync([root, Child(null)], context)).IsValid.Should().BeTrue("the baseline is valid");
        (await Validator.ValidateChainAsync([root, Child(widen)], context)).ErrorCode.Should().Be("invalid_delegation", name);
    }

    [Fact]
    public async Task ValidateChainAsync_WithChildFromAnAgentTheParentWasNotIssuedTo_IsRejected()
    {
        var root = Root();
        var stolen = Forge(Worker, Tool, root, TokenId(root));

        (await Validator.ValidateChainAsync([root, stolen], _keys, Tool)).ErrorCode.Should().Be("invalid_audience");
    }

    [Fact]
    public async Task ValidateChainAsync_WithRestrictedDownstreamAudiences_RejectsOthers()
    {
        var root = Root(o => o.Delegation = new DelegationBinding { AllowedDownstreamAudiences = [Worker] });

        var act = () => DelegateAsync(Coordinator, Tool, [root]);
        (await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>()).Which.ErrorCode.Should().Be("attenuation_failed");
        (await DelegateAsync(Coordinator, Worker, [root])).Should().NotBeEmpty();
    }

    [Fact]
    public async Task ValidateChainAsync_AppliesTheContextToTheLastToken()
    {
        var root = Root();
        string[] chain = [root, await DelegateAsync(Coordinator, Tool, [root])];
        var context = new AgentTrustVerificationContext
        {
            ExpectedAudience = Tool,
            TrustedIssuers = _keys,
            ExpectedAction = "Delete"
        };

        (await Validator.ValidateChainAsync(chain, context)).ErrorCode.Should().Be("action_mismatch");
        (await Validator.ValidateChainAsync(chain, context with
        {
            ExpectedAction = "Read",
            Authorize = (_, _) => Task.FromResult(CapabilityVerificationResult.Failure("no", "host_denied"))
        })).ErrorCode.Should().Be("host_denied");
    }

    [Fact]
    public async Task DelegateAsync_WithoutParent_IsDenied()
    {
        var act = () => DelegateAsync(Coordinator, Tool, []);

        (await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>()).Which.ErrorCode.Should().Be("missing_parent_token");
    }

    [Theory]
    [InlineData("Delete", null, "attenuation_failed")]
    [InlineData("Read", "orders/1", "attenuation_failed")]
    public async Task DelegateAsync_WithWiderCapability_IsDenied(string action, string? resource, string error)
    {
        var act = () => DelegateAsync(Coordinator, Tool, [Root()], o =>
        {
            o.Capability.Action = action;
            o.Capability.Resource = resource ?? o.Capability.Resource;
        });

        (await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>()).Which.ErrorCode.Should().Be(error);
    }

    [Fact]
    public async Task DelegateAsync_AtMaximumDepth_IsDenied()
    {
        var root = Root(o => o.Delegation = new DelegationBinding { MaxDepth = 0 });
        var act = () => DelegateAsync(Coordinator, Tool, [root]);

        (await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>()).Which.ErrorCode.Should().Be("attenuation_failed");
    }

    [Fact]
    public async Task DelegateAsync_WithRequestBoundParent_IsDenied()
    {
        var root = Root(o => o.RequestBinding = new RequestBinding { Method = "GET", Uri = "https://a.example.com/" });
        var act = () => DelegateAsync(Coordinator, Tool, [root]);

        (await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>()).Which.ErrorCode.Should().Be("delegation_not_allowed");
    }

    [Fact]
    public async Task DelegateAsync_WithPolicyForAnotherDelegator_IsDenied()
    {
        var root = Root();
        IPolicyEngine Policy(string from) => new DefaultPolicyEngine(new PolicyBuilder()
            .AllowDelegation(from, Coordinator, 1, c => c.AllowAction("Read")).Build());

        (await DelegateAsync(Coordinator, Tool, [root], policy: Policy(User))).Should().NotBeEmpty();
        var act = () => DelegateAsync(Coordinator, Tool, [root], policy: Policy("agent://other"));
        await act.Should().ThrowAsync<AgentTrustPolicyDeniedException>();
    }
}
