using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

namespace SdJwt.Net.AgentTrust.Maf;

/// <summary>
/// Mints and propagates capability tokens in tool-call middleware. A tool runs only when the policy permits
/// the call and the token is minted.
/// </summary>
public class AgentTrustMiddleware
{
    private readonly CapabilityTokenIssuer _issuer;
    private readonly PolicyEnforcedMinter _minter;
    private readonly AgentTrustMiddlewareOptions _options;

    /// <summary>
    /// Initializes middleware.
    /// </summary>
    /// <param name="issuer">Token issuer.</param>
    /// <param name="policyEngine">Policy engine.</param>
    /// <param name="receiptWriter">Writer that records every decision.</param>
    /// <param name="options">Options.</param>
    public AgentTrustMiddleware(
        CapabilityTokenIssuer issuer,
        IPolicyEngine policyEngine,
        IReceiptWriter receiptWriter,
        AgentTrustMiddlewareOptions options)
    {
        _issuer = issuer ?? throw new ArgumentNullException(nameof(issuer));
        _minter = new PolicyEnforcedMinter(
            policyEngine, receiptWriter ?? throw new ArgumentNullException(nameof(receiptWriter)));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(options.AgentId))
        {
            throw new ArgumentException("AgentId is required.", nameof(options));
        }
    }

    /// <summary>
    /// Processes a function call.
    /// </summary>
    /// <param name="context">The call.</param>
    /// <param name="next">Runs the tool. It is called at most once.</param>
    /// <exception cref="AgentTrustPolicyDeniedException">The policy does not permit the call.</exception>
    /// <exception cref="InvalidOperationException">The tool has no audience.</exception>
    public async Task InvokeAsync(FunctionCallContext context, Func<FunctionCallContext, Task> next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        // A context may be used again after a retry, so a token from an earlier call must not remain.
        context.Metadata.Remove(_options.TokenHeaderName);

        if (!_options.ToolAudienceMapping.TryGetValue(context.ToolName, out var audience))
        {
            throw new InvalidOperationException($"No audience mapping found for tool '{context.ToolName}'.");
        }

        _options.ToolManifestHashes.TryGetValue(context.ToolName, out var manifestHash);
        var minted = await _minter.MintAsync(
            _issuer,
            new CapabilityTokenOptions
            {
                Issuer = _options.AgentId,
                Audience = audience,
                Capability = new CapabilityClaim
                {
                    Tool = context.ToolName,
                    Action = _options.ToolActionMapping.TryGetValue(context.ToolName, out var action) ? action : context.ActionName,
                    Resource = context.Resource,
                    ToolManifestHash = manifestHash
                },
                Context = context.Context,
                Lifetime = _options.DefaultTokenLifetime,
                SenderConstraint = _options.SenderConstraint,
                RequestBinding = context.RequestBinding
            },
            configureRequest: null,
            context.CancellationToken).ConfigureAwait(false);

        context.Metadata[_options.TokenHeaderName] = string.IsNullOrEmpty(_options.TokenHeaderPrefix)
            ? minted.Token
            : $"{_options.TokenHeaderPrefix} {minted.Token}";
        await next(context).ConfigureAwait(false);
    }
}
