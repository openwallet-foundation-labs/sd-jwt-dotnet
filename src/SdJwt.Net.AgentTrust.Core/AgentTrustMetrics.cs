using System.Diagnostics.Metrics;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// OpenTelemetry metrics for Agent Trust Kit operations.
/// Subscribe via <c>MeterProviderBuilder.AddMeter("SdJwt.Net.AgentTrust")</c>.
/// </summary>
public static class AgentTrustMetrics
{
    /// <summary>
    /// Meter name for Agent Trust Kit metrics.
    /// </summary>
    public const string MeterName = "SdJwt.Net.AgentTrust";

    private static readonly Meter Meter = new(MeterName, "1.0.0");

    private static readonly Counter<long> TokensMinted = Meter.CreateCounter<long>(
        "agent_trust.capability.minted",
        description: "Number of capability tokens minted.");

    private static readonly Counter<long> TokensVerified = Meter.CreateCounter<long>(
        "agent_trust.capability.verified",
        description: "Number of capability tokens verified.");

    private static readonly Counter<long> TokensRejected = Meter.CreateCounter<long>(
        "agent_trust.capability.rejected",
        description: "Number of capability tokens rejected.");

    private static readonly Counter<long> PolicyEvaluations = Meter.CreateCounter<long>(
        "agent_trust.policy.evaluated",
        description: "Number of policy evaluations.");

    private static readonly Counter<long> PolicyDenials = Meter.CreateCounter<long>(
        "agent_trust.policy.denials",
        description: "Number of policy denials.");

    private static readonly Counter<long> ReplayDetected = Meter.CreateCounter<long>(
        "agent_trust.replay.detected",
        description: "Number of replay attempts detected.");

    private static readonly Counter<long> PopFailed = Meter.CreateCounter<long>(
        "agent_trust.pop.failed",
        description: "Number of proof-of-possession validation failures.");

    private static readonly Counter<long> RequestBindingFailed = Meter.CreateCounter<long>(
        "agent_trust.request_binding.failed",
        description: "Number of request binding validation failures.");

    private static readonly Counter<long> ReceiptWritten = Meter.CreateCounter<long>(
        "agent_trust.receipt.written",
        description: "Number of audit receipts written.");

    private static readonly Histogram<double> MintDuration = Meter.CreateHistogram<double>(
        "agent_trust.mint.duration",
        unit: "ms",
        description: "Duration of capability token minting in milliseconds.");

    private static readonly Histogram<double> VerifyDuration = Meter.CreateHistogram<double>(
        "agent_trust.verify.duration",
        unit: "ms",
        description: "Duration of capability token verification in milliseconds.");

    /// <summary>
    /// Records a minted token.
    /// </summary>
    /// <param name="tool">The tool name.</param>
    /// <param name="action">The action name.</param>
    /// <param name="durationMs">Mint duration in milliseconds.</param>
    public static void RecordMint(string tool, string action, double? durationMs = null)
    {
        TokensMinted.Add(1, Tag("tool", tool), Tag("action", action));
        if (durationMs.HasValue)
        {
            MintDuration.Record(durationMs.Value, Tag("tool", tool));
        }
    }

    /// <summary>
    /// Records the outcome of a verification. A rejection is tagged with its reason only, because the
    /// claims of a rejected token may come from an untrusted caller.
    /// </summary>
    /// <param name="result">The verification result.</param>
    /// <param name="durationMs">Verification duration in milliseconds.</param>
    public static void RecordVerify(CapabilityVerificationResult result, double? durationMs = null)
    {
        if (result == null)
        {
            throw new ArgumentNullException(nameof(result));
        }

        if (result.IsValid)
        {
            TokensVerified.Add(1, Tag("tool", result.Capability?.Tool), Tag("action", result.Capability?.Action));
        }
        else
        {
            var reason = Tag("reason", result.ErrorCode);
            TokensRejected.Add(1, reason, Tag("kind", result.FailureKind.ToString()));
            switch (result.ErrorCode)
            {
                case "replay_detected":
                case "proof_replayed":
                    ReplayDetected.Add(1, reason);
                    break;
                case "missing_request_binding":
                case "incomplete_request_binding":
                case "request_binding_mismatch":
                    RequestBindingFailed.Add(1, reason);
                    break;
                default:
                    if (result.FailureKind == CapabilityFailureKind.InvalidProof)
                    {
                        PopFailed.Add(1, reason);
                    }

                    break;
            }
        }

        if (durationMs.HasValue)
        {
            VerifyDuration.Record(durationMs.Value, Tag("valid", result.IsValid));
        }
    }

    /// <summary>
    /// Records a policy evaluation event.
    /// </summary>
    /// <param name="permitted">Whether the policy evaluation permitted the action.</param>
    /// <param name="tool">The tool name.</param>
    /// <param name="action">The action name.</param>
    /// <param name="policyId">The policy identifier.</param>
    public static void RecordPolicyEvaluation(bool permitted, string tool, string action, string? policyId = null)
    {
        PolicyEvaluations.Add(1,
            Tag("tool", tool), Tag("action", action), Tag("policy_id", policyId), Tag("effect", permitted ? "permit" : "deny"));
        if (!permitted)
        {
            PolicyDenials.Add(1, Tag("tool", tool), Tag("action", action));
        }
    }

    /// <summary>
    /// Records an audit receipt write event.
    /// </summary>
    /// <param name="decision">The decision the receipt records.</param>
    /// <param name="written">Whether the receipt was written.</param>
    public static void RecordReceiptWritten(ReceiptDecision decision, bool written)
        => ReceiptWritten.Add(1, Tag("decision", decision.ToString()), Tag("result", written ? "success" : "failure"));

    private static KeyValuePair<string, object?> Tag(string name, object? value) => new(name, value ?? "unknown");
}
