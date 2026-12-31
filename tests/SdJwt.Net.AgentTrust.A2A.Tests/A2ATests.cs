using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.A2A;
using SdJwt.Net.AgentTrust.Core;
using System.Security.Cryptography;
using Xunit;

namespace SdJwt.Net.AgentTrust.A2A.Tests;

public class AgentTrustMetadataTests
{
    [Fact]
    public void Constructor_WithDefaults_HasExpectedValues()
    {
        var card = new AgentTrustMetadata();

        card.AgentId.Should().BeEmpty();
        card.DisplayName.Should().BeEmpty();
        card.Description.Should().BeNull();
        card.Version.Should().BeNull();
        card.Capabilities.Should().BeEmpty();
        card.TrustEndpoint.Should().BeNull();
        card.JwksUri.Should().BeNull();
        card.MaxDelegationDepth.Should().Be(3);
        card.SupportsDelegation.Should().BeTrue();
        card.TenantId.Should().BeNull();
    }

    [Fact]
    public void Properties_ShouldBeConfigurable()
    {
        var card = new AgentTrustMetadata
        {
            AgentId = "agent://alpha",
            DisplayName = "Alpha Agent",
            Description = "Test agent",
            Version = "1.0",
            Capabilities = new[] { "Weather.Read", "Calendar.Write" },
            TrustEndpoint = "https://alpha.example.com/.well-known/agent-trust",
            JwksUri = "https://alpha.example.com/.well-known/jwks",
            MaxDelegationDepth = 5,
            SupportsDelegation = false,
            TenantId = "tenant-1"
        };

        card.AgentId.Should().Be("agent://alpha");
        card.DisplayName.Should().Be("Alpha Agent");
        card.Capabilities.Should().HaveCount(2);
        card.MaxDelegationDepth.Should().Be(5);
        card.SupportsDelegation.Should().BeFalse();
    }
}

public class DelegationChainValidationResultTests
{
    [Fact]
    public void Valid_CreatesValidResult()
    {
        var result = DelegationChainValidationResult.Valid(2, "agent://root");

        result.IsValid.Should().BeTrue();
        result.Depth.Should().Be(2);
        result.RootIssuer.Should().Be("agent://root");
        result.Error.Should().BeNull();
        result.ErrorCode.Should().BeNull();
    }

    [Fact]
    public void Invalid_CreatesInvalidResult()
    {
        var result = DelegationChainValidationResult.Invalid("Chain too deep", "delegation_depth_exceeded");

        result.IsValid.Should().BeFalse();
        result.Error.Should().Be("Chain too deep");
        result.ErrorCode.Should().Be("delegation_depth_exceeded");
    }
}

public class DelegationChainValidatorTests
{
    private static readonly ECDsaSecurityKey DefaultKey = new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    [Fact]
    public async Task ValidateChainAsync_WithEmptyChain_ReturnsInvalid()
    {
        var nonceStore = new MemoryNonceStore();
        var verifier = new CapabilityTokenVerifier(nonceStore);
        var validator = new DelegationChainValidator(verifier, maxDepth: 3);

        var result = await validator.ValidateChainAsync(
            Array.Empty<string>(),
            new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            "tool://weather");

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be("empty_chain");
    }

    [Fact]
    public async Task ValidateChainAsync_WithNullTokens_ReturnsInvalid()
    {
        var nonceStore = new MemoryNonceStore();
        var verifier = new CapabilityTokenVerifier(nonceStore);
        var validator = new DelegationChainValidator(verifier, maxDepth: 3);

        var result = await validator.ValidateChainAsync(
            null!,
            new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            "tool://weather");

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be("empty_chain");
    }

    [Fact]
    public async Task ValidateChainAsync_ExceedingMaxDepth_ReturnsInvalid()
    {
        var nonceStore = new MemoryNonceStore();
        var verifier = new CapabilityTokenVerifier(nonceStore);
        var validator = new DelegationChainValidator(verifier, maxDepth: 2);

        var tokens = new List<string> { "tok1", "tok2", "tok3", "tok4" };

        var result = await validator.ValidateChainAsync(
            tokens,
            new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            "tool://weather");

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be("delegation_depth_exceeded");
    }

    [Fact]
    public async Task ValidateChainAsync_WithSingleValidToken_ReturnsValid()
    {
        var nonceStore = new MemoryNonceStore();
        var issuer = new CapabilityTokenIssuer(DefaultKey, SecurityAlgorithms.EcdsaSha256, nonceStore);
        var verifier = new CapabilityTokenVerifier(nonceStore);
        var validator = new DelegationChainValidator(verifier, maxDepth: 3);

        var minted = issuer.Mint(new CapabilityTokenOptions
        {
            Issuer = "agent://alpha",
            Audience = "tool://weather",
            Capability = new CapabilityClaim { Tool = "Weather", Action = "Read" },
            Context = new CapabilityContext { CorrelationId = "corr-chain-1" }
        });

        var result = await validator.ValidateChainAsync(
            new[] { minted.Token },
            new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            "tool://weather");

        result.IsValid.Should().BeTrue(result.Error);
        result.Depth.Should().Be(0);
        result.RootIssuer.Should().Be("agent://alpha");
    }

    [Fact]
    public async Task ValidateChainAsync_WithInvalidToken_ReturnsInvalid()
    {
        var nonceStore = new MemoryNonceStore();
        var verifier = new CapabilityTokenVerifier(nonceStore);
        var validator = new DelegationChainValidator(verifier, maxDepth: 3);

        var result = await validator.ValidateChainAsync(
            new[] { "not.a.valid.jwt" },
            new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            "tool://weather");

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().NotBeNullOrWhiteSpace();
    }
}

public class A2ADelegationOptionsTests
{
    [Fact]
    public void Defaults_ShouldHaveExpectedValues()
    {
        var options = new A2ADelegationOptions();

        options.Issuer.Should().BeEmpty();
        options.Audience.Should().BeEmpty();
        options.Lifetime.Should().Be(TimeSpan.FromSeconds(60));
    }
}

public class AttenuationValidationResultTests
{
    [Fact]
    public void Valid_ReturnsValidResult()
    {
        var result = AttenuationValidationResult.Valid();
        result.IsValid.Should().BeTrue();
        result.Violations.Should().BeEmpty();
    }

    [Fact]
    public void Invalid_ReturnsViolations()
    {
        var violations = new List<string> { "v1", "v2" };
        var result = AttenuationValidationResult.Invalid(violations);
        result.IsValid.Should().BeFalse();
        result.Violations.Should().HaveCount(2);
    }
}
