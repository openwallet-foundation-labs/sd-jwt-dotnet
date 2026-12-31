namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Represents the HTTP request data used for request binding validation.
/// Separates transport-level binding from the in-token <see cref="RequestBinding"/> claim.
/// </summary>
public sealed record HttpRequestBinding
{
    /// <summary>
    /// HTTP method (GET, POST, PUT, DELETE).
    /// </summary>
    public required string Method
    {
        get; init;
    }

    /// <summary>
    /// Canonicalized request URI.
    /// </summary>
    public required string Uri
    {
        get; init;
    }

    /// <summary>
    /// Content type of the request body.
    /// </summary>
    public string? ContentType
    {
        get; init;
    }

    /// <summary>
    /// Raw request body bytes for hash computation. Use an empty array for a request without a body. When this
    /// and <see cref="ReadBodyAsync"/> are both null the body is unknown, and a check that needs it fails.
    /// </summary>
    public byte[]? Body
    {
        get; init;
    }

    /// <summary>
    /// Reads the request body when a check needs it. Used only when <see cref="Body"/> is null, so a
    /// server can avoid buffering requests that carry no body binding or payload limit.
    /// </summary>
    public Func<CancellationToken, Task<byte[]>>? ReadBodyAsync
    {
        get; init;
    }

    /// <summary>
    /// Idempotency key the request carried.
    /// </summary>
    public string? IdempotencyKey
    {
        get; init;
    }
}
