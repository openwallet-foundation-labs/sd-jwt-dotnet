namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Store for checking whether tokens, agents, tools, or other entities
/// have been revoked. The verifier consults it when one is supplied, and rejects the token when it does not answer.
/// </summary>
public interface IRevocationStore
{
    /// <summary>
    /// Checks whether any of the identifiers in the check have been revoked.
    /// Returns true if revoked, false if active.
    /// </summary>
    Task<bool> IsRevokedAsync(
        RevocationCheck check,
        CancellationToken cancellationToken = default);
}
