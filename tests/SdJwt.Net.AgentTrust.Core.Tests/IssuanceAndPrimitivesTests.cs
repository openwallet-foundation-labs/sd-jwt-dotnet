using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using System.Diagnostics.Metrics;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using Xunit;

namespace SdJwt.Net.AgentTrust.Core.Tests;

/// <summary>
/// Minting, canonical JSON, key custody and metrics.
/// </summary>
public class IssuanceAndPrimitivesTests
{
    private readonly TestAuthority _authority = new();

    [Fact]
    public async Task Mint_WithDisclosableClaims_LetsTheHolderWithholdThem()
    {
        var token = _authority.Mint(o => o.DisclosableClaims = ["ctx.correlationId", "ctx.workflowId"]);
        var issuerJwt = token[..(token.IndexOf('~') + 1)];

        token.Count(c => c == '~').Should().Be(3);
        var full = await _authority.Verifier.VerifyAsync(token, _authority.Context() with
        {
            EnforceReplayPrevention = false
        });
        var withheld = await _authority.Verifier.VerifyAsync(issuerJwt, _authority.Context());

        full.Context!.WorkflowId.Should().Be("wf-1");
        withheld.IsValid.Should().BeTrue(withheld.Error);
        withheld.Context!.WorkflowId.Should().BeNull();
        withheld.Context.TenantId.Should().Be("tenant-1");
    }

    [Theory]
    [InlineData("cap.limits")]
    [InlineData("ctx.tenantId")]
    public void Mint_WithClaimThatLimitsAuthorityDisclosable_Throws(string claim)
    {
        var act = () => _authority.Mint(o => o.DisclosableClaims = [claim]);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Mint_WithUnusableOptions_Throws()
    {
        Action<CapabilityTokenOptions>[] invalid =
        [
            o => o.Lifetime = TimeSpan.Zero,
            o => o.Lifetime = TimeSpan.FromSeconds(-60),
            o => o.SenderConstraint = new SenderConstraint(),
            o => o.SenderConstraint = SenderConstraint.KeyBinding(
                JsonWebKeyConverter.ConvertFromECDsaSecurityKey(_authority.HolderKey)),
            o => o.Capability.Limits = new CapabilityLimits { MaxInvocations = 0 },
            o => o.RequestBinding = new RequestBinding { Method = "GET" },
            o => o.Delegation = new DelegationBinding { Depth = 4, ParentTokenId = "p", ParentTokenHash = "h" }
        ];

        foreach (var configure in invalid)
        {
            var act = () => _authority.Mint(configure);
            act.Should().Throw<ArgumentException>();
        }
    }

    [Fact]
    public void Mint_WritesCamelCaseClaimsAndOmitsAbsentMembers()
    {
        var token = _authority.Mint();
        var payload = new JwtSecurityToken(token[..token.IndexOf('~')]).Payload;

        payload["cap"].ToString().Should().Be("{\"tool\":\"crm\",\"action\":\"Read\"}");
    }

    // Number samples from RFC 8785, Appendix B.
    [Theory]
    [InlineData("0.0", "0")]
    [InlineData("-0.0", "0")]
    [InlineData("5e-324", "5e-324")]
    [InlineData("1.7976931348623157e308", "1.7976931348623157e+308")]
    [InlineData("9007199254740991", "9007199254740991")]
    [InlineData("1E30", "1e+30")]
    [InlineData("4.50", "4.5")]
    [InlineData("2e-3", "0.002")]
    [InlineData("0.000000000000000000000000001", "1e-27")]
    [InlineData("333333333.33333329", "333333333.3333333")]
    [InlineData("1e21", "1e+21")]
    [InlineData("1e20", "100000000000000000000")]
    [InlineData("0.000001", "0.000001")]
    [InlineData("1e-7", "1e-7")]
    [InlineData("-1.5e-9", "-1.5e-9")]
    [InlineData("295147905179352830000.0", "295147905179352830000")]
    public void Canonicalize_WithNumber_FormatsAsEcmaScript(string json, string expected)
    {
        JsonCanonicalizer.Canonicalize(JsonDocument.Parse(json).RootElement).Should().Be(expected);
    }

    [Fact]
    public void Canonicalize_WithObject_SortsMembersAndEscapesStrings()
    {
        var json = """{ "b": [1, {"z":null,"a":true}], "\u20ac": "\u20ac$\u000F\nA'B\"\\/", "a": "" }""";

        JsonCanonicalizer.Canonicalize(JsonDocument.Parse(json).RootElement)
            .Should().Be("{\"a\":\"\",\"b\":[1,{\"a\":true,\"z\":null}],\"\u20ac\":\"\u20ac$\\u000f\\nA'B\\\"\\\\/\"}");
    }

    [Theory]
    [InlineData("{\"a\":1,\"a\":2}")]
    [InlineData("9007199254740993")]
    [InlineData("1e400")]
    [InlineData("\"\\ud800\"")]
    public void Canonicalize_WithValueThatHasNoCanonicalForm_Throws(string json)
    {
        var act = () => JsonCanonicalizer.Canonicalize(JsonDocument.Parse(json).RootElement);

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public async Task InMemoryKeyCustody_CreatesOneAsymmetricKeyPerAgent()
    {
        var custody = new InMemoryKeyCustodyProvider();

        (await custody.GetSigningAlgorithmAsync("a")).Should().Be(SecurityAlgorithms.EcdsaSha256);
        var keys = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => custody.GetSigningKeyAsync("a"))));
        keys.Distinct().Should().HaveCount(1);
        keys[0].KeyId.Should().NotBeNullOrEmpty();

        await custody.RotateKeyAsync("a");
        (await custody.GetSigningKeyAsync("a")).Should().NotBeSameAs(keys[0]);
    }

    [Fact]
    public async Task VerifyAsync_RecordsRejectionsWithReason()
    {
        var reasons = new System.Collections.Concurrent.ConcurrentBag<object?>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Name == "agent_trust.capability.rejected")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                reasons.Add(tag.Value);
            }
        });
        listener.Start();

        await _authority.Verifier.VerifyAsync(_authority.Sign(typ: "metrics-test"), _authority.Context());

        reasons.Should().Contain("invalid_token_type");
    }
}
