using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SdJwt.Net.AgentTrust.Core;
using System.Diagnostics;

namespace SdJwt.Net.AgentTrust.Policy;

/// <summary>
/// Verifies a capability token, evaluates the policy for the call, and records the decision. A call is
/// allowed only when all three succeed. A policy denial does not use up the token.
/// </summary>
public class PolicyEnforcedVerifier
{
    private readonly CapabilityTokenVerifier _verifier;
    private readonly IPolicyEngine _policyEngine;
    private readonly IReceiptWriter _receiptWriter;
    private readonly ILogger<PolicyEnforcedVerifier> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PolicyEnforcedVerifier"/> class.
    /// </summary>
    /// <param name="verifier">Token verifier.</param>
    /// <param name="policyEngine">Policy engine.</param>
    /// <param name="receiptWriter">Writer that records every decision.</param>
    /// <param name="logger">Optional logger.</param>
    public PolicyEnforcedVerifier(
        CapabilityTokenVerifier verifier,
        IPolicyEngine policyEngine,
        IReceiptWriter receiptWriter,
        ILogger<PolicyEnforcedVerifier>? logger = null)
    {
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _receiptWriter = receiptWriter ?? throw new ArgumentNullException(nameof(receiptWriter));
        _logger = logger ?? NullLogger<PolicyEnforcedVerifier>.Instance;
    }

    /// <summary>
    /// Verifies and authorizes one token.
    /// </summary>
    /// <param name="token">Capability token.</param>
    /// <param name="context">Verification context.</param>
    /// <param name="configureRequest">Optional step that adds data to the policy request, such as the user.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result. Its limits are the lower of the token's and the policy's.</returns>
    public Task<CapabilityVerificationResult> VerifyAsync(
        string token,
        AgentTrustVerificationContext context,
        Action<PolicyRequest>? configureRequest = null,
        CancellationToken cancellationToken = default)
        => VerifyAsync(
            (enforced, ct) => _verifier.VerifyAsync(token, enforced, ct), context, configureRequest, cancellationToken);

    /// <summary>
    /// Runs a custom verification, such as one of a delegation chain, with policy evaluation and a receipt.
    /// </summary>
    /// <param name="verify">Verification to run. It must use the context it is given.</param>
    /// <param name="context">Verification context.</param>
    /// <param name="configureRequest">Optional step that adds data to the policy request, such as the user.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result. Its limits are the lower of the token's and the policy's.</returns>
    public async Task<CapabilityVerificationResult> VerifyAsync(
        Func<AgentTrustVerificationContext, CancellationToken, Task<CapabilityVerificationResult>> verify,
        AgentTrustVerificationContext context,
        Action<PolicyRequest>? configureRequest = null,
        CancellationToken cancellationToken = default)
    {
        if (verify == null)
        {
            throw new ArgumentNullException(nameof(verify));
        }

        if (context == null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        var stopwatch = Stopwatch.StartNew();
        PolicyDecision? decision = null;
        var result = await verify(
            context with
            {
                Authorize = async (verified, ct) =>
                {
                    if (context.Authorize != null)
                    {
                        verified = await context.Authorize(verified, ct).ConfigureAwait(false);
                        if (!verified.IsValid)
                        {
                            return verified;
                        }
                    }

                    decision = await DecideAsync(verified, configureRequest, ct).ConfigureAwait(false);
                    return Apply(verified, decision);
                }
            },
            cancellationToken).ConfigureAwait(false);

        if (result.IsValid && decision is not { IsPermitted: true })
        {
            result = CapabilityVerificationResult.Failure(
                "The policy was not evaluated.", "policy_not_evaluated", CapabilityFailureKind.Configuration);
        }

        return await RecordAsync(result, decision, context, stopwatch.ElapsedMilliseconds).ConfigureAwait(false);
    }

    private async Task<PolicyDecision> DecideAsync(
        CapabilityVerificationResult verified,
        Action<PolicyRequest>? configureRequest,
        CancellationToken cancellationToken)
    {
        var request = PolicyRequestFactory.Create(
            verified.Issuer!, verified.Capability!, verified.Context!, verified.Delegation);
        configureRequest?.Invoke(request);

        var decision = PolicyEnforcement.RequireObligations(
            await PolicyEnforcement.EvaluateAsync(_policyEngine, request, _logger, cancellationToken).ConfigureAwait(false),
            verified.Capability!,
            verified.Context!,
            hasProofOfPossession: verified.ProofType != null,
            hasRequestBinding: verified.RequestBindingVerified,
            hasToolManifest: verified.ToolManifestVerified,
            writesReceipts: true);
        AgentTrustMetrics.RecordPolicyEvaluation(decision.IsPermitted, request.Tool, request.Action, decision.PolicyId);
        return decision;
    }

    private static CapabilityVerificationResult Apply(CapabilityVerificationResult verified, PolicyDecision decision)
    {
        if (!decision.IsPermitted)
        {
            return CapabilityVerificationResult.Failure(
                decision.DenialReason ?? "Denied by policy.",
                decision.DenialCode ?? "policy_denied",
                decision.DenialCode == PolicyEnforcement.EngineErrorCode
                    ? CapabilityFailureKind.Unavailable
                    : CapabilityFailureKind.InsufficientScope);
        }

        if (verified.ExpiresAt - verified.IssuedAt > decision.Constraints?.MaxTokenLifetime)
        {
            return CapabilityVerificationResult.Failure(
                "The token lifetime exceeds the policy maximum.", "policy_lifetime_exceeded",
                CapabilityFailureKind.InsufficientScope);
        }

        return verified with
        {
            Capability = PolicyEnforcement.Narrow(verified.Capability!, decision)
        };
    }

    private async Task<CapabilityVerificationResult> RecordAsync(
        CapabilityVerificationResult result,
        PolicyDecision? decision,
        AgentTrustVerificationContext context,
        long durationMs)
    {
        var receipt = new AuditReceipt
        {
            TokenId = result.TokenId ?? string.Empty,
            Timestamp = DateTimeOffset.UtcNow,
            Decision = result.IsValid ? ReceiptDecision.Allow : ReceiptDecision.Deny,
            Tool = result.Capability?.Tool ?? context.ExpectedToolId ?? string.Empty,
            Action = result.Capability?.Action ?? context.ExpectedAction ?? string.Empty,
            CorrelationId = result.Context?.CorrelationId ?? string.Empty,
            AgentId = result.Issuer,
            TenantId = result.Context?.TenantId,
            PolicyId = decision?.PolicyId,
            PolicyVersion = decision?.PolicyVersion,
            InputHash = context.McpCall?.ArgumentsHash,
            ProofType = result.ProofType,
            DenyReason = result.IsValid ? null : $"{result.ErrorCode}: {result.Error}",
            DurationMs = durationMs
        };

        try
        {
            // The decision is made, so the caller going away does not cancel its record.
            await _receiptWriter.WriteAsync(receipt, CancellationToken.None).ConfigureAwait(false);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An audit receipt could not be written.");
            return result.IsValid
                ? result with
                {
                    IsValid = false,
                    Error = "The decision could not be recorded.",
                    ErrorCode = "receipt_unavailable",
                    FailureKind = CapabilityFailureKind.Unavailable
                }
                : result;
        }
    }
}
