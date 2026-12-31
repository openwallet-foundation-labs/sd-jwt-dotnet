using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace SdJwt.Net.AgentTrust.Core.Tests;

/// <summary>
/// Proof of possession, request binding and the minimum controls of each security mode.
/// </summary>
public class HolderAndRequestBindingTests
{
    private readonly TestAuthority _authority = new();

    private string BoundToken(Action<CapabilityTokenOptions>? configure = null) => _authority.Mint(o =>
    {
        o.SenderConstraint = SenderConstraint.KeyBinding(_authority.HolderJwk);
        configure?.Invoke(o);
    });

    private AgentTrustVerificationContext DpopContext(string token, string? proof = null) => _authority.Context() with
    {
        ActualRequest = TestAuthority.Request(),
        ProofMaterial = new ProofMaterial { DpopProof = proof ?? _authority.Proof(token) }
    };

    private async Task<string?> VerifyErrorAsync(string token, AgentTrustVerificationContext? context = null)
        => (await _authority.Verifier.VerifyAsync(token, context ?? _authority.Context())).ErrorCode;

    [Fact]
    public async Task VerifyAsync_WithBoundTokenAndNoProof_IsRejectedWithoutAnyFlag()
    {
        var result = await _authority.Verifier.VerifyAsync(BoundToken(), _authority.Context());

        result.ErrorCode.Should().Be("missing_proof");
        result.FailureKind.Should().Be(CapabilityFailureKind.InvalidProof);
    }

    [Fact]
    public async Task VerifyAsync_WithBoundTokenAndSimpleOptions_IsRejected()
    {
        var result = await _authority.Verifier.VerifyAsync(BoundToken(), new CapabilityVerificationOptions
        {
            ExpectedAudience = TestAuthority.Audience,
            TrustedIssuers = _authority.Context().TrustedIssuers
        });

        result.ErrorCode.Should().Be("missing_proof");
    }

    [Theory]
    [InlineData("{\"kid\":\"key-1\"}")]
    [InlineData("null")]
    [InlineData("\"text\"")]
    public async Task VerifyAsync_WithUnsupportedConfirmation_IsRejected(string cnf)
    {
        var token = _authority.Sign(p => p["cnf"] = JsonDocument.Parse(cnf).RootElement.Clone());

        (await VerifyErrorAsync(token)).Should().Be("invalid_cnf");
    }

    [Fact]
    public async Task VerifyAsync_WithDpopProof_AcceptsTheProofOnce()
    {
        var first = BoundToken();
        var proof = _authority.Proof(first);
        var context = DpopContext(first, proof) with
        {
            EnforceReplayPrevention = false
        };

        var result = await _authority.Verifier.VerifyAsync(first, context);
        result.IsValid.Should().BeTrue(result.Error);
        result.ProofType.Should().Be("dpop");

        (await VerifyErrorAsync(first, context)).Should().Be("proof_replayed");
    }

    [Fact]
    public async Task VerifyAsync_WithProofForAnotherToken_IsRejected()
    {
        (await VerifyErrorAsync(BoundToken(), DpopContext(BoundToken()))).Should().Be("dpop_ath_mismatch");
    }

    [Fact]
    public async Task VerifyAsync_WithExpectedNonce_RequiresItInTheProof()
    {
        var token = BoundToken();
        AgentTrustVerificationContext With(string? nonce) => _authority.Context() with
        {
            ActualRequest = TestAuthority.Request(),
            ProofMaterial = new ProofMaterial
            {
                DpopProof = _authority.Proof(token, nonce: nonce),
                ExpectedNonce = "server-nonce"
            }
        };

        (await VerifyErrorAsync(token, With(null))).Should().Be("dpop_nonce_mismatch");
        (await VerifyErrorAsync(token, With("server-nonce"))).Should().BeNull();
    }

    [Fact]
    public async Task VerifyAsync_WithProofForAnotherPathCase_IsRejected()
    {
        var token = BoundToken();
        var context = DpopContext(token) with
        {
            ActualRequest = new HttpRequestBinding { Method = "GET", Uri = "https://tools.example.com/CRM/customers" }
        };

        (await VerifyErrorAsync(token, context)).Should().Be("dpop_htu_mismatch");
    }

    [Fact]
    public async Task VerifyAsync_WithCertificateAndKeyBound_RequiresBoth()
    {
        var token = _authority.Mint(o => o.SenderConstraint = new SenderConstraint
        {
            JwkThumbprint = _authority.HolderThumbprint,
            CertificateThumbprint = TestAuthority.CertificateHash
        });

        (await VerifyErrorAsync(token, DpopContext(token))).Should().Be("missing_client_certificate");

        var both = await _authority.Verifier.VerifyAsync(token, DpopContext(token) with
        {
            ProofMaterial = new ProofMaterial
            {
                DpopProof = _authority.Proof(token),
                MtlsCertificateThumbprint = TestAuthority.CertificateHash
            }
        });
        both.IsValid.Should().BeTrue(both.Error);
        both.ProofType.Should().Be("dpop+mtls");
    }

    [Fact]
    public async Task VerifyAsync_WithKeyBindingPresentation_Succeeds()
    {
        var result = await _authority.Verifier.VerifyAsync(_authority.Present(BoundToken()), _authority.Context());

        result.IsValid.Should().BeTrue(result.Error);
        result.ProofType.Should().Be("kb-jwt");
    }

    [Fact]
    public async Task VerifyAsync_WithKeyBindingSignedByAnotherKey_IsRejected()
    {
        var other = new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256));

        (await VerifyErrorAsync(_authority.Present(BoundToken(), key: other))).Should().Be("kb_signature_invalid");
    }

    [Theory]
    [InlineData("iat", "kb_missing_iat")]
    [InlineData("aud", "kb_aud_mismatch")]
    [InlineData("nonce", "kb_missing_nonce")]
    [InlineData("sd_hash", "kb_sd_hash_mismatch")]
    public async Task VerifyAsync_WithKeyBindingMissingAClaim_IsRejected(string claim, string error)
    {
        (await VerifyErrorAsync(_authority.Present(BoundToken(), p => p.Remove(claim)))).Should().Be(error);
    }

    [Theory]
    [InlineData(-31_536_000)]
    [InlineData(600)]
    public async Task VerifyAsync_WithKeyBindingOutsideTheFreshnessWindow_IsRejected(int offset)
    {
        var presentation = _authority.Present(
            BoundToken(), p => p["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + offset);

        (await VerifyErrorAsync(presentation)).Should().Be("kb_stale");
    }

    [Fact]
    public async Task VerifyAsync_WithKeyBindingAroundAnotherToken_IsRejected()
    {
        var context = _authority.Context() with
        {
            ProofMaterial = new ProofMaterial { SdJwtKeyBinding = _authority.Present(BoundToken()) }
        };

        (await VerifyErrorAsync(BoundToken(), context)).Should().Be("kb_token_mismatch");
    }

    [Fact]
    public async Task VerifyAsync_WithBoundRequest_ChecksItWithoutAnyFlag()
    {
        var token = _authority.Mint(o => o.RequestBinding = new RequestBinding
        {
            Method = "GET",
            Uri = TestAuthority.RequestUri
        });

        (await VerifyErrorAsync(token)).Should().Be("missing_actual_request");
        (await VerifyErrorAsync(token, _authority.Context() with
        {
            ActualRequest = new HttpRequestBinding { Method = "GET", Uri = "https://tools.example.com/crm/customers?id=2" }
        })).Should().Be("request_binding_mismatch");

        var result = await _authority.Verifier.VerifyAsync(token, _authority.Context() with
        {
            ActualRequest = TestAuthority.Request()
        });
        result.RequestBindingVerified.Should().BeTrue(result.Error);
    }

    [Theory]
    [InlineData("application/json; charset=utf-8", "key-1", null)]
    [InlineData("text/plain", "key-1", "request_binding_mismatch")]
    [InlineData("application/json", "key-2", "request_binding_mismatch")]
    [InlineData("application/json", null, "request_binding_mismatch")]
    public async Task VerifyAsync_WithContentTypeAndIdempotencyKeyBound_ChecksBoth(
        string contentType, string? idempotencyKey, string? error)
    {
        var token = _authority.Mint(o => o.RequestBinding = new RequestBinding
        {
            Method = "POST",
            Uri = TestAuthority.RequestUri,
            ContentType = "application/json",
            IdempotencyKey = "key-1"
        });

        (await VerifyErrorAsync(token, _authority.Context() with
        {
            ActualRequest = TestAuthority.Request("POST") with
            {
                ContentType = contentType,
                IdempotencyKey = idempotencyKey
            }
        })).Should().Be(error);
    }

    [Fact]
    public async Task VerifyAsync_WithRequiredBindingAndUnboundBody_IsRejected()
    {
        var token = _authority.Mint(o => o.RequestBinding = new RequestBinding
        {
            Method = "POST",
            Uri = TestAuthority.RequestUri
        });

        (await VerifyErrorAsync(token, _authority.Context() with
        {
            RequireRequestBinding = true,
            ActualRequest = TestAuthority.Request("POST") with
            {
                Body = null,
                ReadBodyAsync = _ => Task.FromResult(Encoding.UTF8.GetBytes("{}"))
            }
        })).Should().Be("incomplete_request_binding");
    }

    [Fact]
    public async Task VerifyAsync_WithMcpBinding_ChecksToolArgumentsAndSchema()
    {
        var arguments = new Dictionary<string, object> { ["id"] = 1, ["name"] = "a" };
        var token = _authority.Mint(o =>
            o.RequestBinding = RequestBinding.ForMcpToolCall(TestAuthority.Audience, "crm", arguments, "schema-1"));
        McpCallBinding Call(object received, string schema = "schema-1") => new()
        {
            ToolName = "crm",
            ArgumentsHash = RequestBinding.ComputeArgumentsHash(received),
            SchemaHash = schema
        };
        Task<string?> With(McpCallBinding call) => VerifyErrorAsync(token, _authority.Context() with
        {
            McpCall = call,
            RequireRequestBinding = true
        });

        (await With(Call(new Dictionary<string, object> { ["id"] = 2, ["name"] = "a" }))).Should().Be("request_binding_mismatch");
        (await With(Call(arguments, "schema-2"))).Should().Be("request_binding_mismatch");
        (await With(Call(arguments) with
        {
            ToolName = "admin"
        })).Should().Be("request_binding_mismatch");
        (await With(Call(JsonDocument.Parse("{\"name\":\"a\", \"id\":1}").RootElement))).Should().BeNull();
    }

    [Fact]
    public async Task VerifyAsync_InEnterpriseMode_RequiresProofOfPossession()
    {
        var context = _authority.Context() with
        {
            SecurityMode = AgentTrustSecurityMode.Enterprise,
            EnforceReplayPrevention = false,
            ActualRequest = TestAuthority.Request()
        };
        (await VerifyErrorAsync(_authority.Mint(), context)).Should().Be("missing_cnf");

        var token = BoundToken();
        AgentTrustVerificationContext Fresh() => DpopContext(token) with
        {
            SecurityMode = AgentTrustSecurityMode.Enterprise,
            EnforceReplayPrevention = false
        };
        (await VerifyErrorAsync(token, Fresh())).Should().BeNull();
        (await VerifyErrorAsync(token, Fresh())).Should().Be("replay_detected");
    }

    [Theory]
    [InlineData(AgentTrustSecurityMode.Pilot, "POST", null)]
    [InlineData(AgentTrustSecurityMode.Enterprise, "GET", null)]
    [InlineData(AgentTrustSecurityMode.Enterprise, "POST", "missing_request_binding")]
    [InlineData(AgentTrustSecurityMode.Regulated, "GET", "missing_request_binding")]
    public async Task VerifyAsync_WithoutRequestBinding_FollowsTheMode(AgentTrustSecurityMode mode, string method, string? error)
    {
        var token = BoundToken(o => o.Capability.ToolManifestHash = "hash-1");

        (await VerifyErrorAsync(token, _authority.Context() with
        {
            SecurityMode = mode,
            ToolManifestHashes = new Dictionary<string, string> { ["crm"] = "hash-1" },
            ActualRequest = TestAuthority.Request(method),
            ProofMaterial = new ProofMaterial { DpopProof = _authority.Proof(token, method) }
        })).Should().Be(error);
    }

    [Fact]
    public async Task VerifyAsync_InRegulatedMode_RequiresManifestHash()
    {
        var token = BoundToken(o => o.RequestBinding = new RequestBinding { Method = "GET", Uri = TestAuthority.RequestUri });

        (await VerifyErrorAsync(token, DpopContext(token) with
        {
            SecurityMode = AgentTrustSecurityMode.Regulated,
            ToolManifestHashes = new Dictionary<string, string> { ["crm"] = "hash-1" }
        })).Should().Be("missing_manifest_hash");
    }
}
