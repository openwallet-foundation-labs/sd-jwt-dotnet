using System.Diagnostics.Metrics;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.OpenTelemetry;
using Xunit;

namespace SdJwt.Net.AgentTrust.OpenTelemetry.Tests;

public class AgentTrustMetricsTests
{
    [Fact]
    public void RecordMint_CountsTheToolAndTheDuration()
    {
        using var meter = new Recorder();
        AgentTrustMetrics.RecordMint("mint-test", "Read", 42.5);

        meter.Values("agent_trust.capability.minted", "tool", "mint-test").Should().Equal(1);
        meter.Values("agent_trust.mint.duration", "tool", "mint-test").Should().Equal(42.5);
    }

    [Fact]
    public void RecordVerify_WithValidResult_CountsTheTool()
    {
        using var meter = new Recorder();
        AgentTrustMetrics.RecordVerify(CapabilityVerificationResult.Success(
            new CapabilityClaim { Tool = "verify-test", Action = "Read" }, new CapabilityContext(), "id", "issuer"), 1);

        meter.Values("agent_trust.capability.verified", "tool", "verify-test").Should().Equal(1);
    }

    [Theory]
    [InlineData("replay_detected", CapabilityFailureKind.InvalidToken, "agent_trust.replay.detected")]
    [InlineData("request_binding_mismatch", CapabilityFailureKind.InvalidToken, "agent_trust.request_binding.failed")]
    [InlineData("test_bad_proof", CapabilityFailureKind.InvalidProof, "agent_trust.pop.failed")]
    public void RecordVerify_WithRejection_CountsTheReason(string code, CapabilityFailureKind kind, string counter)
    {
        using var meter = new Recorder();
        AgentTrustMetrics.RecordVerify(CapabilityVerificationResult.Failure("no", code, kind));

        meter.Values("agent_trust.capability.rejected", "reason", code).Should().Equal(1);
        meter.Values(counter, "reason", code).Should().Equal(1);
    }

    [Fact]
    public void RecordPolicyEvaluation_CountsDenialsSeparately()
    {
        using var meter = new Recorder();
        AgentTrustMetrics.RecordPolicyEvaluation(true, "policy-test", "Read");
        AgentTrustMetrics.RecordPolicyEvaluation(false, "policy-test", "Read");

        meter.Values("agent_trust.policy.evaluated", "tool", "policy-test").Should().HaveCount(2);
        meter.Values("agent_trust.policy.denials", "tool", "policy-test").Should().HaveCount(1);
    }

    [Fact]
    public void MeterName_ShouldBeCorrect()
    {
        AgentTrustMetrics.MeterName.Should().Be("SdJwt.Net.AgentTrust");
    }

    private sealed class Recorder : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly List<(string Name, double Value, KeyValuePair<string, object?>[] Tags)> _seen = [];

        public Recorder()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == AgentTrustMetrics.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Add(i, v, tags));
            _listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Add(i, v, tags));
            _listener.Start();
        }

        public IEnumerable<double> Values(string name, string tag, string value)
        {
            lock (_seen)
            {
                return _seen.Where(m => m.Name == name && m.Tags.Any(t => t.Key == tag && Equals(t.Value, value)))
                    .Select(m => m.Value).ToArray();
            }
        }

        public void Dispose() => _listener.Dispose();

        private void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            lock (_seen)
            {
                _seen.Add((instrument.Name, value, tags.ToArray()));
            }
        }
    }
}

public class TelemetryReceiptWriterTests
{
    [Fact]
    public async Task WriteAsync_WithAllowReceipt_RecordsMetricsAndDelegates()
    {
        var innerWriter = new TestReceiptWriter();
        var writer = new TelemetryReceiptWriter(innerWriter);

        var receipt = new AuditReceipt
        {
            TokenId = "tok-1",
            Timestamp = DateTimeOffset.UtcNow,
            Decision = ReceiptDecision.Allow,
            Tool = "Weather",
            Action = "Read",
            CorrelationId = "corr-1"
        };

        await writer.WriteAsync(receipt);

        innerWriter.WrittenReceipts.Should().ContainSingle();
        innerWriter.WrittenReceipts[0].TokenId.Should().Be("tok-1");
    }

    [Fact]
    public async Task WriteAsync_WithDenyReceipt_RecordsMetricsAndDelegates()
    {
        var innerWriter = new TestReceiptWriter();
        var writer = new TelemetryReceiptWriter(innerWriter);

        var receipt = new AuditReceipt
        {
            TokenId = "tok-2",
            Timestamp = DateTimeOffset.UtcNow,
            Decision = ReceiptDecision.Deny,
            Tool = "Calendar",
            Action = "Write",
            CorrelationId = "corr-2",
            DenyReason = "Policy denied"
        };

        await writer.WriteAsync(receipt);

        innerWriter.WrittenReceipts.Should().ContainSingle();
        innerWriter.WrittenReceipts[0].Decision.Should().Be(ReceiptDecision.Deny);
    }

    [Fact]
    public async Task WriteAsync_WithNoInner_DoesNotThrow()
    {
        var writer = new TelemetryReceiptWriter();

        var receipt = new AuditReceipt
        {
            TokenId = "tok-3",
            Timestamp = DateTimeOffset.UtcNow,
            Decision = ReceiptDecision.Allow,
            Tool = "Weather",
            Action = "Read",
            CorrelationId = "corr-3"
        };

        var act = async () => await writer.WriteAsync(receipt);
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task AddAgentTrustReceiptWriter_WrapsTheHostsWriter()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IReceiptWriter, LoggingReceiptWriter>();
        services.AddAgentTrustReceiptWriter<TestReceiptWriter>();
        var provider = services.BuildServiceProvider();

        var writer = provider.GetServices<IReceiptWriter>().Should().ContainSingle().Which;
        writer.Should().BeOfType<TelemetryReceiptWriter>();
        await writer.WriteAsync(new AuditReceipt { TokenId = "tok", Tool = "Weather", Action = "Read" });
        provider.GetRequiredService<TestReceiptWriter>().WrittenReceipts.Should().ContainSingle();
    }

    private class TestReceiptWriter : IReceiptWriter
    {
        public List<AuditReceipt> WrittenReceipts { get; } = new();

        public Task WriteAsync(AuditReceipt receipt, CancellationToken cancellationToken = default)
        {
            WrittenReceipts.Add(receipt);
            return Task.CompletedTask;
        }
    }
}
