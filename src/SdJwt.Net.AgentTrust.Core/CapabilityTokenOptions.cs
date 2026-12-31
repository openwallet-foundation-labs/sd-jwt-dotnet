namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Options for minting a capability token.
/// </summary>
public record CapabilityTokenOptions
{
    /// <summary>
    /// Issuer identity.
    /// </summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>
    /// Target audience.
    /// </summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>
    /// Capability scope.
    /// </summary>
    public CapabilityClaim Capability { get; set; } = new();

    /// <summary>
    /// Correlation context.
    /// </summary>
    public CapabilityContext Context { get; set; } = new();

    /// <summary>
    /// Token lifetime.
    /// </summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Latest expiry the token may have. The expiry that <see cref="Lifetime"/> gives is lowered to it, so the
    /// token cannot outlive the grant it comes from.
    /// </summary>
    public DateTimeOffset? NotAfter
    {
        get; set;
    }

    /// <summary>
    /// Claims to make selectively disclosable, so a holder can withhold them from a later recipient.
    /// Allowed values are <c>ctx.correlationId</c>, <c>ctx.workflowId</c> and <c>ctx.stepId</c>. Claims that
    /// limit authority are never disclosable, because a holder could hide the limit.
    /// </summary>
    public IReadOnlyList<string>? DisclosableClaims
    {
        get; set;
    }

    /// <summary>
    /// Optional sender constraint for proof-of-possession binding (DPoP, mTLS).
    /// </summary>
    public SenderConstraint? SenderConstraint
    {
        get; set;
    }

    /// <summary>
    /// Optional HTTP request binding for request-level authorization.
    /// </summary>
    public RequestBinding? RequestBinding
    {
        get; set;
    }

    /// <summary>
    /// Optional delegation binding for chained delegation tokens.
    /// </summary>
    public DelegationBinding? Delegation
    {
        get; set;
    }
}

