using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

namespace SdJwt.Net.AgentTrust.A2A;

/// <summary>
/// Mints tokens that pass on part of the authority an agent received. The parent tokens are verified
/// first, and a token that would exceed them is not minted.
/// </summary>
public class A2ADelegationIssuer
{
    private static readonly TimeSpan MinimumLifetime = TimeSpan.FromSeconds(1);

    private readonly CapabilityTokenIssuer _issuer;
    private readonly DelegationChainValidator _chainValidator;
    private readonly PolicyEnforcedMinter _minter;
    private readonly ILogger<A2ADelegationIssuer> _logger;

    /// <summary>
    /// Initializes a new A2A delegation issuer.
    /// </summary>
    /// <param name="issuer">Underlying capability token issuer.</param>
    /// <param name="policyEngine">Policy engine for delegation authorization.</param>
    /// <param name="chainValidator">Validator for the parent tokens.</param>
    /// <param name="receiptWriter">Optional writer that records every decision.</param>
    /// <param name="logger">Optional logger.</param>
    public A2ADelegationIssuer(
        CapabilityTokenIssuer issuer,
        IPolicyEngine policyEngine,
        DelegationChainValidator chainValidator,
        IReceiptWriter? receiptWriter = null,
        ILogger<A2ADelegationIssuer>? logger = null)
    {
        _issuer = issuer ?? throw new ArgumentNullException(nameof(issuer));
        _chainValidator = chainValidator ?? throw new ArgumentNullException(nameof(chainValidator));
        _minter = new PolicyEnforcedMinter(policyEngine, receiptWriter);
        _logger = logger ?? NullLogger<A2ADelegationIssuer>.Instance;
    }

    /// <summary>
    /// Delegates a capability after verifying the parent tokens and evaluating the policy.
    /// </summary>
    /// <param name="options">Delegation options.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The minted token. Send it together with its parent tokens, root first.</returns>
    /// <exception cref="AgentTrustPolicyDeniedException">
    /// The parent tokens are not valid, the capability exceeds them, or the policy denies the delegation.
    /// </exception>
    public async Task<CapabilityTokenResult> DelegateAsync(
        A2ADelegationOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var (parents, failure) = await _chainValidator.VerifyParentsAsync(
            options.ParentTokens,
            options.Issuer,
            new AgentTrustVerificationContext
            {
                ExpectedAudience = options.Issuer,
                TrustedIssuers = options.TrustedIssuers,
                KeyResolver = options.KeyResolver,
                AllowedAlgorithms = options.AllowedAlgorithms ?? Array.Empty<string>(),
                MaxTokenLifetime = options.MaxParentLifetime
            },
            cancellationToken).ConfigureAwait(false);
        if (failure != null || parents.Count == 0)
        {
            throw new AgentTrustPolicyDeniedException(
                $"Delegation denied: {failure?.Error ?? "a parent token is required."}",
                failure?.ErrorCode ?? "missing_parent_token");
        }

        var parent = parents[^1];
        var parentDelegation = parent.Delegation;
        var parentMaxDepth = Math.Min(parentDelegation?.MaxDepth ?? _chainValidator.MaxDepth, _chainValidator.MaxDepth);
        var now = DateTimeOffset.UtcNow;
        var parentExpiry = parent.ExpiresAt!.Value;
        if (parentExpiry - now < MinimumLifetime)
        {
            throw ParentExpired();
        }

        var child = new CapabilityTokenOptions
        {
            Issuer = options.Issuer,
            Audience = options.Audience,
            Capability = options.Capability,
            Context = options.Context with
            {
                TenantId = options.Context.TenantId ?? parent.Context!.TenantId
            },
            Lifetime = options.Lifetime,
            NotAfter = parentExpiry,
            SenderConstraint = options.SenderConstraint,
            RequestBinding = options.RequestBinding,
            Delegation = new DelegationBinding
            {
                ParentTokenId = parent.TokenId!,
                ParentTokenHash = parent.TokenHash!,
                Depth = (parentDelegation?.Depth ?? 0) + 1,
                MaxDepth = Math.Min(options.MaxDepth ?? parentMaxDepth, parentMaxDepth),
                RootIssuer = parents[0].Issuer,
                DelegatedBy = parent.Issuer,
                DelegatedTo = options.Issuer,
                AllowedDownstreamAudiences = options.AllowedDownstreamAudiences ?? parentDelegation?.AllowedDownstreamAudiences
            }
        };

        var attenuation = AttenuationValidator.Validate(parent, new CapabilityVerificationResult
        {
            Issuer = child.Issuer,
            Audiences = new[] { child.Audience },
            Capability = child.Capability,
            Context = child.Context,
            Delegation = child.Delegation,
            ExpiresAt = now + child.Lifetime < parentExpiry ? now + child.Lifetime : parentExpiry,
            IsSenderConstrained = child.SenderConstraint != null
        });
        if (!attenuation.IsValid)
        {
            throw new AgentTrustPolicyDeniedException(
                $"Delegation denied: {string.Join(" ", attenuation.Violations)}", "attenuation_failed");
        }

        CapabilityTokenResult result;
        try
        {
            result = await _minter.MintAsync(_issuer, child, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException) when (parentExpiry - DateTimeOffset.UtcNow < MinimumLifetime)
        {
            // The parent expired while the policy was evaluated.
            throw ParentExpired();
        }

        _logger.LogDebug(
            "Delegated token {TokenId} from parent {ParentTokenId} at depth {Depth}",
            result.TokenId, parent.TokenId, child.Delegation.Depth);
        return result;
    }

    private static AgentTrustPolicyDeniedException ParentExpired()
        => new("Delegation denied: the parent token expires too soon.", "parent_expired");
}
