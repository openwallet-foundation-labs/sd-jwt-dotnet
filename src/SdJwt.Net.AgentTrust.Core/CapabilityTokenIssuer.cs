using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Issuer;
using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Mints SD-JWT capability tokens.
/// </summary>
public class CapabilityTokenIssuer
{
    private static readonly Dictionary<string, string> DisclosableContextClaims = new(StringComparer.Ordinal)
    {
        ["ctx.correlationId"] = "correlationId",
        ["ctx.workflowId"] = "workflowId",
        ["ctx.stepId"] = "stepId"
    };

    private readonly SdIssuer _sdIssuer;
    private readonly ILogger<CapabilityTokenIssuer> _logger;

    /// <summary>
    /// Initializes a new issuer.
    /// </summary>
    /// <param name="signingKey">Signing key.</param>
    /// <param name="signingAlgorithm">Signing algorithm.</param>
    /// <param name="nonceStore">Not used when minting. Verifiers record used tokens.</param>
    /// <param name="logger">Optional logger.</param>
    public CapabilityTokenIssuer(
        SecurityKey signingKey,
        string signingAlgorithm,
        INonceStore nonceStore,
        ILogger<CapabilityTokenIssuer>? logger = null)
    {
        if (signingKey == null)
        {
            throw new ArgumentNullException(nameof(signingKey));
        }

        if (string.IsNullOrWhiteSpace(signingAlgorithm))
        {
            throw new ArgumentException("Signing algorithm is required.", nameof(signingAlgorithm));
        }

        if (nonceStore == null)
        {
            throw new ArgumentNullException(nameof(nonceStore));
        }

        _sdIssuer = new SdIssuer(signingKey, signingAlgorithm);
        _logger = logger ?? NullLogger<CapabilityTokenIssuer>.Instance;
    }

    /// <summary>
    /// Mints a capability token.
    /// </summary>
    /// <param name="options">Token contents.</param>
    /// <returns>The token and its identifiers.</returns>
    /// <exception cref="ArgumentException">An option is missing or cannot be honoured.</exception>
    public CapabilityTokenResult Mint(CapabilityTokenOptions options)
    {
        Validate(options);

        using var activity = AgentTrustActivitySource.Source.StartActivity("AgentTrust.Mint");
        var stopwatch = Stopwatch.StartNew();
        var issuedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var expiry = Math.Min(
            issuedAt + (long)options.Lifetime.TotalSeconds, options.NotAfter?.ToUnixTimeSeconds() ?? long.MaxValue);
        if (expiry <= issuedAt)
        {
            throw new ArgumentException("The token would be expired when it is issued.", nameof(options));
        }

        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(expiry);
        var tokenId = Guid.NewGuid().ToString("N");

        var claims = new JwtPayload
        {
            [JwtRegisteredClaimNames.Iss] = options.Issuer,
            [JwtRegisteredClaimNames.Aud] = options.Audience,
            [JwtRegisteredClaimNames.Iat] = issuedAt,
            [JwtRegisteredClaimNames.Nbf] = issuedAt,
            [JwtRegisteredClaimNames.Exp] = expiresAt.ToUnixTimeSeconds(),
            [JwtRegisteredClaimNames.Jti] = tokenId,
            [CapabilityClaimNames.Capability] = AgentTrustJson.ToClaim(options.Capability),
            [CapabilityClaimNames.Context] = AgentTrustJson.ToClaim(options.Context)
        };

        if (options.RequestBinding != null)
        {
            claims[CapabilityClaimNames.RequestBinding] = AgentTrustJson.ToClaim(options.RequestBinding);
        }

        if (options.Delegation != null)
        {
            claims[CapabilityClaimNames.Delegation] = AgentTrustJson.ToClaim(options.Delegation);
        }

        if (options.SenderConstraint != null)
        {
            claims[SdJwtConstants.CnfClaim] = AgentTrustJson.ToClaim(BuildConfirmation(options.SenderConstraint));
        }

        var issuance = _sdIssuer.Issue(
            claims,
            new SdIssuanceOptions { DisclosureStructure = BuildDisclosureStructure(options.DisclosableClaims) },
            tokenType: AgentTrustTokenTypes.CapabilitySdJwt).Issuance;

        activity?.SetTag("agent_trust.token_id", tokenId);
        activity?.SetTag("agent_trust.audience", options.Audience);
        activity?.SetTag("agent_trust.tool", options.Capability.Tool);
        activity?.SetTag("agent_trust.action", options.Capability.Action);
        AgentTrustMetrics.RecordMint(options.Capability.Tool, options.Capability.Action, stopwatch.Elapsed.TotalMilliseconds);
        _logger.LogDebug("Minted capability token {TokenId} for {Audience}", tokenId, options.Audience);

        return new CapabilityTokenResult
        {
            Token = issuance,
            TokenId = tokenId,
            ExpiresAt = expiresAt
        };
    }

    private static void Validate(CapabilityTokenOptions options)
    {
        if (options == null)
        {
            throw new ArgumentNullException(nameof(options));
        }

        if (string.IsNullOrWhiteSpace(options.Issuer) ||
            string.IsNullOrWhiteSpace(options.Audience) ||
            string.IsNullOrWhiteSpace(options.Capability?.Tool) ||
            string.IsNullOrWhiteSpace(options.Capability.Action) ||
            string.IsNullOrWhiteSpace(options.Context?.CorrelationId))
        {
            throw new ArgumentException("Missing capability token options.", nameof(options));
        }

        if (options.Lifetime < TimeSpan.FromSeconds(1))
        {
            throw new ArgumentException("Token lifetime must be at least one second.", nameof(options));
        }

        if (options.Capability.Limits?.HasValidValues == false)
        {
            throw new ArgumentException(
                "MaxInvocations must be positive, and the other limits must not be negative.", nameof(options));
        }

        if (options.Capability.Limits?.MaxInvocations > CapabilityLimits.MaxCountedInvocations)
        {
            throw new ArgumentException(
                $"MaxInvocations must not be above {CapabilityLimits.MaxCountedInvocations}, the most a verifier counts.",
                nameof(options));
        }

        if (options.RequestBinding != null &&
            (string.IsNullOrWhiteSpace(options.RequestBinding.Method) || string.IsNullOrWhiteSpace(options.RequestBinding.Uri)))
        {
            throw new ArgumentException("A request binding needs a method and a URI.", nameof(options));
        }

        if (options.RequestBinding != null &&
            !string.Equals(options.RequestBinding.Method, RequestBinding.McpToolCallMethod, StringComparison.Ordinal) &&
            !HttpTargetUri.MatchesIncludingQuery(options.RequestBinding.Uri, options.RequestBinding.Uri))
        {
            throw new ArgumentException("A binding to an HTTP request needs an absolute HTTP or HTTPS URI.", nameof(options));
        }

        if (options.Delegation?.IsConsistent == false)
        {
            throw new ArgumentException(
                "A delegation needs a depth between 1 and its maximum, and the parent token's id and hash.", nameof(options));
        }
    }

    private static Dictionary<string, object> BuildConfirmation(SenderConstraint constraint)
    {
        var confirmation = new Dictionary<string, object>();
        if (constraint.PublicKey != null)
        {
            if (AgentTrustCrypto.HasSecretMaterial(constraint.PublicKey))
            {
                throw new ArgumentException("The sender constraint must hold only a public key.", nameof(constraint));
            }

            var thumbprint = Base64UrlEncoder.Encode(constraint.PublicKey.ComputeJwkThumbprint());
            if (!string.IsNullOrWhiteSpace(constraint.JwkThumbprint) &&
                !AgentTrustCrypto.FixedTimeEquals(constraint.JwkThumbprint, thumbprint))
            {
                throw new ArgumentException("The sender constraint thumbprint does not match its key.", nameof(constraint));
            }

            confirmation[SdJwtConstants.JwkClaim] = AgentTrustCrypto.ToPublicJwk(constraint.PublicKey);
        }

        foreach (var thumbprint in new[] { constraint.JwkThumbprint, constraint.CertificateThumbprint })
        {
            if (!string.IsNullOrWhiteSpace(thumbprint) && !AgentTrustCrypto.IsSha256Base64Url(thumbprint))
            {
                throw new ArgumentException("A thumbprint must be a base64url-encoded SHA-256 hash.", nameof(constraint));
            }
        }

        if (!string.IsNullOrWhiteSpace(constraint.JwkThumbprint))
        {
            confirmation["jkt"] = constraint.JwkThumbprint;
        }

        if (!string.IsNullOrWhiteSpace(constraint.CertificateThumbprint))
        {
            confirmation["x5t#S256"] = constraint.CertificateThumbprint;
        }

        if (confirmation.Count == 0)
        {
            throw new ArgumentException("The sender constraint has no key or thumbprint.", nameof(constraint));
        }

        return confirmation;
    }

    private static object? BuildDisclosureStructure(IReadOnlyList<string>? disclosableClaims)
    {
        if (disclosableClaims == null || disclosableClaims.Count == 0)
        {
            return null;
        }

        var context = new Dictionary<string, bool>();
        foreach (var claim in disclosableClaims)
        {
            if (!DisclosableContextClaims.TryGetValue(claim, out var member))
            {
                throw new ArgumentException(
                    $"Claim '{claim}' cannot be selectively disclosable. Allowed: {string.Join(", ", DisclosableContextClaims.Keys)}.",
                    nameof(disclosableClaims));
            }

            context[member] = true;
        }

        return new Dictionary<string, object> { [CapabilityClaimNames.Context] = context };
    }
}
