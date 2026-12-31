using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.Utils;
using System.Text.Json;

namespace SdJwt.Net.AgentTrust.A2A;

/// <summary>
/// Validates delegation chains across agent boundaries. Every token is verified, each token must name its
/// parent by hash, and no token may carry more authority than its parent.
/// </summary>
public class DelegationChainValidator
{
    private readonly CapabilityTokenVerifier _verifier;
    private readonly IReadOnlyCollection<string>? _trustedRoots;
    private readonly ILogger<DelegationChainValidator> _logger;

    /// <summary>
    /// Initializes a new delegation chain validator.
    /// </summary>
    /// <param name="verifier">Capability token verifier for individual token validation.</param>
    /// <param name="maxDepth">Maximum number of delegations.</param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="trustedRoots">
    /// Issuers that may start a chain. Without this list every trusted issuer may, so an agent that should
    /// only pass on authority can also grant its own. The enterprise and regulated modes require the list.
    /// </param>
    public DelegationChainValidator(
        CapabilityTokenVerifier verifier,
        int maxDepth = 3,
        ILogger<DelegationChainValidator>? logger = null,
        IReadOnlyCollection<string>? trustedRoots = null)
    {
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        ArgumentOutOfRangeException.ThrowIfNegative(maxDepth);
        MaxDepth = maxDepth;
        _trustedRoots = trustedRoots;
        _logger = logger ?? NullLogger<DelegationChainValidator>.Instance;
    }

    /// <summary>
    /// Maximum number of delegations accepted.
    /// </summary>
    public int MaxDepth
    {
        get;
    }

    /// <summary>
    /// Validates a delegation chain represented as an ordered list of tokens.
    /// </summary>
    /// <param name="tokens">Ordered delegation tokens from root to leaf.</param>
    /// <param name="trustedIssuers">Keys of every agent that issued a token in the chain.</param>
    /// <param name="expectedAudience">Expected audience for the final token.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Validation result.</returns>
    public Task<DelegationChainValidationResult> ValidateChainAsync(
        IReadOnlyList<string> tokens,
        IReadOnlyDictionary<string, SecurityKey> trustedIssuers,
        string expectedAudience,
        CancellationToken cancellationToken = default)
        => ValidateChainAsync(
            tokens,
            new AgentTrustVerificationContext
            {
                ExpectedAudience = expectedAudience,
                TrustedIssuers = trustedIssuers
            },
            cancellationToken);

    /// <summary>
    /// Validates a delegation chain and applies a verification context to its last token. Only the last
    /// token is used up. A parent's invocation limit counts every token delegated from it.
    /// </summary>
    /// <param name="tokens">Ordered delegation tokens from root to leaf.</param>
    /// <param name="context">What the verifier expects of the last token. Its issuers and algorithms apply to every token.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Validation result.</returns>
    public async Task<DelegationChainValidationResult> ValidateChainAsync(
        IReadOnlyList<string> tokens,
        AgentTrustVerificationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (tokens == null || tokens.Count == 0)
        {
            return DelegationChainValidationResult.Invalid("No tokens in chain.", "empty_chain");
        }

        if (tokens.Count - 1 > MaxDepth)
        {
            return DelegationChainValidationResult.Invalid(
                $"Delegation depth {tokens.Count - 1} exceeds maximum {MaxDepth}.", "delegation_depth_exceeded");
        }

        if (_trustedRoots == null && context.SecurityMode >= AgentTrustSecurityMode.Enterprise)
        {
            return Reject(CapabilityVerificationResult.Failure(
                "The issuers that may start a chain are not configured.",
                "trusted_roots_not_configured",
                CapabilityFailureKind.Configuration), 0);
        }

        var leaf = tokens[^1];
        var (parents, failure) = await VerifyParentsAsync(
            tokens.Take(tokens.Count - 1).ToArray(), ReadUnverifiedIssuer(leaf), context, cancellationToken)
            .ConfigureAwait(false);
        if (failure != null)
        {
            return Reject(failure, parents.Count);
        }

        var result = await _verifier.VerifyAsync(leaf, WithLinkCheck(context, parents), cancellationToken).ConfigureAwait(false);
        return result.IsValid
            ? DelegationChainValidationResult.Valid(
                parents.Count, parents.Count > 0 ? parents[0].Issuer! : result.Issuer!, result)
            : Reject(result, parents.Count);
    }

    /// <summary>
    /// Verifies the tokens that delegate authority to an agent, without using them up.
    /// </summary>
    internal async Task<(IReadOnlyList<CapabilityVerificationResult> Parents, CapabilityVerificationResult? Failure)> VerifyParentsAsync(
        IReadOnlyList<string> tokens,
        string? nextIssuer,
        AgentTrustVerificationContext context,
        CancellationToken cancellationToken)
    {
        var parents = new List<CapabilityVerificationResult>();
        for (var i = 0; i < (tokens?.Count ?? 0); i++)
        {
            // A token is addressed to the agent that issues the next one. That issuer is read without
            // verification here, and confirmed when the next token's own signature is checked.
            var audience = i == tokens!.Count - 1 ? nextIssuer : ReadUnverifiedIssuer(tokens[i + 1]);
            if (string.IsNullOrWhiteSpace(audience))
            {
                return (parents, CapabilityVerificationResult.Failure(
                    "The issuer of the next token could not be read.", "verification_failed"));
            }

            var result = await _verifier.VerifyAsync(
                tokens[i],
                WithLinkCheck(
                    new AgentTrustVerificationContext
                    {
                        ExpectedAudience = audience,
                        TrustedIssuers = context.TrustedIssuers,
                        KeyResolver = context.KeyResolver,
                        AllowedAlgorithms = context.AllowedAlgorithms,
                        AcceptedTokenTypes = context.AcceptedTokenTypes,
                        MaxTokenLifetime = context.MaxTokenLifetime,
                        ClockSkewTolerance = context.ClockSkewTolerance,
                        ExpectedTenantId = context.ExpectedTenantId,
                        ToolManifestHashes = context.ToolManifestHashes,
                        SecurityMode = context.SecurityMode,
                        IsDelegationParent = true
                    },
                    parents.ToArray()),
                cancellationToken).ConfigureAwait(false);
            if (!result.IsValid)
            {
                return (parents, result);
            }

            parents.Add(result);
        }

        return (parents, null);
    }

    /// <summary>
    /// Adds the check against the parent token, or of the root issuer, before any other authorization step.
    /// </summary>
    private AgentTrustVerificationContext WithLinkCheck(
        AgentTrustVerificationContext context,
        IReadOnlyList<CapabilityVerificationResult> parents)
    {
        return context with
        {
            DelegationParents = parents.Count == 0 ? null : parents,
            Authorize = (result, cancellationToken) =>
            {
                if (parents.Count == 0 && _trustedRoots?.Contains(result.Issuer!, StringComparer.Ordinal) == false)
                {
                    return Task.FromResult(CapabilityVerificationResult.Failure(
                        "The issuer may not start a delegation chain.",
                        "untrusted_root",
                        CapabilityFailureKind.InsufficientScope));
                }

                var link = parents.Count == 0
                    ? AttenuationValidationResult.Valid()
                    : AttenuationValidator.Validate(parents[^1], result);
                if (!link.IsValid)
                {
                    return Task.FromResult(CapabilityVerificationResult.Failure(
                        string.Join(" ", link.Violations), "invalid_delegation"));
                }

                return context.Authorize == null
                    ? Task.FromResult(result)
                    : context.Authorize(result, cancellationToken);
            }
        };
    }

    private DelegationChainValidationResult Reject(CapabilityVerificationResult failure, int depth)
    {
        _logger.LogWarning(
            "Delegation chain rejected at depth {Depth}. ErrorCode={ErrorCode}", depth, failure.ErrorCode);
        return DelegationChainValidationResult.Invalid(
            $"Token at depth {depth} is invalid: {failure.Error}",
            failure.ErrorCode ?? "chain_validation_failed",
            failure);
    }

    private static string? ReadUnverifiedIssuer(string token)
    {
        try
        {
            // An encrypted JWT has no readable payload.
            return SdJwtParser.ParsePresentation(token).UnverifiedSdJwt.Payload?.Iss;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or JsonException or SecurityTokenException
            or InvalidOperationException)
        {
            return null;
        }
    }
}
