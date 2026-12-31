using SdJwt.Net.AgentTrust.Core;

namespace SdJwt.Net.AgentTrust.Policy;

/// <summary>
/// Builder for policy rules.
/// </summary>
public class PolicyBuilder
{
    private readonly List<PolicyRule> _rules = [];

    /// <summary>
    /// Adds allow rule.
    /// </summary>
    public PolicyBuilder Allow(
        string agentPattern,
        string toolPattern,
        string actionPattern,
        Action<PolicyConstraintsBuilder>? constraints = null)
    {
        var builder = new PolicyConstraintsBuilder();
        constraints?.Invoke(builder);

        _rules.Add(new PolicyRule
        {
            Name = $"allow:{agentPattern}:{toolPattern}:{actionPattern}",
            AgentPattern = agentPattern,
            ToolPattern = toolPattern,
            ActionPattern = actionPattern,
            Effect = PolicyEffect.Allow,
            Constraints = builder.Build(),
            Priority = 0
        });

        return this;
    }

    /// <summary>
    /// Adds deny rule.
    /// </summary>
    public PolicyBuilder Deny(string agentPattern, string toolPattern, string actionPattern)
    {
        _rules.Add(new PolicyRule
        {
            Name = $"deny:{agentPattern}:{toolPattern}:{actionPattern}",
            AgentPattern = agentPattern,
            ToolPattern = toolPattern,
            ActionPattern = actionPattern,
            Effect = PolicyEffect.Deny,
            Priority = 100
        });

        return this;
    }

    /// <summary>
    /// Allows one agent to act under authority that another agent delegated to it. The rule applies only to
    /// delegated requests, so it does not change what the agent can do on its own authority.
    /// </summary>
    /// <param name="fromAgent">Pattern for the agent that granted the authority.</param>
    /// <param name="toAgent">Pattern for the agent that uses it.</param>
    /// <param name="maxDepth">Deepest delegation permitted.</param>
    /// <param name="constraints">Optional restrictions, such as the actions permitted.</param>
    /// <returns>This builder.</returns>
    public PolicyBuilder AllowDelegation(
        string fromAgent,
        string toAgent,
        int maxDepth = 1,
        Action<DelegationConstraintsBuilder>? constraints = null)
    {
        var delegationBuilder = new DelegationConstraintsBuilder(maxDepth);
        constraints?.Invoke(delegationBuilder);
        var allowedActions = delegationBuilder.AllowedActions;

        var delegationConstraints = new PolicyConstraints
        {
            RequiredDisclosures = ["ctx.correlationId"],
            Limits = null,
            MaxTokenLifetime = TimeSpan.FromSeconds(60)
        };

        var actions = allowedActions.Count > 0 ? allowedActions : ["*"];
        foreach (var action in actions)
        {
            _rules.Add(new PolicyRule
            {
                Name = $"allow-delegation:{fromAgent}:{toAgent}:{action}",
                AgentPattern = toAgent,
                ToolPattern = "*",
                ActionPattern = action,
                DelegatedByPattern = fromAgent,
                MaxDelegationDepth = maxDepth,
                Effect = PolicyEffect.Allow,
                Priority = 5,
                Constraints = delegationConstraints
            });
        }

        // Anything else this agent asks for under the delegated authority is denied, even when a rule
        // permits it on the agent's own authority.
        _rules.Add(new PolicyRule
        {
            Name = $"deny-delegation:{fromAgent}:{toAgent}",
            AgentPattern = toAgent,
            ToolPattern = "*",
            ActionPattern = "*",
            DelegatedByPattern = fromAgent,
            Effect = PolicyEffect.Deny,
            Priority = 4
        });

        return this;
    }

    /// <summary>
    /// Builds rules.
    /// </summary>
    public IReadOnlyList<PolicyRule> Build()
    {
        return _rules
            .OrderByDescending(r => r.Priority)
            .ToArray();
    }
}


