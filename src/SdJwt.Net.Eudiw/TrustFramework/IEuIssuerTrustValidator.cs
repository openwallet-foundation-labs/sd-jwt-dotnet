using SdJwt.Net.Wallet.Core;

namespace SdJwt.Net.Eudiw.TrustFramework;

/// <summary>
/// Decides whether a credential was issued by a provider in the EU trust framework.
/// </summary>
public interface IEuIssuerTrustValidator
{
    /// <summary>
    /// Validates the issuer of a credential.
    /// </summary>
    /// <remarks>
    /// Verify the signature of <see cref="StoredCredential.RawCredential"/> with a key or certificate that chains to a
    /// trust anchor from a trusted list. <see cref="StoredCredential.Issuer"/> and the other properties are unverified
    /// and may be missing, so never base trust on them alone.
    /// </remarks>
    /// <param name="credential">The credential to validate. It has not been stored yet.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The trust validation result.</returns>
    Task<EuTrustValidationResult> ValidateAsync(
        StoredCredential credential,
        CancellationToken cancellationToken = default);
}
