using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SdJwt.Net.AgentTrust.Core;
using System.Diagnostics;

namespace SdJwt.Net.AgentTrust.Policy;

/// <summary>
/// Mints capability tokens that a policy permits. The token never exceeds what the policy allows: its
/// lifetime and limits are lowered to the policy's constraints, and unmet obligations deny the request.
/// </summary>
public class PolicyEnforcedMinter
{
    private readonly IPolicyEngine _policyEngine;
    private readonly IReceiptWriter? _receiptWriter;
    private readonly ILogger<PolicyEnforcedMinter> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PolicyEnforcedMinter"/> class.
    /// </summary>
    /// <param name="policyEngine">Policy engine.</param>
    /// <param name="receiptWriter">Optional writer that records every decision.</param>
    /// <param name="logger">Optional logger.</param>
    public PolicyEnforcedMinter(
        IPolicyEngine policyEngine,
        IReceiptWriter? receiptWriter = null,
        ILogger<PolicyEnforcedMinter>? logger = null)
    {
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _receiptWriter = receiptWriter;
        _logger = logger ?? NullLogger<PolicyEnforcedMinter>.Instance;
    }

    /// <summary>
    /// Evaluates the policy and mints the token.
    /// </summary>
    /// <param name="issuer">Token issuer.</param>
    /// <param name="options">Requested token contents.</param>
    /// <param name="configureRequest">Optional step that adds data to the policy request, such as the user.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The minted token.</returns>
    /// <exception cref="AgentTrustPolicyDeniedException">The policy does not permit the token.</exception>
    public async Task<CapabilityTokenResult> MintAsync(
        CapabilityTokenIssuer issuer,
        CapabilityTokenOptions options,
        Action<PolicyRequest>? configureRequest = null,
        CancellationToken cancellationToken = default)
    {
        if (issuer == null)
        {
            throw new ArgumentNullException(nameof(issuer));
        }

        if (options == null)
        {
            throw new ArgumentNullException(nameof(options));
        }

        var stopwatch = Stopwatch.StartNew();
        var request = PolicyRequestFactory.Create(options.Issuer, options.Capability, options.Context, options.Delegation);
        request.RequestBinding = options.RequestBinding;
        configureRequest?.Invoke(request);

        var decision = PolicyEnforcement.RequireObligations(
            await PolicyEnforcement.EvaluateAsync(_policyEngine, request, _logger, cancellationToken).ConfigureAwait(false),
            options.Capability,
            options.Context,
            hasProofOfPossession: options.SenderConstraint != null,
            hasRequestBinding: options.RequestBinding is { } binding &&
                (binding.BindsContent || binding.Method is "GET" or "HEAD" or "OPTIONS"),
            hasToolManifest: !string.IsNullOrWhiteSpace(options.Capability.ToolManifestHash),
            writesReceipts: _receiptWriter != null);
        AgentTrustMetrics.RecordPolicyEvaluation(decision.IsPermitted, request.Tool, request.Action, decision.PolicyId);

        if (!decision.IsPermitted)
        {
            await WriteDenialAsync(options, decision, stopwatch.ElapsedMilliseconds).ConfigureAwait(false);
            throw new AgentTrustPolicyDeniedException(
                $"Capability denied by policy: {decision.DenialReason}",
                decision.DenialCode ?? "policy_denied",
                decision.DecisionId);
        }

        var result = issuer.Mint(options with
        {
            Capability = PolicyEnforcement.Narrow(options.Capability, decision),
            Lifetime = decision.Constraints?.MaxTokenLifetime is { } maximum && maximum < options.Lifetime
                ? maximum
                : options.Lifetime
        });

        if (_receiptWriter != null)
        {
            // The token is handed out only after the decision is on record.
            await _receiptWriter.WriteAsync(
                CreateReceipt(options, decision, result.TokenId, stopwatch.ElapsedMilliseconds), CancellationToken.None)
                .ConfigureAwait(false);
        }

        return result;
    }

    private async Task WriteDenialAsync(CapabilityTokenOptions options, PolicyDecision decision, long durationMs)
    {
        if (_receiptWriter == null)
        {
            return;
        }

        try
        {
            await _receiptWriter.WriteAsync(
                CreateReceipt(options, decision, string.Empty, durationMs), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The receipt for a denied capability could not be written.");
        }
    }

    private static AuditReceipt CreateReceipt(
        CapabilityTokenOptions options,
        PolicyDecision decision,
        string tokenId,
        long durationMs)
        => new()
        {
            TokenId = tokenId,
            Timestamp = DateTimeOffset.UtcNow,
            Decision = decision.IsPermitted ? ReceiptDecision.Allow : ReceiptDecision.Deny,
            Tool = options.Capability.Tool,
            Action = options.Capability.Action,
            CorrelationId = options.Context.CorrelationId,
            AgentId = options.Issuer,
            TenantId = options.Context.TenantId,
            PolicyId = decision.PolicyId,
            PolicyVersion = decision.PolicyVersion,
            DenyReason = decision.IsPermitted ? null : $"{decision.DenialCode}: {decision.DenialReason}",
            DurationMs = durationMs
        };
}
