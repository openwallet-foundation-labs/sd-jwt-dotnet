using Microsoft.Extensions.Logging;
using SdJwt.Net.AgentTrust.Core;
using System.Text.Json;

namespace SdJwt.Net.AgentTrust.Policy;

/// <summary>
/// Turns the answer of a policy engine into a decision that can be acted on. Anything other than a clear
/// permit whose obligations are met is a denial.
/// </summary>
internal static class PolicyEnforcement
{
    internal const string EngineErrorCode = "policy_engine_error";

    private static readonly JsonSerializerOptions ClaimPathOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    internal static async Task<PolicyDecision> EvaluateAsync(
        IPolicyEngine engine,
        PolicyRequest request,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        PolicyDecision? decision;
        try
        {
            decision = await engine.EvaluateAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Policy evaluation failed.");
            return PolicyDecision.Deny("Policy evaluation failed.", EngineErrorCode);
        }

        if (decision is { IsPermitted: true, Effect: DecisionEffect.Permit })
        {
            return decision;
        }

        return (decision ?? new PolicyDecision()) with
        {
            IsPermitted = false,
            Effect = decision == null || decision.Effect == DecisionEffect.Permit ? DecisionEffect.Deny : decision.Effect,
            DenialReason = decision?.DenialReason ?? "The policy does not permit this operation.",
            DenialCode = decision?.DenialCode ?? decision?.ReasonCode ?? decision?.Effect switch
            {
                DecisionEffect.RequireApproval => "approval_required",
                DecisionEffect.StepUpRequired => "step_up_required",
                _ => "policy_denied"
            }
        };
    }

    /// <summary>
    /// Applies the obligations and required disclosures to what is known about the token.
    /// </summary>
    internal static PolicyDecision RequireObligations(
        PolicyDecision decision,
        CapabilityClaim capability,
        CapabilityContext context,
        bool hasProofOfPossession,
        bool hasRequestBinding,
        bool hasToolManifest,
        bool writesReceipts)
    {
        if (!decision.IsPermitted)
        {
            return decision;
        }

        PolicyDecision Unmet(string reason, string code) => decision with
        {
            IsPermitted = false,
            Effect = DecisionEffect.Deny,
            DenialReason = reason,
            DenialCode = code,
            ReasonCode = code
        };

        var disclosures = new List<string>(decision.Constraints?.RequiredDisclosures ?? Array.Empty<string>());
        foreach (var obligation in decision.Obligations ?? Array.Empty<PolicyObligation>())
        {
            disclosures.AddRange(obligation.RequiredDisclosures ?? Array.Empty<string>());
            if (obligation.RequireApproval)
            {
                return Unmet("The policy requires an approval.", "approval_required");
            }

            if (obligation.RequireProofOfPossession && !hasProofOfPossession)
            {
                return Unmet("The policy requires proof of possession.", "proof_of_possession_required");
            }

            if (obligation.RequireRequestBinding && !hasRequestBinding)
            {
                return Unmet("The policy requires request binding.", "request_binding_required");
            }

            if (obligation.RequireToolManifestBinding && !hasToolManifest)
            {
                return Unmet("The policy requires a verified tool manifest.", "tool_manifest_required");
            }

            if (obligation.RequireReceipt && !writesReceipts)
            {
                return Unmet("The policy requires an audit receipt.", "receipt_required");
            }
        }

        if (disclosures.Count > 0)
        {
            var claims = JsonSerializer.SerializeToElement(new
            {
                cap = capability,
                ctx = context
            }, ClaimPathOptions);
            var missing = disclosures.FirstOrDefault(path => !IsPresent(claims, path));
            if (missing != null)
            {
                return Unmet($"The policy requires the claim '{missing}'.", "disclosure_required");
            }
        }

        return decision;
    }

    internal static CapabilityClaim Narrow(CapabilityClaim capability, PolicyDecision decision)
        => capability with
        {
            Limits = CapabilityLimits.Intersect(capability.Limits, decision.Constraints?.Limits)
        };

    private static bool IsPresent(JsonElement claims, string path)
    {
        var current = claims;
        foreach (var name in path.Split('.'))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out current))
            {
                return false;
            }
        }

        return current.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => false,
            JsonValueKind.String => !string.IsNullOrWhiteSpace(current.GetString()),
            _ => true
        };
    }
}
