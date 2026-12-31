using Microsoft.IdentityModel.Tokens;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Comprehensive verification context for strict Agent Trust token validation.
/// Replaces the minimal <see cref="CapabilityVerificationOptions"/> for production use.
/// </summary>
public sealed record AgentTrustVerificationContext
{
    /// <summary>
    /// Expected audience or resource identifier.
    /// </summary>
    public required string ExpectedAudience
    {
        get; init;
    }

    /// <summary>
    /// Map of trusted issuers to their signing keys. Use <see cref="KeyResolver"/> for issuers that
    /// rotate keys. An issuer in neither place is not trusted.
    /// </summary>
    public IReadOnlyDictionary<string, SecurityKey> TrustedIssuers
    {
        get; init;
    } = new Dictionary<string, SecurityKey>();

    /// <summary>
    /// Resolves signing keys for trusted issuers, for example from a JWKS endpoint.
    /// </summary>
    public IJwksKeyResolver? KeyResolver
    {
        get; init;
    }

    /// <summary>
    /// Minimum controls to apply. Options on this context can add controls but not remove one the mode requires.
    /// </summary>
    public AgentTrustSecurityMode SecurityMode { get; init; } = AgentTrustSecurityMode.Pilot;

    /// <summary>
    /// Maximum allowed token lifetime. Tokens with exp - iat exceeding this are rejected.
    /// </summary>
    public TimeSpan MaxTokenLifetime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Clock skew tolerance for time-based validation.
    /// </summary>
    public TimeSpan ClockSkewTolerance { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Whether each token is accepted once. When false, a token is accepted any number of times until it
    /// expires, or at most <see cref="CapabilityLimits.MaxInvocations"/> times when the token sets that limit.
    /// </summary>
    public bool EnforceReplayPrevention { get; init; } = true;

    /// <summary>
    /// Allowed signing algorithms. Tokens signed with algorithms outside this set are rejected.
    /// Defaults to ES256/384/512 and PS256/384/512.
    /// </summary>
    public IReadOnlyCollection<string> AllowedAlgorithms
    {
        get; init;
    } = AgentTrustCrypto.DefaultAlgorithms;

    /// <summary>
    /// Whether every token must be sender-constrained and proved with DPoP, mTLS, or SD-JWT+KB.
    /// A token that has a <c>cnf</c> claim always needs a proof, whatever this value is.
    /// </summary>
    public bool RequireProofOfPossession
    {
        get; init;
    }

    /// <summary>
    /// Whether every token must be bound to the request it arrives with, including its body or arguments.
    /// A token that has a <c>req_bind</c> claim is always checked, whatever this value is.
    /// </summary>
    public bool RequireRequestBinding
    {
        get; init;
    }

    /// <summary>
    /// Proof-of-possession material (DPoP proof, mTLS cert, SD-JWT key binding)
    /// for verifying sender-constrained tokens.
    /// </summary>
    public ProofMaterial? ProofMaterial
    {
        get; init;
    }

    /// <summary>
    /// Expected tool identifier. When set, the cap.tool claim must match.
    /// </summary>
    public string? ExpectedToolId
    {
        get; init;
    }

    /// <summary>
    /// Expected action. When set, the cap.action claim must match.
    /// </summary>
    public string? ExpectedAction
    {
        get; init;
    }

    /// <summary>
    /// Resource being accessed. When set, the cap.resource claim must cover it. See <see cref="ResourceScope"/>.
    /// </summary>
    public string? ExpectedResource
    {
        get; init;
    }

    /// <summary>
    /// The actual HTTP request binding for validation against the token's request claims.
    /// </summary>
    public HttpRequestBinding? ActualRequest
    {
        get; init;
    }

    /// <summary>
    /// The MCP tool call the server received, for tokens bound to an MCP call.
    /// </summary>
    public McpCallBinding? McpCall
    {
        get; init;
    }

    /// <summary>
    /// Expected tenant identifier. When set, the ctx.tenantId claim must match.
    /// </summary>
    public string? ExpectedTenantId
    {
        get; init;
    }

    /// <summary>
    /// Whether the token must carry a tool manifest hash equal to the expected one. Verification fails
    /// when neither <see cref="ExpectedToolSchemaHash"/> nor <see cref="ToolManifestHashes"/> has a value to compare.
    /// </summary>
    public bool RequireToolManifestBinding
    {
        get; init;
    }

    /// <summary>
    /// Expected tool manifest hash for tamper detection.
    /// </summary>
    public string? ExpectedToolSchemaHash
    {
        get; init;
    }

    /// <summary>
    /// Expected tool manifest hashes by tool name, for verifiers that serve several tools.
    /// </summary>
    public IReadOnlyDictionary<string, string>? ToolManifestHashes
    {
        get; init;
    }

    /// <summary>
    /// Final authorization step, such as a policy decision. It runs after every other check and before
    /// the token is recorded as used, so a denied call does not use up the token. Return the result to
    /// accept it, a copy with narrower limits, or a failure.
    /// </summary>
    public Func<CapabilityVerificationResult, CancellationToken, Task<CapabilityVerificationResult>>? Authorize
    {
        get; init;
    }

    /// <summary>
    /// The verified parents of a delegated token, root first. Set only by the delegation chain validator.
    /// </summary>
    internal IReadOnlyList<CapabilityVerificationResult>? DelegationParents
    {
        get; init;
    }

    /// <summary>
    /// Set by the delegation chain validator for a token that is evidence for a child token. The caller
    /// is not the holder of such a token, so no proof is expected, and the token is not used up.
    /// </summary>
    internal bool IsDelegationParent
    {
        get; init;
    }

    /// <summary>
    /// Accepted token types. Defaults to the Agent Trust capability type.
    /// </summary>
    public IReadOnlyCollection<string> AcceptedTokenTypes
    {
        get; init;
    } = new HashSet<string>(StringComparer.Ordinal)
    {
        AgentTrustTokenTypes.CapabilitySdJwt
    };
}
