using SdJwt.Net.AgentTrust.Core;

namespace SdJwt.Net.AgentTrust.Mcp;

/// <summary>
/// An MCP tool call as the server received it.
/// </summary>
public record McpToolCallRequest
{
    /// <summary>
    /// Name of the tool being called.
    /// </summary>
    public required string ToolName
    {
        get; init;
    }

    /// <summary>
    /// Capability token sent with the call.
    /// </summary>
    public required string Token
    {
        get; init;
    }

    /// <summary>
    /// Received arguments: the <c>arguments</c> JSON element or an object that serializes to it. Null means
    /// the call had none.
    /// </summary>
    public object? Arguments
    {
        get; init;
    }

    /// <summary>
    /// Action this call performs. Null uses <see cref="McpServerTrustOptions.ToolActionMapping"/>.
    /// </summary>
    public string? Action
    {
        get; init;
    }

    /// <summary>
    /// Resource this call accesses. The token must cover it. A token that is limited to a resource is
    /// rejected when this is not set.
    /// </summary>
    public string? Resource
    {
        get; init;
    }

    /// <summary>
    /// Hash of the tool's input schema as this server defines it, for tokens bound to a schema.
    /// </summary>
    public string? SchemaHash
    {
        get; init;
    }

    /// <summary>
    /// Proof of possession sent with the call.
    /// </summary>
    public ProofMaterial? Proof
    {
        get; init;
    }

    /// <summary>
    /// HTTP request that carried the call. Required to check a DPoP proof.
    /// </summary>
    public HttpRequestBinding? HttpRequest
    {
        get; init;
    }
}
