using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

namespace SdJwt.Net.AgentTrust.Maf;

/// <summary>
/// Adapter for MCP tool calls.
/// </summary>
public class McpTrustAdapter
{
    private readonly CapabilityTokenIssuer _issuer;
    private readonly PolicyEnforcedMinter _minter;
    private readonly string _agentId;
    private readonly IReadOnlyDictionary<string, string> _toolAudienceMapping;
    private readonly IReadOnlyDictionary<string, string> _toolActionMapping;

    /// <summary>
    /// Initializes a new adapter.
    /// </summary>
    /// <param name="issuer">Token issuer.</param>
    /// <param name="policyEngine">Policy engine.</param>
    /// <param name="agentId">Issuer agent identifier.</param>
    /// <param name="toolAudienceMapping">Audience by tool name.</param>
    /// <param name="toolActionMapping">Action each tool performs, by tool name.</param>
    /// <param name="receiptWriter">Optional writer that records every decision.</param>
    public McpTrustAdapter(
        CapabilityTokenIssuer issuer,
        IPolicyEngine policyEngine,
        string agentId,
        IReadOnlyDictionary<string, string> toolAudienceMapping,
        IReadOnlyDictionary<string, string> toolActionMapping,
        IReceiptWriter? receiptWriter = null)
    {
        _issuer = issuer ?? throw new ArgumentNullException(nameof(issuer));
        _minter = new PolicyEnforcedMinter(policyEngine, receiptWriter);
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        _agentId = agentId;
        _toolAudienceMapping = toolAudienceMapping ?? throw new ArgumentNullException(nameof(toolAudienceMapping));
        _toolActionMapping = toolActionMapping ?? throw new ArgumentNullException(nameof(toolActionMapping));
    }

    /// <summary>
    /// Mints a capability token for a tool call. The action comes from the mapping, never from the arguments,
    /// because a model writes those.
    /// </summary>
    /// <param name="toolName">Tool name.</param>
    /// <param name="context">Correlation context.</param>
    /// <param name="requestBinding">Optional binding. See <see cref="RequestBinding.ForMcpToolCall"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The minted token.</returns>
    /// <exception cref="AgentTrustPolicyDeniedException">The policy does not permit the call.</exception>
    /// <exception cref="InvalidOperationException">The tool has no audience or action.</exception>
    public Task<CapabilityTokenResult> MintForToolCallAsync(
        string toolName,
        CapabilityContext context,
        RequestBinding? requestBinding = null,
        CancellationToken cancellationToken = default)
    {
        if (!_toolAudienceMapping.TryGetValue(toolName, out var audience))
        {
            throw new InvalidOperationException($"No audience mapping found for tool '{toolName}'.");
        }

        if (!_toolActionMapping.TryGetValue(toolName, out var action))
        {
            throw new InvalidOperationException($"No action mapping found for tool '{toolName}'.");
        }

        return _minter.MintAsync(
            _issuer,
            new CapabilityTokenOptions
            {
                Issuer = _agentId,
                Audience = audience,
                Capability = new CapabilityClaim { Tool = toolName, Action = action },
                Context = context,
                Lifetime = TimeSpan.FromSeconds(60),
                RequestBinding = requestBinding
            },
            configureRequest: null,
            cancellationToken);
    }
}
