using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

namespace SdJwt.Net.AgentTrust.Mcp;

/// <summary>
/// Configuration options for the MCP server trust guard.
/// </summary>
public record McpServerTrustOptions : CapabilityVerificationSettings
{
    /// <summary>
    /// Mapping of tool names to the action each tool performs. A token for a listed tool must grant that
    /// action. For a tool that is not listed, only the policy decides which actions are accepted.
    /// </summary>
    public IReadOnlyDictionary<string, string> ToolActionMapping { get; set; } = new Dictionary<string, string>();

    /// <summary>
    /// Adds data from the call to the policy request, such as the signed-in user.
    /// </summary>
    public Action<McpToolCallRequest, PolicyRequest>? ConfigurePolicyRequest
    {
        get; set;
    }
}
