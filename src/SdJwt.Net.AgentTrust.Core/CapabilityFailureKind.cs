namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Groups verification failures by what the caller has to do about them, so that a transport can pick
/// a response without interpreting individual error codes.
/// </summary>
public enum CapabilityFailureKind
{
    /// <summary>
    /// Verification succeeded.
    /// </summary>
    None,

    /// <summary>
    /// The token is malformed, expired, untrusted, replayed or bound to another request.
    /// </summary>
    InvalidToken,

    /// <summary>
    /// The proof of possession is missing or not valid for this token and request.
    /// </summary>
    InvalidProof,

    /// <summary>
    /// The token is valid but does not permit this operation.
    /// </summary>
    InsufficientScope,

    /// <summary>
    /// A dependency needed for the decision, such as the replay store, did not answer.
    /// </summary>
    Unavailable,

    /// <summary>
    /// The verifier is not configured correctly.
    /// </summary>
    Configuration
}
