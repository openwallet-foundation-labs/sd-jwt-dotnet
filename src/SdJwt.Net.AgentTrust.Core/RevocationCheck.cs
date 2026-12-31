namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Check input for the revocation store.
/// The verifier fills in the identifiers the token carries.
/// </summary>
public sealed record RevocationCheck
{
    /// <summary>
    /// Token identifier (jti) to check.
    /// </summary>
    public string? TokenId
    {
        get; init;
    }

    /// <summary>
    /// Issuer to check.
    /// </summary>
    public string? Issuer
    {
        get; init;
    }

    /// <summary>
    /// Issuer key identifier to check.
    /// </summary>
    public string? KeyId
    {
        get; init;
    }

    /// <summary>
    /// Agent identifier to check.
    /// </summary>
    public string? AgentId
    {
        get; init;
    }

    /// <summary>
    /// Tool to check. When a token has a registry identifier too, the store is asked once for each.
    /// </summary>
    public string? ToolId
    {
        get; init;
    }

    /// <summary>
    /// Tenant identifier to check.
    /// </summary>
    public string? TenantId
    {
        get; init;
    }

    /// <summary>
    /// Workflow identifier to check.
    /// </summary>
    public string? WorkflowId
    {
        get; init;
    }

    /// <summary>
    /// Manifest hash to check.
    /// </summary>
    public string? ManifestHash
    {
        get; init;
    }
}
