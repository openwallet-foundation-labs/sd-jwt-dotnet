namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Carries proof-of-possession material for capability token verification.
/// Supports DPoP proofs, mTLS certificate thumbprints, and SD-JWT key binding.
/// </summary>
public sealed record ProofMaterial
{
    /// <summary>
    /// DPoP proof JWT from the <c>DPoP</c> or <c>Agent-Capability-DPoP</c> header.
    /// </summary>
    public string? DpopProof
    {
        get; init;
    }

    /// <summary>
    /// SHA-256 thumbprint of the client certificate the TLS layer authenticated, from
    /// <see cref="MtlsSenderConstraintValidator.ComputeCertificateThumbprint"/>. Never take it from the request itself.
    /// </summary>
    public string? MtlsCertificateThumbprint
    {
        get; init;
    }

    /// <summary>
    /// The capability token presented as SD-JWT+KB. Leave null when the token passed to the verifier
    /// already carries the Key Binding JWT.
    /// </summary>
    public string? SdJwtKeyBinding
    {
        get; init;
    }

    /// <summary>
    /// OAuth access token sent with the request. When set, the DPoP <c>ath</c> claim must match this
    /// token; otherwise it must match the capability token.
    /// </summary>
    public string? OAuthAccessToken
    {
        get; init;
    }

    /// <summary>
    /// Nonce this server gave the caller. When set, the DPoP proof or Key Binding JWT must contain it.
    /// </summary>
    public string? ExpectedNonce
    {
        get; init;
    }
}
