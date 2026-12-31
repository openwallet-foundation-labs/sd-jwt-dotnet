namespace SdJwt.Net.AgentTrust.Policy;

/// <summary>
/// Rule definition. In a pattern, <c>*</c> matches any text, including none. Allow rules compare case
/// exactly. Deny rules ignore case, and also match a request that covers more than the pattern, such as a
/// request with no resource or with a wildcard action.
/// </summary>
public record PolicyRule
{
    /// <summary>
    /// Rule name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Agent wildcard pattern. Required.
    /// </summary>
    public string AgentPattern { get; set; } = string.Empty;

    /// <summary>
    /// Tool wildcard pattern. Required.
    /// </summary>
    public string ToolPattern { get; set; } = string.Empty;

    /// <summary>
    /// Action wildcard pattern. Required.
    /// </summary>
    public string ActionPattern { get; set; } = string.Empty;

    /// <summary>
    /// Optional resource wildcard pattern.
    /// </summary>
    public string? ResourcePattern
    {
        get; set;
    }

    /// <summary>
    /// Limits the rule to delegated requests whose delegating agent matches this wildcard pattern.
    /// Null applies the rule to every request.
    /// </summary>
    public string? DelegatedByPattern
    {
        get; set;
    }

    /// <summary>
    /// Deepest delegation an allow rule with <see cref="DelegatedByPattern"/> permits. Null sets no limit.
    /// </summary>
    public int? MaxDelegationDepth
    {
        get; set;
    }

    /// <summary>
    /// Rule effect. Required.
    /// </summary>
    public PolicyEffect? Effect
    {
        get; set;
    }

    /// <summary>
    /// Constraints for allow rules.
    /// </summary>
    public PolicyConstraints? Constraints
    {
        get; set;
    }

    /// <summary>
    /// Rule priority (higher first).
    /// </summary>
    public int Priority
    {
        get; set;
    }
}

