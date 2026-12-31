using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using System.Text;
using Xunit;

namespace SdJwt.Net.AgentTrust.Core.Tests;

/// <summary>
/// Tests for the claim, context and result models.
/// </summary>
public class EnterpriseModelTests
{
    [Fact]
    public void RequestBinding_ComputeHash_WithPayload_ShouldReturnBase64Url()
    {
        var payload = Encoding.UTF8.GetBytes("hello world");
        var hash = RequestBinding.ComputeHash(payload);

        hash.Should().NotBeNullOrWhiteSpace();
        hash.Should().NotContain("+");
        hash.Should().NotContain("/");
        hash.Should().NotEndWith("=");
    }

    [Fact]
    public void RequestBinding_ComputeHash_WithNull_ShouldThrow()
    {
        var act = () => RequestBinding.ComputeHash(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void RequestBinding_ComputeJsonHash_WithObject_ShouldReturnHash()
    {
        var obj = new
        {
            name = "test",
            value = 42
        };
        var hash = RequestBinding.ComputeJsonHash(obj);

        hash.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void RequestBinding_ComputeJsonHash_WithNull_ShouldThrow()
    {
        var act = () => RequestBinding.ComputeJsonHash(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void RequestBinding_Properties_ShouldRoundTrip()
    {
        var binding = new RequestBinding
        {
            Method = "POST",
            Uri = "https://api.example.com/tools/call",
            BodyHash = "abc123",
            McpToolId = "crm.contacts",
            McpToolSchemaHash = "schema-hash",
            McpArgumentsHash = "args-hash",
            ContentType = "application/json",
            IdempotencyKey = "idem-key"
        };

        binding.Method.Should().Be("POST");
        binding.Uri.Should().Be("https://api.example.com/tools/call");
        binding.BodyHash.Should().Be("abc123");
        binding.McpToolId.Should().Be("crm.contacts");
        binding.ContentType.Should().Be("application/json");
        binding.IdempotencyKey.Should().Be("idem-key");
    }

    [Fact]
    public void DelegationBinding_Defaults_ShouldHaveMaxDepth3()
    {
        var binding = new DelegationBinding();

        binding.MaxDepth.Should().Be(3);
        binding.Depth.Should().Be(0);
        binding.ParentTokenId.Should().BeEmpty();
        binding.ParentTokenHash.Should().BeEmpty();
    }

    [Fact]
    public void DelegationBinding_Properties_ShouldRoundTrip()
    {
        var binding = new DelegationBinding
        {
            ParentTokenId = "parent-123",
            ParentTokenHash = "hash-abc",
            Depth = 1,
            MaxDepth = 5,
            AllowedDownstreamAudiences = new[] { "tool://a", "tool://b" },
            RootIssuer = "agent://root"
        };

        binding.ParentTokenId.Should().Be("parent-123");
        binding.ParentTokenHash.Should().Be("hash-abc");
        binding.Depth.Should().Be(1);
        binding.MaxDepth.Should().Be(5);
        binding.AllowedDownstreamAudiences.Should().HaveCount(2);
        binding.RootIssuer.Should().Be("agent://root");
    }

    [Fact]
    public void ProofValidationResult_Success_ShouldSetProperties()
    {
        var result = ProofValidationResult.Success("dpop", "thumb-123");

        result.IsValid.Should().BeTrue();
        result.ProofType.Should().Be("dpop");
        result.JwkThumbprint.Should().Be("thumb-123");
        result.Error.Should().BeNull();
    }

    [Fact]
    public void ProofValidationResult_Failure_ShouldSetProperties()
    {
        var result = ProofValidationResult.Failure("bad proof", "invalid_proof", "mtls");

        result.IsValid.Should().BeFalse();
        result.ProofType.Should().Be("mtls");
        result.Error.Should().Be("bad proof");
        result.ErrorCode.Should().Be("invalid_proof");
    }

    [Fact]
    public void AgentTrustSecurityMode_ShouldHaveThreeModes()
    {
        Enum.GetValues(typeof(AgentTrustSecurityMode)).Length.Should().Be(4);
    }

    [Fact]
    public void AgentTrustTokenTypes_ShouldHaveExpectedValues()
    {
        AgentTrustTokenTypes.CapabilitySdJwt.Should().Be("agent-cap+sd-jwt");
        AgentTrustTokenTypes.CapabilityContentType.Should().Be("application/agent-capability+json");
    }

    [Fact]
    public void CapabilityClaim_EnterpriseProperties_ShouldRoundTrip()
    {
        var claim = new CapabilityClaim
        {
            Tool = "Weather",
            Action = "Read",
            ToolId = "weather-v2",
            ToolVersion = "2.0.0",
            ToolManifestHash = "manifest-hash-abc",
            ResourceType = "api",
            DataClassification = "Public"
        };

        claim.ToolId.Should().Be("weather-v2");
        claim.ToolVersion.Should().Be("2.0.0");
        claim.ToolManifestHash.Should().Be("manifest-hash-abc");
        claim.ResourceType.Should().Be("api");
        claim.DataClassification.Should().Be("Public");
    }

    [Fact]
    public void AuditReceipt_EnterpriseProperties_ShouldRoundTrip()
    {
        var receipt = new AuditReceipt
        {
            TokenId = "tok-1",
            Decision = ReceiptDecision.Allow,
            RequestHash = "req-hash-123",
            ProofType = "dpop"
        };

        receipt.RequestHash.Should().Be("req-hash-123");
        receipt.ProofType.Should().Be("dpop");
    }

    [Fact]
    public void CapabilityTokenOptions_RequestBinding_ShouldRoundTrip()
    {
        var options = new CapabilityTokenOptions
        {
            Issuer = "agent://alpha",
            Audience = "tool://weather",
            RequestBinding = new RequestBinding { Method = "POST", Uri = "https://api.example.com" },
            Delegation = new DelegationBinding { ParentTokenId = "parent-1", ParentTokenHash = "hash-1" }
        };

        options.RequestBinding.Should().NotBeNull();
        options.RequestBinding!.Method.Should().Be("POST");
        options.Delegation.Should().NotBeNull();
        options.Delegation!.ParentTokenId.Should().Be("parent-1");
    }

    [Fact]
    public void AgentTrustVerificationContext_Defaults_ShouldBeSecure()
    {
        var ctx = new AgentTrustVerificationContext
        {
            ExpectedAudience = "tool://test",
            TrustedIssuers = new Dictionary<string, SecurityKey>()
        };

        ctx.MaxTokenLifetime.Should().Be(TimeSpan.FromMinutes(5));
        ctx.ClockSkewTolerance.Should().Be(TimeSpan.FromSeconds(30));
        ctx.EnforceReplayPrevention.Should().BeTrue();
        ctx.SecurityMode.Should().Be(AgentTrustSecurityMode.Pilot);
        ctx.AllowedAlgorithms.Should().NotBeNull();
        ctx.AcceptedTokenTypes.Should().NotBeNull();
        ctx.AcceptedTokenTypes.Should().Contain(AgentTrustTokenTypes.CapabilitySdJwt);
        ctx.AcceptedTokenTypes.Should().NotContain("vc+sd-jwt");
    }
}
