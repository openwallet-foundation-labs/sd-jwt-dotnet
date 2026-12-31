using SdJwt.Net.AgentTrust.Core;

namespace SdJwt.Net.AgentTrust.A2A;

/// <summary>
/// Result of a delegation chain validation.
/// </summary>
public record DelegationChainValidationResult
{
    /// <summary>
    /// Whether the delegation chain is valid.
    /// </summary>
    public bool IsValid
    {
        get; private init;
    }

    /// <summary>
    /// Error message if invalid.
    /// </summary>
    public string? Error
    {
        get; private init;
    }

    /// <summary>
    /// Error code if invalid.
    /// </summary>
    public string? ErrorCode
    {
        get; private init;
    }

    /// <summary>
    /// Number of delegations in the chain. A single token that was not delegated has depth 0.
    /// </summary>
    public int Depth
    {
        get; private init;
    }

    /// <summary>
    /// Root issuer of the chain.
    /// </summary>
    public string? RootIssuer
    {
        get; private init;
    }

    /// <summary>
    /// Verification result of the last token, which carries the authority to act on.
    /// </summary>
    public CapabilityVerificationResult? Verification
    {
        get; private init;
    }

    /// <summary>
    /// Creates a valid result.
    /// </summary>
    public static DelegationChainValidationResult Valid(
        int depth,
        string rootIssuer,
        CapabilityVerificationResult? verification = null) => new()
        {
            IsValid = true,
            Depth = depth,
            RootIssuer = rootIssuer,
            Verification = verification
        };

    /// <summary>
    /// Creates an invalid result.
    /// </summary>
    public static DelegationChainValidationResult Invalid(
        string error,
        string errorCode,
        CapabilityVerificationResult? verification = null) => new()
        {
            IsValid = false,
            Error = error,
            ErrorCode = errorCode,
            Verification = verification ?? CapabilityVerificationResult.Failure(error, errorCode)
        };
}
