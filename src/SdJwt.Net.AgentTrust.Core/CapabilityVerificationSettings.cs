using Microsoft.IdentityModel.Tokens;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Settings a server applies to every capability token it receives.
/// </summary>
public record CapabilityVerificationSettings
{
    /// <summary>
    /// Audience this server expects in tokens. Required.
    /// </summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>
    /// Trusted issuers and their verification keys.
    /// </summary>
    public IReadOnlyDictionary<string, SecurityKey> TrustedIssuers
    {
        get; set;
    } = new Dictionary<string, SecurityKey>();

    /// <summary>
    /// Resolver for trusted issuers that rotate their keys. Dependency injection supplies a registered
    /// <see cref="IJwksKeyResolver"/> when this is null.
    /// </summary>
    public IJwksKeyResolver? KeyResolver
    {
        get; set;
    }

    /// <summary>
    /// Minimum controls to apply. The other settings can add controls but not remove one the mode requires.
    /// </summary>
    public AgentTrustSecurityMode SecurityMode { get; set; } = AgentTrustSecurityMode.Pilot;

    /// <summary>
    /// Maximum allowed token lifetime. Tokens with longer exp-iat are rejected.
    /// </summary>
    public TimeSpan MaxTokenLifetime { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Accepted clock difference between this server and the issuers.
    /// </summary>
    public TimeSpan ClockSkewTolerance { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Algorithms allowed for token signatures. Null means the ES256/384/512 and PS256/384/512 defaults.
    /// </summary>
    public IReadOnlyCollection<string>? AllowedAlgorithms
    {
        get; set;
    }

    /// <summary>
    /// Whether each token is accepted once.
    /// </summary>
    public bool EnforceReplayPrevention { get; set; } = true;

    /// <summary>
    /// Whether every token must be bound to a holder key and proved.
    /// </summary>
    public bool RequireProofOfPossession
    {
        get; set;
    }

    /// <summary>
    /// Whether every token must be bound to the request it arrives with.
    /// </summary>
    public bool RequireRequestBinding
    {
        get; set;
    }

    /// <summary>
    /// Whether to require tool manifest binding on tokens. <see cref="ToolManifestHashes"/> supplies the expected values.
    /// </summary>
    public bool RequireToolManifestBinding
    {
        get; set;
    }

    /// <summary>
    /// Expected tool manifest hashes by tool name.
    /// </summary>
    public IReadOnlyDictionary<string, string>? ToolManifestHashes
    {
        get; set;
    }

    /// <summary>
    /// Tenant this server serves. When set, tokens for another tenant are rejected.
    /// </summary>
    public string? ExpectedTenantId
    {
        get; set;
    }

    /// <summary>
    /// Lists the problems that would make every request fail or leave a required control unconfigured.
    /// </summary>
    /// <returns>The problems, or an empty list.</returns>
    public IReadOnlyList<string> GetConfigurationErrors()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Audience))
        {
            errors.Add("Audience is required.");
        }

        if ((TrustedIssuers == null || TrustedIssuers.Count == 0) && KeyResolver == null)
        {
            errors.Add("Trusted issuers or a key resolver is required.");
        }

        if (MaxTokenLifetime <= TimeSpan.Zero || ClockSkewTolerance < TimeSpan.Zero)
        {
            errors.Add("MaxTokenLifetime must be positive and ClockSkewTolerance must not be negative.");
        }

        if ((RequireToolManifestBinding || SecurityMode >= AgentTrustSecurityMode.Regulated) &&
            (ToolManifestHashes == null || ToolManifestHashes.Count == 0))
        {
            errors.Add("ToolManifestHashes is required when tool manifests are checked.");
        }

        return errors;
    }

    /// <summary>
    /// Creates a verification context with these settings. The caller adds the request it received.
    /// </summary>
    /// <returns>The verification context.</returns>
    public AgentTrustVerificationContext CreateContext() => new()
    {
        ExpectedAudience = Audience,
        TrustedIssuers = TrustedIssuers ?? new Dictionary<string, SecurityKey>(),
        KeyResolver = KeyResolver,
        SecurityMode = SecurityMode,
        MaxTokenLifetime = MaxTokenLifetime,
        ClockSkewTolerance = ClockSkewTolerance,
        AllowedAlgorithms = AllowedAlgorithms ?? AgentTrustCrypto.DefaultAlgorithms,
        EnforceReplayPrevention = EnforceReplayPrevention,
        RequireProofOfPossession = RequireProofOfPossession,
        RequireRequestBinding = RequireRequestBinding,
        RequireToolManifestBinding = RequireToolManifestBinding,
        ToolManifestHashes = ToolManifestHashes,
        ExpectedTenantId = ExpectedTenantId
    };
}
