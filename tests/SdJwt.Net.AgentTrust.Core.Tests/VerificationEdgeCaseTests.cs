using FluentAssertions;
using System.Text;
using System.Text.Json;
using Xunit;

namespace SdJwt.Net.AgentTrust.Core.Tests;

/// <summary>
/// Cases in which one check could be satisfied, delayed or used up on behalf of another.
/// </summary>
public class VerificationEdgeCaseTests
{
    private readonly TestAuthority _authority = new();

    private async Task<string?> VerifyErrorAsync(string token, AgentTrustVerificationContext? context = null)
        => (await _authority.Verifier.VerifyAsync(token, context ?? _authority.Context())).ErrorCode;

    [Fact]
    public async Task VerifyAsync_WhenTheTokenExpiresDuringVerification_IsRejected()
    {
        var token = _authority.Mint(o => o.Lifetime = TimeSpan.FromSeconds(2));

        (await VerifyErrorAsync(token, _authority.Context() with
        {
            ClockSkewTolerance = TimeSpan.Zero,
            Authorize = async (result, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(2.1), ct);
                return result;
            }
        })).Should().Be("token_expired");
    }

    [Fact]
    public async Task VerifyAsync_KeepsTheUseOnRecordLongerThanTheTokenIsAccepted()
    {
        var store = new RecordingStore();
        var token = _authority.Mint(o => o.Lifetime = TimeSpan.FromSeconds(60));

        var result = await new CapabilityTokenVerifier(store).VerifyAsync(token, _authority.Context());

        store.Expiries.Should().ContainSingle().Which
            .Should().BeAfter(result.ExpiresAt!.Value + _authority.Context().ClockSkewTolerance);
    }

    [Theory]
    [InlineData("crm")]
    [InlineData("crm-registry")]
    public async Task VerifyAsync_WithToolRevokedUnderEitherIdentifier_IsRejected(string revoked)
    {
        var token = _authority.Mint(o => o.Capability.ToolId = "crm-registry");
        var verifier = new CapabilityTokenVerifier(_authority.NonceStore, revocationStore: new RevokedTool(revoked));

        (await verifier.VerifyAsync(token, _authority.Context())).ErrorCode.Should().Be("token_revoked");
    }

    [Fact]
    public async Task VerifyAsync_WithHttpBindingAroundAnMcpCall_RequiresTheArgumentsToBeBound()
    {
        string Token(Action<RequestBinding> configure) => _authority.Mint(o =>
        {
            o.RequestBinding = new RequestBinding { Method = "POST", Uri = TestAuthority.RequestUri };
            configure(o.RequestBinding);
        });
        var arguments = RequestBinding.ComputeArgumentsHash(new Dictionary<string, object> { ["amount"] = 999 });
        var context = _authority.Context() with
        {
            RequireRequestBinding = true,
            McpCall = new McpCallBinding { ToolName = "crm", ArgumentsHash = arguments },
            ActualRequest = new HttpRequestBinding { Method = "POST", Uri = TestAuthority.RequestUri }
        };

        (await VerifyErrorAsync(Token(_ => { }), context)).Should().Be("incomplete_request_binding");
        (await VerifyErrorAsync(Token(b => b.McpArgumentsHash = arguments), context)).Should().BeNull();
    }

    [Fact]
    public async Task VerifyAsync_WithoutTheRequestBody_DoesNotAssumeItIsEmpty()
    {
        var context = _authority.Context() with
        {
            ActualRequest = new HttpRequestBinding { Method = "POST", Uri = TestAuthority.RequestUri }
        };
        string Bound(string? bodyHash) => _authority.Mint(o =>
            o.RequestBinding = new RequestBinding { Method = "POST", Uri = TestAuthority.RequestUri, BodyHash = bodyHash });

        (await VerifyErrorAsync(Bound(null), context with
        {
            RequireRequestBinding = true
        })).Should().Be("missing_request_body");
        (await VerifyErrorAsync(Bound(RequestBinding.ComputeHash([])), context)).Should().Be("missing_request_body");
        (await _authority.Verifier.VerifyAsync(Bound(null), context)).RequestBindingVerified.Should().BeFalse();
        (await VerifyErrorAsync(
            _authority.Mint(o => o.Capability.Limits = new CapabilityLimits { MaxPayloadBytes = 10 }), context))
            .Should().Be("payload_size_unknown");
    }

    [Fact]
    public async Task VerifyAsync_WithEncryptedTokenShape_IsAnInvalidToken()
    {
        var header = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"alg":"dir","enc":"A128GCM"}""")).TrimEnd('=');

        var result = await _authority.Verifier.VerifyAsync($"{header}.YQ.YQ.YQ.YQ~", _authority.Context());

        result.FailureKind.Should().Be(CapabilityFailureKind.InvalidToken);
    }

    [Fact]
    public async Task VerifyAsync_WithKeyBindingOverOtherDisclosures_IsRejected()
    {
        var token = _authority.Mint(o =>
        {
            o.SenderConstraint = SenderConstraint.KeyBinding(_authority.HolderJwk);
            o.DisclosableClaims = ["ctx.workflowId"];
        });
        var withheld = token[..(token.IndexOf('~') + 1)];
        AgentTrustVerificationContext With(string presented) => _authority.Context() with
        {
            ProofMaterial = new ProofMaterial { SdJwtKeyBinding = _authority.Present(presented) }
        };

        (await VerifyErrorAsync(token, With(withheld))).Should().Be("kb_token_mismatch");
        (await VerifyErrorAsync(token, With(token))).Should().BeNull();
    }

    [Fact]
    public async Task VerifyAsync_WithInvocationLimit_CountsWithFewStoreCalls()
    {
        var store = new RecordingStore();
        var verifier = new CapabilityTokenVerifier(store);
        var token = _authority.Mint(o => o.Capability.Limits = new CapabilityLimits { MaxInvocations = 40 });
        var context = _authority.Context() with
        {
            EnforceReplayPrevention = false
        };
        var results = await Task.WhenAll(Enumerable.Range(0, 60).Select(_ => verifier.VerifyAsync(token, context)));
        results.Count(r => r.IsValid).Should().Be(40);

        store.Calls = 0;
        (await verifier.VerifyAsync(token, context)).ErrorCode.Should().Be("invocation_limit_exceeded");
        store.Calls.Should().BeLessThan(10);
    }

    public static TheoryData<Action<CapabilityTokenOptions>> UnverifiableOptions =>
    [
        o => o.Capability.Limits = new CapabilityLimits { MaxInvocations = 1001 },
        o => o.RequestBinding = new RequestBinding { Method = "GET", Uri = "/orders/1" },
        o => o.SenderConstraint = SenderConstraint.Dpop("not-a-thumbprint"),
        o => o.SenderConstraint = SenderConstraint.Mtls("AB:CD:EF"),
        o => o.NotAfter = DateTimeOffset.UtcNow
    ];

    [Theory]
    [MemberData(nameof(UnverifiableOptions))]
    public void Mint_WithOptionsNoVerifierCouldAccept_Throws(Action<CapabilityTokenOptions> configure)
    {
        var act = () => _authority.Mint(configure);

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("9007199254740993.0")]
    [InlineData("9007199254740993e0")]
    [InlineData("9007199254740993")]
    public void Canonicalize_WithNumberThatWouldChange_Throws(string number)
    {
        var act = () => JsonCanonicalizer.Canonicalize(JsonDocument.Parse(number).RootElement);

        act.Should().Throw<FormatException>();
    }

    [Theory]
    [InlineData("333333333.33333329", "333333333.3333333")]
    [InlineData("1E30", "1e+30")]
    [InlineData("9007199254740992.0", "9007199254740992")]
    [InlineData("4.50", "4.5")]
    public void Canonicalize_WithNumbersOfTheRfc_FormatsThem(string number, string expected)
        => JsonCanonicalizer.Canonicalize(JsonDocument.Parse(number).RootElement).Should().Be(expected);

    private sealed class RevokedTool(string tool) : IRevocationStore
    {
        public Task<bool> IsRevokedAsync(RevocationCheck check, CancellationToken cancellationToken = default)
            => Task.FromResult(check.ToolId == tool);
    }

    private sealed class RecordingStore : INonceStore
    {
        private readonly MemoryNonceStore _inner = new();

        public List<DateTimeOffset> Expiries { get; } = [];

        public int Calls
        {
            get; set;
        }

        public Task<bool> TryMarkAsUsedAsync(string tokenId, DateTimeOffset expiry, CancellationToken cancellationToken = default)
        {
            lock (Expiries)
            {
                Calls++;
                Expiries.Add(expiry);
            }

            return _inner.TryMarkAsUsedAsync(tokenId, expiry, cancellationToken);
        }

        public Task<bool> IsUsedAsync(string tokenId, CancellationToken cancellationToken = default)
        {
            lock (Expiries)
            {
                Calls++;
            }

            return _inner.IsUsedAsync(tokenId, cancellationToken);
        }
    }
}
