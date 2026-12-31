namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Validates SD-JWT Key Binding (SD-JWT+KB) proofs.
/// </summary>
public interface ISdJwtKeyBindingValidator
{
    /// <summary>
    /// Validates the key binding JWT in an SD-JWT+KB presentation.
    /// </summary>
    /// <param name="sdJwtPresentation">The full SD-JWT+KB presentation string.</param>
    /// <param name="verifiedIssuerJwt">
    /// Compact issuer-signed JWT whose signature the caller has already verified. The presentation must
    /// contain exactly this JWT, because the holder key is read from it.
    /// </param>
    /// <param name="expectedAudience">Expected audience in the KB-JWT.</param>
    /// <param name="expectedNonce">Nonce the server supplied, when it supplied one.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// Proof validation result. A success sets <see cref="ProofValidationResult.ProofId"/> and
    /// <see cref="ProofValidationResult.ProofExpiresAt"/>; the caller must reject a proof it has already accepted.
    /// </returns>
    Task<ProofValidationResult> ValidateAsync(
        string sdJwtPresentation,
        string verifiedIssuerJwt,
        string expectedAudience,
        string? expectedNonce = null,
        CancellationToken cancellationToken = default);
}
