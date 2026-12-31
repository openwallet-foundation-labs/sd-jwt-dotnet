namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Binds a delegated capability token to its parent in an agent-to-agent delegation chain.
/// Child capabilities must never expand authority beyond the parent.
/// </summary>
public record DelegationBinding
{
    /// <summary>
    /// Token identifier of the parent capability.
    /// </summary>
    public string ParentTokenId { get; set; } = string.Empty;

    /// <summary>
    /// SHA-256 hash of the parent's issuer-signed JWT, without disclosures. See <see cref="ComputeTokenHash"/>.
    /// </summary>
    public string ParentTokenHash { get; set; } = string.Empty;

    /// <summary>
    /// Current delegation depth (1 = first delegation from root).
    /// </summary>
    public int Depth
    {
        get; set;
    }

    /// <summary>
    /// Maximum allowed delegation depth.
    /// </summary>
    public int MaxDepth { get; set; } = 3;

    /// <summary>
    /// Audiences a child token may name. Null means any audience.
    /// </summary>
    public IReadOnlyList<string>? AllowedDownstreamAudiences
    {
        get; set;
    }

    /// <summary>
    /// Issuer of the root capability in the delegation chain.
    /// </summary>
    public string? RootIssuer
    {
        get; set;
    }

    /// <summary>
    /// Agent that granted the authority being passed on, which is the issuer of the parent token.
    /// </summary>
    public string? DelegatedBy
    {
        get; set;
    }

    /// <summary>
    /// Agent the authority was granted to, which is the issuer of this token.
    /// </summary>
    public string? DelegatedTo
    {
        get; set;
    }

    /// <summary>
    /// Receipt ID from the parent delegation decision.
    /// </summary>
    public string? ParentReceiptId
    {
        get; set;
    }

    /// <summary>
    /// Whether the token passes on authority from a parent. False for a root token that only sets
    /// delegation limits.
    /// </summary>
    internal bool HasParent => Depth != 0 || !string.IsNullOrEmpty(ParentTokenId) || !string.IsNullOrEmpty(ParentTokenHash);

    internal bool IsConsistent => HasParent
        ? Depth >= 1 && Depth <= MaxDepth && !string.IsNullOrEmpty(ParentTokenId) && !string.IsNullOrEmpty(ParentTokenHash)
        : MaxDepth >= 0;

    /// <summary>
    /// Computes the hash that links a child token to its parent.
    /// </summary>
    /// <param name="token">Parent token, with or without disclosures and a Key Binding JWT.</param>
    /// <returns>Base64url-encoded hash of the issuer-signed JWT.</returns>
    public static string ComputeTokenHash(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new ArgumentException("Token is required.", nameof(token));
        }

        var end = token.IndexOf('~');
        return RequestBinding.ComputeHash(System.Text.Encoding.ASCII.GetBytes(end < 0 ? token : token[..end]));
    }
}
