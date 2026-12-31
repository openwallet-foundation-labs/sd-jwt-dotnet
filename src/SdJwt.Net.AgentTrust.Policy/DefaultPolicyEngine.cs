using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SdJwt.Net.AgentTrust.Core;

namespace SdJwt.Net.AgentTrust.Policy;

/// <summary>
/// Default rule-based policy engine.
/// </summary>
public class DefaultPolicyEngine : IPolicyEngine
{
    private readonly IReadOnlyList<PolicyRule> _rules;
    private readonly ILogger<DefaultPolicyEngine> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultPolicyEngine"/> class.
    /// </summary>
    /// <param name="rules">Rules, evaluated by priority. A request that matches none is denied.</param>
    /// <param name="logger">Optional logger.</param>
    /// <exception cref="ArgumentException">A rule has no effect, or no agent, tool or action pattern.</exception>
    public DefaultPolicyEngine(IReadOnlyList<PolicyRule> rules, ILogger<DefaultPolicyEngine>? logger = null)
    {
        _rules = rules?.OrderByDescending(r => r.Priority).ToArray()
            ?? throw new ArgumentNullException(nameof(rules));
        foreach (var rule in _rules)
        {
            // An empty pattern matches nothing, which would silently switch off a deny rule.
            if (rule.Effect == null || string.IsNullOrEmpty(rule.AgentPattern) ||
                string.IsNullOrEmpty(rule.ToolPattern) || string.IsNullOrEmpty(rule.ActionPattern))
            {
                throw new ArgumentException(
                    $"Rule '{rule.Name}' needs an effect and an agent, tool and action pattern. Use '*' to match any value.",
                    nameof(rules));
            }
        }

        _logger = logger ?? NullLogger<DefaultPolicyEngine>.Instance;
    }

    /// <inheritdoc/>
    public Task<PolicyDecision> EvaluateAsync(PolicyRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        if (request.DelegationChain != null)
        {
            if (request.DelegationChain.Depth > request.DelegationChain.MaxDepth)
            {
                return Task.FromResult(PolicyDecision.Deny("Delegation depth exceeded.", "delegation_depth_exceeded"));
            }

            if (request.DelegationChain.AllowedActions != null && request.DelegationChain.AllowedActions.Count > 0)
            {
                var allowed = request.DelegationChain.AllowedActions.Any(a => string.Equals(a, request.Action, StringComparison.Ordinal));
                if (!allowed)
                {
                    return Task.FromResult(PolicyDecision.Deny("Action not allowed by delegation.", "delegation_action_denied"));
                }
            }
        }

        foreach (var rule in _rules)
        {
            if (!Matches(rule, request))
            {
                continue;
            }

            _logger.LogDebug("Policy rule matched: {RuleName}", rule.Name);
            var decision = rule.Effect == PolicyEffect.Allow
                ? PolicyDecision.Permit(rule.Constraints)
                : PolicyDecision.Deny($"Denied by rule '{rule.Name}'.", "policy_denied");
            decision.PolicyId = rule.Name;
            return Task.FromResult(WithId(decision));
        }

        return Task.FromResult(WithId(PolicyDecision.Deny("No matching allow rule.", "policy_no_match")));
    }

    private static PolicyDecision WithId(PolicyDecision decision)
    {
        decision.DecisionId = Guid.NewGuid().ToString("N");
        return decision;
    }

    private static bool Matches(PolicyRule rule, PolicyRequest request)
    {
        // Rules fail closed: an allow rule must cover the whole request, while a deny rule applies when it
        // covers any part of it.
        var isAllow = rule.Effect == PolicyEffect.Allow;
        Func<string, string, bool> matches = isAllow ? WildcardPattern.Covers : WildcardPattern.Overlaps;

        if (rule.DelegatedByPattern != null)
        {
            var chain = request.DelegationChain;
            if (chain == null ||
                !matches(rule.DelegatedByPattern, string.IsNullOrEmpty(chain.DelegatedBy) ? "*" : chain.DelegatedBy) ||
                (isAllow && chain.Depth > rule.MaxDelegationDepth))
            {
                return false;
            }
        }

        return matches(rule.AgentPattern, request.AgentId) &&
            matches(rule.ToolPattern, request.Tool) &&
            matches(rule.ActionPattern, request.Action) &&
            (rule.ResourcePattern == null || MatchesResource(rule.ResourcePattern, request.Resource, isAllow));
    }

    private static bool MatchesResource(string pattern, string? resource, bool isAllow)
    {
        // No resource means the request is not limited to one. A trailing slash means everything below it.
        var requested = string.IsNullOrEmpty(resource) ? "*" : resource.EndsWith('/') ? resource + "*" : resource;
        if (!isAllow)
        {
            return WildcardPattern.Overlaps(pattern, requested);
        }

        // "customers/*" does not allow "customers/../admin". See ResourceScope, which decides the same for tokens.
        return pattern == "*" || string.Equals(pattern, resource, StringComparison.Ordinal) ||
            (WildcardPattern.Covers(pattern, requested) && !ResourceScope.MayLeavePrefix(requested));
    }
}
