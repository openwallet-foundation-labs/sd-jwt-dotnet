namespace SdJwt.Net.AgentTrust.AspNetCore;

/// <summary>
/// Cache and transport limits for <see cref="HttpJwksKeyResolver"/>.
/// </summary>
public record HttpJwksKeyResolverOptions
{
    /// <summary>
    /// How long fetched keys are used before they are fetched again. This bounds how long a key that the
    /// issuer withdrew is still accepted.
    /// </summary>
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// How long expired keys are still used while the endpoint does not answer.
    /// </summary>
    public TimeSpan MaxStaleDuration { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Shortest time between two requests for one issuer. It stops tokens with unknown key ids from
    /// causing a request each.
    /// </summary>
    public TimeSpan MinRefreshInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Time allowed for one request.
    /// </summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Largest accepted key set, in bytes.
    /// </summary>
    public int MaxResponseBytes { get; set; } = 256 * 1024;
}
