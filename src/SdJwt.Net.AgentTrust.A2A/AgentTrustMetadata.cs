namespace SdJwt.Net.AgentTrust.A2A;

/// <summary>
/// Trust metadata one agent gives another: its identifier, keys and delegation limits.
/// This is not an A2A AgentCard, which has different required members. To publish it with a card, put it in
/// the parameters of an extension the card declares. The metadata is a claim by the agent, so do not trust
/// a key or issuer only because it is listed here.
/// </summary>
public record AgentTrustMetadata
{
    /// <summary>
    /// Unique agent identifier (e.g., <c>agent://alpha</c>).
    /// </summary>
    public string AgentId { get; set; } = string.Empty;

    /// <summary>
    /// Human-readable agent name.
    /// </summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Agent description.
    /// </summary>
    public string? Description
    {
        get; set;
    }

    /// <summary>
    /// Agent version.
    /// </summary>
    public string? Version
    {
        get; set;
    }

    /// <summary>
    /// Capability URIs this agent can perform (e.g., <c>Weather.Read</c>).
    /// </summary>
    public IReadOnlyList<string> Capabilities { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Endpoint for trust metadata and JWKS discovery.
    /// </summary>
    public string? TrustEndpoint
    {
        get; set;
    }

    /// <summary>
    /// JWKS URI for verifying tokens issued by this agent.
    /// </summary>
    public string? JwksUri
    {
        get; set;
    }

    /// <summary>
    /// Maximum delegation depth this agent accepts.
    /// </summary>
    public int MaxDelegationDepth { get; set; } = 3;

    /// <summary>
    /// Whether this agent supports receiving delegation tokens.
    /// </summary>
    public bool SupportsDelegation { get; set; } = true;

    /// <summary>
    /// Tenant identifier for multi-tenant environments.
    /// </summary>
    public string? TenantId
    {
        get; set;
    }
}
