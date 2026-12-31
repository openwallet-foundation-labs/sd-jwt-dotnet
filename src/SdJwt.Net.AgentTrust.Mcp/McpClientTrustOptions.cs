using SdJwt.Net.AgentTrust.Core;

namespace SdJwt.Net.AgentTrust.Mcp;

/// <summary>
/// Configuration options for the MCP client trust interceptor.
/// </summary>
public record McpClientTrustOptions
{
    /// <summary>
    /// Agent identifier for token issuance. Required.
    /// </summary>
    public string AgentId { get; set; } = string.Empty;

    /// <summary>
    /// Mapping of tool names to audience URIs.
    /// </summary>
    public IReadOnlyDictionary<string, string> ToolAudienceMapping { get; set; } = new Dictionary<string, string>();

    /// <summary>
    /// Mapping of tool names to the action each tool performs. A call to a tool that is not listed must name its action.
    /// </summary>
    public IReadOnlyDictionary<string, string> ToolActionMapping { get; set; } = new Dictionary<string, string>();

    /// <summary>
    /// Mapping of tool names to the manifest hashes the client approved. A listed hash is put in the token.
    /// </summary>
    public IReadOnlyDictionary<string, string> ToolManifestHashes { get; set; } = new Dictionary<string, string>();

    /// <summary>
    /// Default token lifetime. Defaults to 60 seconds.
    /// </summary>
    public TimeSpan DefaultTokenLifetime { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Whether to bind each token to the tool arguments. The server must then give the arguments it
    /// received to the guard.
    /// </summary>
    public bool BindArguments
    {
        get; set;
    }

    /// <summary>
    /// Holder key each token is bound to. The host sends the matching proof with the call.
    /// </summary>
    public SenderConstraint? SenderConstraint
    {
        get; set;
    }

    /// <summary>
    /// Token header name for MCP metadata propagation.
    /// </summary>
    public string TokenHeaderName { get; set; } = "X-Agent-Trust-Token";
}
