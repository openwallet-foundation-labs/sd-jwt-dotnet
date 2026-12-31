using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;
using System.Text.Json;

namespace SdJwt.Net.AgentTrust.Mcp;

/// <summary>
/// Client-side interceptor that mints capability tokens for outbound MCP tool calls.
/// </summary>
public class McpClientTrustInterceptor
{
    private readonly CapabilityTokenIssuer _issuer;
    private readonly PolicyEnforcedMinter _minter;
    private readonly McpClientTrustOptions _options;
    private readonly ILogger<McpClientTrustInterceptor> _logger;

    /// <summary>
    /// Initializes a new MCP client trust interceptor.
    /// </summary>
    /// <param name="issuer">Capability token issuer.</param>
    /// <param name="policyEngine">Policy engine for pre-flight evaluation.</param>
    /// <param name="options">Client trust options.</param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="receiptWriter">Optional writer that records every decision.</param>
    public McpClientTrustInterceptor(
        CapabilityTokenIssuer issuer,
        IPolicyEngine policyEngine,
        McpClientTrustOptions options,
        ILogger<McpClientTrustInterceptor>? logger = null,
        IReceiptWriter? receiptWriter = null)
    {
        _issuer = issuer ?? throw new ArgumentNullException(nameof(issuer));
        _minter = new PolicyEnforcedMinter(policyEngine, receiptWriter);
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(options.AgentId))
        {
            throw new ArgumentException("AgentId is required.", nameof(options));
        }

        _logger = logger ?? NullLogger<McpClientTrustInterceptor>.Instance;
    }

    /// <summary>
    /// Evaluates policy and mints a capability token for the given tool call.
    /// </summary>
    /// <param name="toolCall">The MCP tool call to authorize.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The token, or the reason there is none. Do not make the call without a token.</returns>
    public async Task<McpTrustResult> BeforeToolCallAsync(
        McpToolCall toolCall,
        CancellationToken cancellationToken = default)
    {
        if (toolCall == null)
        {
            throw new ArgumentNullException(nameof(toolCall));
        }

        if (string.IsNullOrWhiteSpace(toolCall.ToolName))
        {
            return McpTrustResult.Failed("Tool name is required.");
        }

        if (!_options.ToolAudienceMapping.TryGetValue(toolCall.ToolName, out var audience))
        {
            return McpTrustResult.Failed($"No audience mapping for tool '{toolCall.ToolName}'.");
        }

        var action = toolCall.Action;
        if (string.IsNullOrWhiteSpace(action) && !_options.ToolActionMapping.TryGetValue(toolCall.ToolName, out action))
        {
            return McpTrustResult.Failed($"No action is given or mapped for tool '{toolCall.ToolName}'.");
        }

        var binding = toolCall.RequestBinding;
        if (binding == null && _options.BindArguments)
        {
            try
            {
                binding = RequestBinding.ForMcpToolCall(audience, toolCall.ToolName, toolCall.Arguments);
            }
            catch (Exception ex) when (ex is FormatException or JsonException or NotSupportedException)
            {
                return McpTrustResult.Failed($"The arguments cannot be bound to a token: {ex.Message}");
            }
        }

        _options.ToolManifestHashes.TryGetValue(toolCall.ToolName, out var manifestHash);
        try
        {
            var minted = await _minter.MintAsync(
                _issuer,
                new CapabilityTokenOptions
                {
                    Issuer = _options.AgentId,
                    Audience = audience,
                    Capability = new CapabilityClaim
                    {
                        Tool = toolCall.ToolName,
                        Action = action!,
                        Resource = toolCall.Resource,
                        ToolManifestHash = manifestHash
                    },
                    Context = toolCall.Context ?? new CapabilityContext { CorrelationId = Guid.NewGuid().ToString("N") },
                    Lifetime = _options.DefaultTokenLifetime,
                    SenderConstraint = _options.SenderConstraint,
                    RequestBinding = binding
                },
                configureRequest: null,
                cancellationToken).ConfigureAwait(false);

            return McpTrustResult.Success(minted.Token, minted.TokenId);
        }
        catch (AgentTrustPolicyDeniedException ex)
        {
            _logger.LogWarning(
                "Policy denied MCP tool call {Tool}/{Action}: {Code}", toolCall.ToolName, action, ex.ErrorCode);
            return McpTrustResult.Denied(ex.Message);
        }
    }
}
