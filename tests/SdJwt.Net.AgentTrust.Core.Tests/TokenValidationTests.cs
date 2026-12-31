using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using System.Text.Json;
using Xunit;

namespace SdJwt.Net.AgentTrust.Core.Tests;

/// <summary>
/// Token claims, times, keys and replay.
/// </summary>
public class TokenValidationTests
{
    private readonly TestAuthority _authority = new();

    private async Task<string?> VerifyErrorAsync(string token, AgentTrustVerificationContext? context = null)
        => (await _authority.Verifier.VerifyAsync(token, context ?? _authority.Context())).ErrorCode;

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    [Fact]
    public async Task VerifyAsync_WithSignedTestToken_Succeeds()
    {
        (await VerifyErrorAsync(_authority.Sign())).Should().BeNull();
    }

    [Fact]
    public async Task VerifyAsync_WithoutIssuedAt_IsRejected()
    {
        (await VerifyErrorAsync(_authority.Sign(p => p.Remove("iat")))).Should().Be("invalid_claims");
    }

    [Theory]
    [InlineData("iat")]
    [InlineData("nbf")]
    public async Task VerifyAsync_WithTimeInTheFuture_IsRejected(string claim)
    {
        var token = _authority.Sign(p =>
        {
            p[claim] = Now + 120;
            p["exp"] = Now + 180;
        });

        (await VerifyErrorAsync(token)).Should().Be("token_not_yet_valid");
    }

    [Theory]
    [InlineData("exp", -5L)]
    [InlineData("exp", long.MaxValue)]
    [InlineData("nbf", long.MaxValue)]
    public async Task VerifyAsync_WithTimeOutOfRange_IsRejected(string claim, long value)
    {
        (await VerifyErrorAsync(_authority.Sign(p => p[claim] = value))).Should().Be("invalid_claims");
    }

    [Fact]
    public async Task VerifyAsync_WithLifetimeAboveMaximum_IsRejected()
    {
        (await VerifyErrorAsync(_authority.Sign(p => p["exp"] = Now + 3600))).Should().Be("excessive_lifetime");
    }

    [Fact]
    public async Task VerifyAsync_AfterExpiryPlusSkew_IsRejected()
    {
        var token = _authority.Sign(p =>
        {
            p["iat"] = Now - 100;
            p["exp"] = Now - 31;
        });

        (await VerifyErrorAsync(token)).Should().Be("token_expired");
    }

    [Fact]
    public async Task VerifyAsync_WhenReplayedInsideClockSkewAfterExpiry_IsRejected()
    {
        var token = _authority.Sign(p =>
        {
            p["iat"] = Now - 20;
            p["exp"] = Now - 5;
        });

        (await VerifyErrorAsync(token)).Should().BeNull();
        (await VerifyErrorAsync(token)).Should().Be("replay_detected");
    }

    [Fact]
    public async Task VerifyAsync_WithSameTokenIdFromTwoIssuers_AcceptsBoth()
    {
        var context = _authority.Context() with
        {
            TrustedIssuers = new Dictionary<string, SecurityKey>
            {
                [TestAuthority.Issuer] = _authority.IssuerKey,
                ["agent://beta"] = _authority.IssuerKey
            }
        };

        (await VerifyErrorAsync(_authority.Sign(p => p["jti"] = "same"), context)).Should().BeNull();
        (await VerifyErrorAsync(_authority.Sign(p =>
        {
            p["jti"] = "same";
            p["iss"] = "agent://beta";
        }), context)).Should().BeNull();
    }

    [Fact]
    public async Task VerifyAsync_WhenRejected_DoesNotUseUpTheToken()
    {
        var token = _authority.Mint();

        (await VerifyErrorAsync(token, _authority.Context() with
        {
            ExpectedAction = "Write"
        })).Should().Be("action_mismatch");
        (await VerifyErrorAsync(token)).Should().BeNull();
    }

    [Theory]
    [InlineData("CRM", "Read", "tool_mismatch")]
    [InlineData("crm", "read", "action_mismatch")]
    public async Task VerifyAsync_WithToolOrActionInOtherCase_IsRejected(string tool, string action, string error)
    {
        (await VerifyErrorAsync(_authority.Mint(), _authority.Context() with
        {
            ExpectedToolId = tool,
            ExpectedAction = action
        })).Should().Be(error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("JWT")]
    [InlineData("vc+sd-jwt")]
    public async Task VerifyAsync_WithOtherTokenType_IsRejected(string? typ)
    {
        (await VerifyErrorAsync(_authority.Sign(typ: typ))).Should().Be("invalid_token_type");
    }

    [Fact]
    public async Task VerifyAsync_WithApplicationPrefixInType_Succeeds()
    {
        (await VerifyErrorAsync(_authority.Sign(typ: "application/" + AgentTrustTokenTypes.CapabilitySdJwt))).Should().BeNull();
    }

    [Fact]
    public async Task VerifyAsync_WithSymmetricKeyAndNoAlgorithmList_IsRejected()
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("0123456789ABCDEF0123456789ABCDEF"));
        var token = new CapabilityTokenIssuer(key, SecurityAlgorithms.HmacSha256, _authority.NonceStore)
            .Mint(new CapabilityTokenOptions
            {
                Issuer = TestAuthority.Issuer,
                Audience = TestAuthority.Audience,
                Capability = new CapabilityClaim { Tool = "crm", Action = "Read" },
                Context = new CapabilityContext { CorrelationId = "c" }
            }).Token;
        var trusted = new Dictionary<string, SecurityKey> { [TestAuthority.Issuer] = key };

        var simple = await _authority.Verifier.VerifyAsync(token, new CapabilityVerificationOptions
        {
            ExpectedAudience = TestAuthority.Audience,
            TrustedIssuers = trusted
        });
        var enterprise = await _authority.Verifier.VerifyAsync(token, _authority.Context() with
        {
            TrustedIssuers = trusted,
            AllowedAlgorithms = [SecurityAlgorithms.HmacSha256],
            SecurityMode = AgentTrustSecurityMode.Enterprise
        });

        simple.ErrorCode.Should().Be("algorithm_not_allowed");
        enterprise.ErrorCode.Should().Be("algorithm_not_allowed");
    }

    [Fact]
    public async Task VerifyAsync_WithUndisclosedClaimOutsideContext_IsRejected()
    {
        var token = _authority.Sign(p => p["cap"] = JsonSerializer.SerializeToElement(
            new Dictionary<string, object>
            {
                ["tool"] = "crm",
                ["action"] = "Read",
                ["_sd"] = new[] { Base64UrlEncoder.Encode(new byte[32]) }
            }));

        (await VerifyErrorAsync(token)).Should().Be("undisclosed_claim");
    }

    [Fact]
    public async Task VerifyAsync_WithDelegatedTokenOnly_IsRejected()
    {
        var token = _authority.Mint(o => o.Delegation = new DelegationBinding
        {
            ParentTokenId = "parent",
            ParentTokenHash = "hash",
            Depth = 1
        });

        (await VerifyErrorAsync(token)).Should().Be("delegation_chain_required");
    }

    [Fact]
    public async Task VerifyAsync_WithAudienceArray_MatchesAnyMember()
    {
        (await VerifyErrorAsync(_authority.Sign(p =>
            p["aud"] = JsonSerializer.SerializeToElement(new[] { "https://other.example.com", TestAuthority.Audience }))))
            .Should().BeNull();
    }

    [Fact]
    public async Task VerifyAsync_WithEmptyExpectedAudience_IsConfigurationFailure()
    {
        var result = await _authority.Verifier.VerifyAsync(_authority.Mint(), _authority.Context() with
        {
            ExpectedAudience = string.Empty
        });

        result.FailureKind.Should().Be(CapabilityFailureKind.Configuration);
    }

    [Fact]
    public async Task VerifyAsync_WithKeyResolver_FindsRotatedKeys()
    {
        var oldKey = _authority.HolderKey;
        var resolver = new StaticIssuerKeyResolver(new Dictionary<string, IReadOnlyList<SecurityKey>>
        {
            [TestAuthority.Issuer] = [oldKey, _authority.IssuerKey]
        });
        var context = _authority.Context() with
        {
            TrustedIssuers = new Dictionary<string, SecurityKey>(),
            KeyResolver = resolver
        };

        (await VerifyErrorAsync(_authority.Sign(), context)).Should().BeNull();
        (await VerifyErrorAsync(_authority.Sign(key: oldKey), context)).Should().BeNull();
        (await VerifyErrorAsync(_authority.Sign(p => p["iss"] = "agent://unknown"), context)).Should().Be("untrusted_issuer");
    }

    [Fact]
    public async Task VerifyAsync_WhenStoreFails_FailsClosed()
    {
        var verifier = new CapabilityTokenVerifier(new FailingStore());

        var result = await verifier.VerifyAsync(_authority.Mint(), _authority.Context());

        result.IsValid.Should().BeFalse();
        result.ErrorCode.Should().Be("replay_store_unavailable");
        result.FailureKind.Should().Be(CapabilityFailureKind.Unavailable);
        result.TokenId.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task VerifyAsync_WithRevokedToken_IsRejected()
    {
        var revoked = new CapabilityTokenVerifier(_authority.NonceStore, revocationStore: new RevocationStore(() => true));
        var failing = new CapabilityTokenVerifier(
            _authority.NonceStore, revocationStore: new RevocationStore(() => throw new TimeoutException()));

        (await revoked.VerifyAsync(_authority.Mint(), _authority.Context())).ErrorCode.Should().Be("token_revoked");
        (await failing.VerifyAsync(_authority.Mint(), _authority.Context())).ErrorCode.Should().Be("revocation_store_unavailable");
    }

    [Fact]
    public async Task VerifyAsync_WhenCancelled_Throws()
    {
        var verifier = new CapabilityTokenVerifier(new FailingStore());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var act = () => verifier.VerifyAsync(_authority.Mint(), _authority.Context(), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task VerifyAsync_WhenAuthorizationDenies_KeepsTheTokenUsable()
    {
        var token = _authority.Mint();
        var denied = await _authority.Verifier.VerifyAsync(token, _authority.Context() with
        {
            Authorize = (_, _) => Task.FromResult(CapabilityVerificationResult.Failure("no", "policy_denied"))
        });

        denied.ErrorCode.Should().Be("policy_denied");
        denied.Capability!.Tool.Should().Be("crm");
        (await VerifyErrorAsync(token)).Should().BeNull();
    }

    [Fact]
    public async Task VerifyAsync_WhenAuthorizationReturnsWiderLimits_KeepsTheTokenLimits()
    {
        var token = _authority.Mint(o => o.Capability.Limits = new CapabilityLimits { MaxResults = 5 });

        var result = await _authority.Verifier.VerifyAsync(token, _authority.Context() with
        {
            Authorize = (r, _) => Task.FromResult(r with
            {
                Capability = new CapabilityClaim
                {
                    Tool = "admin",
                    Action = "Delete",
                    Limits = new CapabilityLimits { MaxResults = 100, MaxPayloadBytes = 10 }
                }
            })
        });

        result.IsValid.Should().BeTrue(result.Error);
        result.Capability!.Tool.Should().Be("crm");
        result.Capability.Limits.Should().Be(new CapabilityLimits { MaxResults = 5, MaxPayloadBytes = 10 });
    }

    [Fact]
    public async Task VerifyAsync_WithMaxInvocationsAndReplayOff_CountsUses()
    {
        var token = _authority.Mint(o => o.Capability.Limits = new CapabilityLimits { MaxInvocations = 2 });
        var context = _authority.Context() with
        {
            EnforceReplayPrevention = false
        };

        (await VerifyErrorAsync(token, context)).Should().BeNull();
        (await VerifyErrorAsync(token, context)).Should().BeNull();
        (await VerifyErrorAsync(token, context)).Should().Be("invocation_limit_exceeded");
    }

    [Fact]
    public async Task VerifyAsync_WithPayloadAboveLimit_IsRejected()
    {
        var token = _authority.Mint(o => o.Capability.Limits = new CapabilityLimits { MaxPayloadBytes = 3 });

        (await VerifyErrorAsync(token, _authority.Context() with
        {
            ActualRequest = TestAuthority.Request("POST", "1234")
        })).Should().Be("payload_too_large");
        (await VerifyErrorAsync(token, _authority.Context() with
        {
            ActualRequest = TestAuthority.Request("POST", "123")
        })).Should().BeNull();
    }

    [Fact]
    public async Task VerifyAsync_WithKnownManifestHash_RejectsMismatchAndFailsClosedWithoutOne()
    {
        var token = _authority.Mint(o => o.Capability.ToolManifestHash = "hash-1");

        (await VerifyErrorAsync(token, _authority.Context() with
        {
            ToolManifestHashes = new Dictionary<string, string> { ["crm"] = "hash-2" }
        })).Should().Be("manifest_hash_mismatch");
        (await VerifyErrorAsync(token, _authority.Context() with
        {
            RequireToolManifestBinding = true
        })).Should().Be("manifest_hash_not_configured");

        var result = await _authority.Verifier.VerifyAsync(token, _authority.Context() with
        {
            RequireToolManifestBinding = true,
            ToolManifestHashes = new Dictionary<string, string> { ["crm"] = "hash-1" }
        });
        result.ToolManifestVerified.Should().BeTrue(result.Error);
    }

    [Fact]
    public async Task MemoryNonceStore_WithParallelCallers_AcceptsOne()
    {
        var store = new MemoryNonceStore();
        await store.TryMarkAsUsedAsync("id", DateTimeOffset.UtcNow.AddMilliseconds(-1));

        var results = await Task.WhenAll(Enumerable.Range(0, 200).Select(_ =>
            Task.Run(() => store.TryMarkAsUsedAsync("id", DateTimeOffset.UtcNow.AddMinutes(1)))));

        results.Count(r => r).Should().Be(1);
    }

    private sealed class FailingStore : INonceStore
    {
        public Task<bool> TryMarkAsUsedAsync(string tokenId, DateTimeOffset expiry, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException();
        }

        public Task<bool> IsUsedAsync(string tokenId, CancellationToken cancellationToken = default) => throw new TimeoutException();
    }

    private sealed class RevocationStore(Func<bool> answer) : IRevocationStore
    {
        public Task<bool> IsRevokedAsync(RevocationCheck check, CancellationToken cancellationToken = default)
            => Task.FromResult(answer());
    }
}
