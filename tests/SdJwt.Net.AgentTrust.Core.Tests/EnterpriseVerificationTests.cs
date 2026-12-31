using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using System.IdentityModel.Tokens.Jwt;
using System.Text;
using System.Text.Json;
using Xunit;

namespace SdJwt.Net.AgentTrust.Core.Tests;

/// <summary>
/// Tests for enterprise-grade verification using <see cref="AgentTrustVerificationContext"/>.
/// </summary>
public class EnterpriseVerificationTests
{
    private static readonly SymmetricSecurityKey DefaultKey =
        new(Encoding.UTF8.GetBytes("0123456789ABCDEF0123456789ABCDEF"));

    private static (CapabilityTokenIssuer Issuer, CapabilityTokenVerifier Verifier) CreatePair()
    {
        var nonceStore = new MemoryNonceStore();
        return (new CapabilityTokenIssuer(DefaultKey, SecurityAlgorithms.HmacSha256, nonceStore),
                new CapabilityTokenVerifier(nonceStore));
    }

    [Fact]
    public async Task VerifyAsync_WithValidContext_ShouldSucceed()
    {
        var (issuer, verifier) = CreatePair();

        var minted = issuer.Mint(new CapabilityTokenOptions
        {
            Issuer = "agent://alpha",
            Audience = "tool://weather",
            Capability = new CapabilityClaim { Tool = "Weather", Action = "Read" },
            Context = new CapabilityContext { CorrelationId = "corr-ctx-1", TenantId = "tenant-1" }
        });

        var context = new AgentTrustVerificationContext
        {
            ExpectedAudience = "tool://weather",
            TrustedIssuers = new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            SecurityMode = AgentTrustSecurityMode.Demo,
            AllowedAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            EnforceReplayPrevention = false
        };

        var result = await verifier.VerifyAsync(minted.Token, context);

        result.IsValid.Should().BeTrue(result.Error);
        result.SecurityMode.Should().Be(AgentTrustSecurityMode.Demo);
    }

    [Fact]
    public async Task VerifyAsync_WithLegacyVcSdJwtType_ShouldFail()
    {
        var (_, verifier) = CreatePair();
        var now = DateTimeOffset.UtcNow;
        var header = new JwtHeader(new SigningCredentials(DefaultKey, SecurityAlgorithms.HmacSha256))
        {
            ["typ"] = "vc+sd-jwt"
        };
        var payload = new JwtPayload
        {
            ["iss"] = "agent://alpha",
            ["aud"] = "tool://weather",
            ["jti"] = "legacy-type-1",
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddMinutes(1).ToUnixTimeSeconds(),
            ["cap"] = JsonSerializer.SerializeToElement(new CapabilityClaim { Tool = "Weather", Action = "Read" }),
            ["ctx"] = JsonSerializer.SerializeToElement(new CapabilityContext { CorrelationId = "corr-legacy" })
        };
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(header, payload)) + "~";

        var result = await verifier.VerifyAsync(token, new AgentTrustVerificationContext
        {
            ExpectedAudience = "tool://weather",
            TrustedIssuers = new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            AllowedAlgorithms = new[] { SecurityAlgorithms.HmacSha256 }
        });

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be("invalid_token_type");
    }

    [Fact]
    public async Task VerifyAsync_WithToolMismatch_ShouldFail()
    {
        var (issuer, verifier) = CreatePair();

        var minted = issuer.Mint(new CapabilityTokenOptions
        {
            Issuer = "agent://alpha",
            Audience = "tool://weather",
            Capability = new CapabilityClaim { Tool = "Weather", Action = "Read" },
            Context = new CapabilityContext { CorrelationId = "corr-tool-mm" }
        });

        var context = new AgentTrustVerificationContext
        {
            ExpectedAudience = "tool://weather",
            TrustedIssuers = new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            ExpectedToolId = "Calendar",
            AllowedAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            EnforceReplayPrevention = false
        };

        var result = await verifier.VerifyAsync(minted.Token, context);

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be("tool_mismatch");
    }

    [Fact]
    public async Task VerifyAsync_WithActionMismatch_ShouldFail()
    {
        var (issuer, verifier) = CreatePair();

        var minted = issuer.Mint(new CapabilityTokenOptions
        {
            Issuer = "agent://alpha",
            Audience = "tool://weather",
            Capability = new CapabilityClaim { Tool = "Weather", Action = "Read" },
            Context = new CapabilityContext { CorrelationId = "corr-act-mm" }
        });

        var context = new AgentTrustVerificationContext
        {
            ExpectedAudience = "tool://weather",
            TrustedIssuers = new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            ExpectedAction = "Write",
            AllowedAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            EnforceReplayPrevention = false
        };

        var result = await verifier.VerifyAsync(minted.Token, context);

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be("action_mismatch");
    }

    [Fact]
    public async Task VerifyAsync_WithTenantMismatch_ShouldFail()
    {
        var (issuer, verifier) = CreatePair();

        var minted = issuer.Mint(new CapabilityTokenOptions
        {
            Issuer = "agent://alpha",
            Audience = "tool://weather",
            Capability = new CapabilityClaim { Tool = "Weather", Action = "Read" },
            Context = new CapabilityContext { CorrelationId = "corr-tenant-mm", TenantId = "tenant-A" }
        });

        var context = new AgentTrustVerificationContext
        {
            ExpectedAudience = "tool://weather",
            TrustedIssuers = new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            ExpectedTenantId = "tenant-B",
            AllowedAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            EnforceReplayPrevention = false
        };

        var result = await verifier.VerifyAsync(minted.Token, context);

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be("tenant_mismatch");
    }

    [Fact]
    public async Task VerifyAsync_WithAlgorithmNotAllowed_ShouldFail()
    {
        var (issuer, verifier) = CreatePair();

        var minted = issuer.Mint(new CapabilityTokenOptions
        {
            Issuer = "agent://alpha",
            Audience = "tool://weather",
            Capability = new CapabilityClaim { Tool = "Weather", Action = "Read" },
            Context = new CapabilityContext { CorrelationId = "corr-alg" }
        });

        var context = new AgentTrustVerificationContext
        {
            ExpectedAudience = "tool://weather",
            TrustedIssuers = new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            AllowedAlgorithms = new List<string> { SecurityAlgorithms.EcdsaSha256 },
            EnforceReplayPrevention = false
        };

        var result = await verifier.VerifyAsync(minted.Token, context);

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be("algorithm_not_allowed");
    }

    [Fact]
    public async Task VerifyAsync_WithExcessiveLifetime_ShouldFail()
    {
        var (issuer, verifier) = CreatePair();

        var minted = issuer.Mint(new CapabilityTokenOptions
        {
            Issuer = "agent://alpha",
            Audience = "tool://weather",
            Capability = new CapabilityClaim { Tool = "Weather", Action = "Read" },
            Context = new CapabilityContext { CorrelationId = "corr-lt" },
            Lifetime = TimeSpan.FromHours(2) // exceeds max
        });

        var context = new AgentTrustVerificationContext
        {
            ExpectedAudience = "tool://weather",
            TrustedIssuers = new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            MaxTokenLifetime = TimeSpan.FromMinutes(5),
            AllowedAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            EnforceReplayPrevention = false
        };

        var result = await verifier.VerifyAsync(minted.Token, context);

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be("excessive_lifetime");
    }

    [Fact]
    public async Task VerifyAsync_WithManifestHashRequired_NoHash_ShouldFail()
    {
        var (issuer, verifier) = CreatePair();

        var minted = issuer.Mint(new CapabilityTokenOptions
        {
            Issuer = "agent://alpha",
            Audience = "tool://weather",
            Capability = new CapabilityClaim { Tool = "Weather", Action = "Read" },
            Context = new CapabilityContext { CorrelationId = "corr-manifest" }
        });

        var context = new AgentTrustVerificationContext
        {
            ExpectedAudience = "tool://weather",
            TrustedIssuers = new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            RequireToolManifestBinding = true,
            ExpectedToolSchemaHash = "expected-hash",
            AllowedAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            EnforceReplayPrevention = false
        };

        var result = await verifier.VerifyAsync(minted.Token, context);

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be("missing_manifest_hash");
    }

    [Fact]
    public async Task VerifyAsync_WithOnlyTheRegistryIdMatching_IsRejected()
    {
        var (issuer, verifier) = CreatePair();

        var minted = issuer.Mint(new CapabilityTokenOptions
        {
            Issuer = "agent://alpha",
            Audience = "tool://weather",
            Capability = new CapabilityClaim { Tool = "Weather", ToolId = "weather-v1", Action = "Read" },
            Context = new CapabilityContext { CorrelationId = "corr-toolid" }
        });

        var context = new AgentTrustVerificationContext
        {
            ExpectedAudience = "tool://weather",
            TrustedIssuers = new Dictionary<string, SecurityKey> { ["agent://alpha"] = DefaultKey },
            ExpectedToolId = "weather-v1",
            AllowedAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            EnforceReplayPrevention = false
        };

        var result = await verifier.VerifyAsync(minted.Token, context);

        result.ErrorCode.Should().Be("tool_mismatch");
    }
}
