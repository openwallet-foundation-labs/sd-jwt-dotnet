namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Freshness rule shared by DPoP proofs and Key Binding JWTs.
/// </summary>
internal static class ProofFreshness
{
    /// <summary>
    /// Checks that a proof was created recently and not in the future.
    /// </summary>
    /// <param name="issuedAt">The <c>iat</c> value in Unix seconds.</param>
    /// <param name="maxAge">Maximum accepted age.</param>
    /// <param name="clockSkew">Accepted clock difference in either direction.</param>
    /// <param name="expiresAt">First instant at which the proof is no longer accepted.</param>
    /// <returns>True when the proof is fresh.</returns>
    internal static bool IsFresh(long issuedAt, TimeSpan maxAge, TimeSpan clockSkew, out DateTimeOffset expiresAt)
    {
        expiresAt = DateTimeOffset.MinValue;
        if (issuedAt < 0 || issuedAt > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            return false;
        }

        var created = DateTimeOffset.FromUnixTimeSeconds(issuedAt);
        var now = DateTimeOffset.UtcNow;
        if (created - now > clockSkew || now - created >= maxAge + clockSkew)
        {
            return false;
        }

        expiresAt = created + maxAge + clockSkew;
        return true;
    }
}
