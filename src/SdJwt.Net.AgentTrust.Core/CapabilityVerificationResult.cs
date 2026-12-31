namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Result of token verification.
/// </summary>
public record CapabilityVerificationResult
{
    /// <summary>
    /// Whether the token is valid.
    /// </summary>
    public bool IsValid
    {
        get; set;
    }

    /// <summary>
    /// Error message.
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
    /// Verified capability claim.
    /// </summary>
    public CapabilityClaim? Capability
    {
        get; set;
    }

    /// <summary>
    /// Verified context claim.
    /// </summary>
    public CapabilityContext? Context
    {
        get; set;
    }

    /// <summary>
    /// Token identifier.
    /// </summary>
    public string? TokenId
    {
        get; set;
    }

    /// <summary>
    /// Issuer identity.
    /// </summary>
    public string? Issuer
    {
        get; set;
    }

    /// <summary>
    /// Proof-of-possession type validated (e.g., "dpop", "mtls", "kb-jwt").
    /// </summary>
    public string? ProofType
    {
        get; set;
    }

    /// <summary>
    /// Security mode used during verification.
    /// </summary>
    public AgentTrustSecurityMode? SecurityMode
    {
        get; set;
    }

    /// <summary>
    /// Why verification failed, or <see cref="CapabilityFailureKind.None"/>.
    /// </summary>
    public CapabilityFailureKind FailureKind
    {
        get; set;
    }

    /// <summary>
    /// Audiences the token names.
    /// </summary>
    public IReadOnlyList<string> Audiences { get; set; } = Array.Empty<string>();

    /// <summary>
    /// When the token was issued.
    /// </summary>
    public DateTimeOffset? IssuedAt
    {
        get; set;
    }

    /// <summary>
    /// When the token expires.
    /// </summary>
    public DateTimeOffset? ExpiresAt
    {
        get; set;
    }

    /// <summary>
    /// Hash of the issuer-signed JWT, as used in <see cref="DelegationBinding.ParentTokenHash"/>.
    /// </summary>
    public string? TokenHash
    {
        get; set;
    }

    /// <summary>
    /// Delegation claim, when the token has one.
    /// </summary>
    public DelegationBinding? Delegation
    {
        get; set;
    }

    /// <summary>
    /// Whether the token is bound to a holder key or certificate. <see cref="ProofType"/> tells whether the
    /// holder also proved it. For a token used as delegation evidence, no proof is checked.
    /// </summary>
    public bool IsSenderConstrained
    {
        get; set;
    }

    /// <summary>
    /// Whether the token was bound to this request, including its body or arguments, and the binding matched.
    /// False when the binding covers only the address of a request whose body may not be empty.
    /// </summary>
    public bool RequestBindingVerified
    {
        get; set;
    }

    /// <summary>
    /// Whether the token's tool manifest hash was compared with the expected one and matched.
    /// </summary>
    public bool ToolManifestVerified
    {
        get; set;
    }

    /// <summary>
    /// Creates a success result.
    /// </summary>
    public static CapabilityVerificationResult Success(
        CapabilityClaim capability,
        CapabilityContext context,
        string tokenId,
        string issuer)
    {
        return new CapabilityVerificationResult
        {
            IsValid = true,
            Capability = capability,
            Context = context,
            TokenId = tokenId,
            Issuer = issuer
        };
    }

    /// <summary>
    /// Creates a failure result.
    /// </summary>
    public static CapabilityVerificationResult Failure(
        string error,
        string errorCode,
        CapabilityFailureKind kind = CapabilityFailureKind.InvalidToken)
    {
        return new CapabilityVerificationResult
        {
            IsValid = false,
            Error = error,
            ErrorCode = errorCode,
            FailureKind = kind
        };
    }
}

