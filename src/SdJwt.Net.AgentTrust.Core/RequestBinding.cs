using System.Text.Json;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Binds a capability token to the actual HTTP or MCP request.
/// Enables the verifier to confirm the token is being used for the exact approved operation.
/// </summary>
public record RequestBinding
{
    /// <summary>
    /// <see cref="Method"/> value for a binding to an MCP tool call.
    /// </summary>
    public const string McpToolCallMethod = "tools/call";

    /// <summary>
    /// HTTP method (GET, POST, PUT, DELETE) or MCP method (tools/call).
    /// </summary>
    public string Method { get; set; } = string.Empty;

    /// <summary>
    /// Absolute request URI, including any query string. For an MCP tool call, the audience of the MCP server.
    /// </summary>
    public string Uri { get; set; } = string.Empty;

    /// <summary>
    /// SHA-256 hash of the canonicalized request body or MCP arguments.
    /// </summary>
    public string? BodyHash
    {
        get; set;
    }

    /// <summary>
    /// MCP tool identifier when the request targets an MCP server.
    /// </summary>
    public string? McpToolId
    {
        get; set;
    }

    /// <summary>
    /// SHA-256 hash of the MCP tool JSON schema for tamper detection.
    /// </summary>
    public string? McpToolSchemaHash
    {
        get; set;
    }

    /// <summary>
    /// SHA-256 hash of the MCP tool call arguments.
    /// </summary>
    public string? McpArgumentsHash
    {
        get; set;
    }

    /// <summary>
    /// Content type of the request body (e.g., application/json).
    /// </summary>
    public string? ContentType
    {
        get; set;
    }

    /// <summary>
    /// Idempotency key for sensitive write operations.
    /// </summary>
    public string? IdempotencyKey
    {
        get; set;
    }

    /// <summary>
    /// Whether the binding covers the arguments or body, and not only where the request is sent.
    /// </summary>
    internal bool BindsContent => !string.IsNullOrEmpty(McpArgumentsHash) || !string.IsNullOrEmpty(BodyHash);

    /// <summary>
    /// Creates a binding to one MCP tool call.
    /// </summary>
    /// <param name="audience">Audience of the MCP server.</param>
    /// <param name="toolName">Name of the tool.</param>
    /// <param name="arguments">Tool arguments. Null is bound as an empty object.</param>
    /// <param name="schemaHash">Optional hash of the tool input schema.</param>
    /// <returns>The binding.</returns>
    public static RequestBinding ForMcpToolCall(
        string audience,
        string toolName,
        object? arguments,
        string? schemaHash = null)
        => new()
        {
            Method = McpToolCallMethod,
            Uri = audience,
            McpToolId = toolName,
            McpArgumentsHash = ComputeArgumentsHash(arguments),
            McpToolSchemaHash = schemaHash
        };

    /// <summary>
    /// Computes the hash of MCP tool arguments. A missing arguments object hashes like an empty one,
    /// because MCP treats them the same.
    /// </summary>
    /// <param name="arguments">Tool arguments.</param>
    /// <returns>Base64url-encoded hash of the RFC 8785 canonical form.</returns>
    public static string ComputeArgumentsHash(object? arguments)
        => JsonCanonicalizer.ComputeHash(ToArguments(arguments));

    /// <summary>
    /// Computes the SHA-256 hash of a byte payload.
    /// </summary>
    /// <param name="payload">Payload bytes.</param>
    /// <returns>Base64url-encoded hash.</returns>
    public static string ComputeHash(byte[] payload)
    {
        if (payload == null)
        {
            throw new ArgumentNullException(nameof(payload));
        }

        return AgentTrustCrypto.Sha256Base64Url(payload);
    }

    /// <summary>
    /// Computes the SHA-256 hash of the RFC 8785 canonical form of a value, so member order and
    /// whitespace do not change the result.
    /// </summary>
    /// <param name="value">Object to serialize, or a <see cref="JsonElement"/>.</param>
    /// <returns>Base64url-encoded hash.</returns>
    /// <exception cref="FormatException">The value cannot be canonicalized. See <see cref="JsonCanonicalizer"/>.</exception>
    public static string ComputeJsonHash(object value)
    {
        if (value == null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        return JsonCanonicalizer.ComputeHash(ToElement(value));
    }

    /// <summary>
    /// Converts tool arguments to JSON. Missing arguments, including a JSON null, become an empty object.
    /// </summary>
    internal static JsonElement ToArguments(object? arguments)
        => arguments is null or JsonElement { ValueKind: JsonValueKind.Undefined or JsonValueKind.Null }
            ? ToElement(new Dictionary<string, object>())
            : ToElement(arguments);

    internal static JsonElement ToElement(object value)
        => value is JsonElement element
            ? element
            : JsonSerializer.SerializeToElement(value, value.GetType(), HashOptions);

    private static readonly JsonSerializerOptions HashOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
}
