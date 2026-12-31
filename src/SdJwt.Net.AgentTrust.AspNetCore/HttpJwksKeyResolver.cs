using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using System.Text;
using System.Text.Json;

namespace SdJwt.Net.AgentTrust.AspNetCore;

/// <summary>
/// Resolves signing keys from the JWKS endpoints of trusted issuers. Keys are cached, and fetched again
/// early when a token names a key that is not in the cache, so a rotated key works at once.
/// </summary>
public class HttpJwksKeyResolver : IJwksKeyResolver
{
    /// <summary>
    /// Name of the HTTP client this resolver requests from the factory.
    /// </summary>
    public const string HttpClientName = "SdJwt.Net.AgentTrust.Jwks";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly Dictionary<string, IssuerKeys> _issuers = new(StringComparer.Ordinal);
    private readonly HttpJwksKeyResolverOptions _options;
    private readonly ILogger<HttpJwksKeyResolver> _logger;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new HTTP JWKS resolver.
    /// </summary>
    /// <param name="issuerJwksEndpoints">Mapping of issuer identifier to JWKS endpoint URL. HTTPS is required except on loopback.</param>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="options">Optional cache and transport limits.</param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="timeProvider">Optional clock.</param>
    public HttpJwksKeyResolver(
        IReadOnlyDictionary<string, string> issuerJwksEndpoints,
        IHttpClientFactory httpClientFactory,
        HttpJwksKeyResolverOptions? options = null,
        ILogger<HttpJwksKeyResolver>? logger = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(issuerJwksEndpoints);
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _options = options ?? new HttpJwksKeyResolverOptions();
        _logger = logger ?? NullLogger<HttpJwksKeyResolver>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;

        foreach (var (issuer, endpoint) in issuerJwksEndpoints)
        {
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            {
                throw new ArgumentException(
                    $"The JWKS endpoint of issuer '{issuer}' must be an absolute HTTPS URL.", nameof(issuerJwksEndpoints));
            }

            _issuers[issuer] = new IssuerKeys(uri);
        }
    }

    /// <inheritdoc/>
    /// <exception cref="HttpRequestException">The keys could not be fetched and no usable copy is cached.</exception>
    public Task<IReadOnlyList<SecurityKey>> ResolveKeysAsync(string issuer, CancellationToken cancellationToken = default)
        => GetKeysAsync(issuer, null, cancellationToken);

    /// <inheritdoc/>
    /// <exception cref="HttpRequestException">The keys could not be fetched and no usable copy is cached.</exception>
    public async Task<SecurityKey?> ResolveKeyAsync(string issuer, string keyId, CancellationToken cancellationToken = default)
        => Find(await GetKeysAsync(issuer, keyId, cancellationToken).ConfigureAwait(false), keyId);

    private async Task<IReadOnlyList<SecurityKey>> GetKeysAsync(string issuer, string? keyId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(issuer) || !_issuers.TryGetValue(issuer, out var entry))
        {
            return Array.Empty<SecurityKey>();
        }

        if (IsUsable(entry.Current, keyId))
        {
            return entry.Current!.Keys;
        }

        var refresh = StartRefresh(issuer, entry);
        if (entry.LastRefreshFailed && IsWithinStaleLimit(entry.Current) && (keyId == null || Find(entry.Current!.Keys, keyId) != null))
        {
            // The endpoint is down. Do not make every request wait for it.
            return entry.Current!.Keys;
        }

        await refresh.WaitAsync(cancellationToken).ConfigureAwait(false);
        var current = entry.Current;
        if (current != null &&
            (IsUsable(current, keyId: null) || (entry.LastRefreshFailed && IsWithinStaleLimit(current))))
        {
            return current.Keys;
        }

        throw new HttpRequestException($"The keys of issuer '{issuer}' are not available.");
    }

    /// <summary>
    /// Joins the request in progress, or starts one unless the last one was too recent. The request belongs to
    /// no caller, so a caller that goes away neither cancels it for the others nor resets the interval.
    /// </summary>
    private Task StartRefresh(string issuer, IssuerKeys entry)
    {
        lock (entry)
        {
            var now = _timeProvider.GetUtcNow();
            if (entry.Refresh.IsCompleted && now - entry.LastAttempt >= _options.MinRefreshInterval)
            {
                entry.LastAttempt = now;
                entry.Refresh = Task.Run(() => RefreshAsync(issuer, entry, now));
            }

            return entry.Refresh;
        }
    }

    private async Task RefreshAsync(string issuer, IssuerKeys entry, DateTimeOffset startedAt)
    {
        try
        {
            var keys = await FetchAsync(entry.Endpoint).ConfigureAwait(false);
            if (keys.Count == 0)
            {
                _logger.LogWarning("The JWKS of issuer {Issuer} has no usable key. Its tokens are rejected.", issuer);
            }

            entry.Current = new KeySet(keys, startedAt);
            entry.LastRefreshFailed = false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The JWKS of issuer {Issuer} could not be fetched.", issuer);
            entry.LastRefreshFailed = true;
        }
    }

    private bool IsWithinStaleLimit(KeySet? keys)
        => keys != null && _timeProvider.GetUtcNow() - keys.FetchedAt < _options.CacheDuration + _options.MaxStaleDuration;

    private bool IsUsable(KeySet? keys, string? keyId)
        => keys != null &&
            _timeProvider.GetUtcNow() - keys.FetchedAt < _options.CacheDuration &&
            (keyId == null || Find(keys.Keys, keyId) != null);

    private static SecurityKey? Find(IReadOnlyList<SecurityKey> keys, string keyId)
        => keys.FirstOrDefault(k => string.Equals(k.KeyId, keyId, StringComparison.Ordinal));

    private async Task<IReadOnlyList<SecurityKey>> FetchAsync(Uri endpoint)
    {
        using var timeout = new CancellationTokenSource(_options.RequestTimeout);

        using var client = _httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is { } final && final != endpoint)
        {
            // The host may supply a client that follows redirects.
            throw new HttpRequestException("The JWKS endpoint redirected to another address.");
        }

        var json = await ReadLimitedAsync(response.Content, timeout.Token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("keys", out var members) || members.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("The document is not a JSON Web Key Set.");
        }

        // An empty set is an answer, not a failure: the issuer has withdrawn its keys.
        return new JsonWebKeySet(json).Keys.Where(IsVerificationKey).ToArray();
    }

    private async Task<string> ReadLimitedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > _options.MaxResponseBytes)
            {
                throw new InvalidDataException("The key set is larger than the configured maximum.");
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static bool IsVerificationKey(JsonWebKey key)
        => key.Kty is JsonWebAlgorithmsKeyTypes.EllipticCurve or JsonWebAlgorithmsKeyTypes.RSA &&
            string.IsNullOrEmpty(key.D) &&
            (string.IsNullOrEmpty(key.Use) || key.Use == JsonWebKeyUseNames.Sig) &&
            (key.KeyOps.Count == 0 || key.KeyOps.Contains("verify"));

    private sealed class IssuerKeys(Uri endpoint)
    {
        private volatile KeySet? _current;
        private volatile bool _lastRefreshFailed;

        internal Uri Endpoint { get; } = endpoint;

        internal Task Refresh { get; set; } = Task.CompletedTask;

        internal bool LastRefreshFailed
        {
            get => _lastRefreshFailed;
            set => _lastRefreshFailed = value;
        }

        internal DateTimeOffset LastAttempt { get; set; } = DateTimeOffset.MinValue;

        internal KeySet? Current
        {
            get => _current;
            set => _current = value;
        }
    }

    private sealed record KeySet(IReadOnlyList<SecurityKey> Keys, DateTimeOffset FetchedAt);
}
