namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Result of a proof-of-possession validation (DPoP, mTLS, or SD-JWT+KB).
/// </summary>
public record ProofValidationResult
{
    /// <summary>
    /// Whether the proof is valid.
    /// </summary>
    public bool IsValid
    {
        get; set;
    }

    /// <summary>
    /// Proof type that was validated (dpop, mtls, kb).
    /// </summary>
    public string? ProofType
    {
        get; set;
    }

    /// <summary>
    /// Error description when proof is invalid.
    /// </summary>
    public string? Error
    {
        get; set;
    }

    /// <summary>
    /// Structured error code.
    /// </summary>
    public string? ErrorCode
    {
        get; set;
    }

    /// <summary>
    /// JWK thumbprint of the validated proof key.
    /// </summary>
    public string? JwkThumbprint
    {
        get; set;
    }

    /// <summary>
    /// Identifier of this proof, unique for the key that signed it. The verifier records it so the
    /// proof is accepted once. Null when the proof type cannot be replayed.
    /// </summary>
    public string? ProofId
    {
        get; set;
    }

    /// <summary>
    /// When the proof stops being accepted. A replay record is kept until then.
    /// </summary>
    public DateTimeOffset? ProofExpiresAt
    {
        get; set;
    }

    /// <summary>
    /// Creates a successful proof validation result.
    /// </summary>
    public static ProofValidationResult Success(string proofType, string? jwkThumbprint = null)
    {
        return new ProofValidationResult
        {
            IsValid = true,
            ProofType = proofType,
            JwkThumbprint = jwkThumbprint
        };
    }

    /// <summary>
    /// Creates a failed proof validation result.
    /// </summary>
    public static ProofValidationResult Failure(string error, string errorCode, string proofType)
    {
        return new ProofValidationResult
        {
            IsValid = false,
            Error = error,
            ErrorCode = errorCode,
            ProofType = proofType
        };
    }
}
