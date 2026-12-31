namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Records identifiers that were used, so a token or proof is accepted once.
/// </summary>
public interface INonceStore
{
    /// <summary>
    /// Records an identifier as used. Implementations must check and record in one atomic step, across
    /// every instance of the service. An exception makes verification fail.
    /// </summary>
    /// <param name="tokenId">Opaque identifier.</param>
    /// <param name="expiry">When the record is no longer needed. It must be kept until then.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True when the identifier was not recorded before.</returns>
    Task<bool> TryMarkAsUsedAsync(string tokenId, DateTimeOffset expiry, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks if an identifier was recorded.
    /// </summary>
    Task<bool> IsUsedAsync(string tokenId, CancellationToken cancellationToken = default);
}
