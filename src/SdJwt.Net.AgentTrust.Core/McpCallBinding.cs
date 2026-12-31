namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// The MCP tool call a server received, compared with the token's <see cref="RequestBinding"/>.
/// </summary>
public sealed record McpCallBinding
{
    /// <summary>
    /// Name of the tool being called.
    /// </summary>
    public required string ToolName
    {
        get; init;
    }

    /// <summary>
    /// Hash of the received arguments, from <see cref="RequestBinding.ComputeArgumentsHash"/>.
    /// Null when the server did not supply the arguments.
    /// </summary>
    public string? ArgumentsHash
    {
        get; init;
    }

    /// <summary>
    /// Hash of the tool's input schema as the server defines it.
    /// </summary>
    public string? SchemaHash
    {
        get; init;
    }

    /// <summary>
    /// Size of the canonical arguments in bytes. Null when the server did not supply the arguments.
    /// </summary>
    public int? PayloadBytes
    {
        get; init;
    }
}
