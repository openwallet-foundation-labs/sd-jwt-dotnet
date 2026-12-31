using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Internal;
using SdJwt.Net.StatusList.Internal;
using SdJwt.Net.StatusList.Models;
using System.IdentityModel.Tokens.Jwt;
using System.Text;
using System.Text.Json;
using StatusListModel = SdJwt.Net.StatusList.Models.StatusList;

namespace SdJwt.Net.StatusList.Verifier;

/// <summary>
/// Provides status checking functionality for Referenced Tokens using Status List Tokens
/// according to RFC 10100.
/// </summary>
public class StatusListVerifier : IDisposable
{
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);

    private readonly HttpClient _httpClient;
    private readonly IMemoryCache _memoryCache;
    private readonly ILogger _logger;
    private readonly bool _ownsHttpClient;
    private readonly bool _ownsMemoryCache;

    /// <summary>
    /// Initializes a new instance of the StatusListVerifier.
    /// </summary>
    /// <param name="httpClient">Optional HTTP client for status list retrieval.</param>
    /// <param name="memoryCache">Optional memory cache for status list caching.</param>
    /// <param name="logger">Optional logger for diagnostics.</param>
    public StatusListVerifier(HttpClient? httpClient = null, IMemoryCache? memoryCache = null, ILogger<StatusListVerifier>? logger = null)
    {
        _logger = logger ?? NullLogger<StatusListVerifier>.Instance;

        if (httpClient == null)
        {
            _httpClient = new HttpClient();
            _httpClient.Timeout = TimeSpan.FromSeconds(10);
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }

        if (memoryCache == null)
        {
            _memoryCache = new MemoryCache(new MemoryCacheOptions());
            _ownsMemoryCache = true;
        }
        else
        {
            _memoryCache = memoryCache;
            _ownsMemoryCache = false;
        }
    }

    /// <summary>
    /// Checks the status of a Referenced Token using its status claim according to RFC 10100.
    /// </summary>
    /// <remarks>
    /// Per RFC 10100: Status List validation MUST NOT be performed
    /// if the Referenced Token's own validation (signature, structural validity, expiry) has
    /// already failed. Callers are responsible for validating the Referenced Token before calling
    /// this method.
    /// </remarks>
    /// <param name="statusClaim">The status claim from the Referenced Token.</param>
    /// <param name="issuerKeyProvider">Function to resolve the Status List issuer's public key.</param>
    /// <param name="options">Options for status checking.</param>
    /// <returns>The result of the status check.</returns>
    public Task<StatusCheckResult> CheckStatusAsync(
        StatusClaim statusClaim,
        Func<string, Task<SecurityKey>> issuerKeyProvider,
        StatusListOptions? options = null)
    {
        return CheckStatusAsync(statusClaim, issuerKeyProvider, options, null, CancellationToken.None);
    }

    /// <summary>
    /// Checks the status of a Referenced Token against a Status List Token with optional issuer validation.
    /// </summary>
    /// <param name="statusClaim">The status claim from the Referenced Token.</param>
    /// <param name="issuerKeyProvider">Function to resolve the Status List issuer's public key.</param>
    /// <param name="options">Options for status checking.</param>
    /// <param name="credentialIssuer">Issuer of the already validated Referenced Token.</param>
    /// <returns>The result of the status check.</returns>
    public Task<StatusCheckResult> CheckStatusAsync(
        StatusClaim statusClaim,
        Func<string, Task<SecurityKey>> issuerKeyProvider,
        StatusListOptions? options,
        string? credentialIssuer)
    {
        return CheckStatusAsync(statusClaim, issuerKeyProvider, options, credentialIssuer, CancellationToken.None);
    }

    /// <summary>
    /// Checks the status of a Referenced Token against a Status List Token, with support for cancellation.
    /// </summary>
    /// <remarks>
    /// The token cancels the HTTP request, the response body read and the delay between retries. The key
    /// callbacks take no token, so cancellation during key resolution takes effect when the callback completes.
    /// </remarks>
    /// <param name="statusClaim">The status claim from the Referenced Token.</param>
    /// <param name="issuerKeyProvider">Function to resolve the Status List issuer's public key.</param>
    /// <param name="options">Options for status checking, or <see langword="null"/> for the defaults.</param>
    /// <param name="credentialIssuer">Issuer of the already validated Referenced Token, or <see langword="null"/> to use <see cref="StatusListOptions.CredentialIssuer"/>.</param>
    /// <param name="cancellationToken">Token that cancels the check.</param>
    /// <returns>The result of the status check.</returns>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was cancelled. This applies even when
    /// <see cref="StatusListOptions.FailOnStatusCheckError"/> is <see langword="false"/>.
    /// </exception>
    public async Task<StatusCheckResult> CheckStatusAsync(
        StatusClaim statusClaim,
        Func<string, Task<SecurityKey>> issuerKeyProvider,
        StatusListOptions? options,
        string? credentialIssuer,
        CancellationToken cancellationToken)
    {
        if (statusClaim?.StatusList == null)
            throw new ArgumentException("Status claim with status_list is required", nameof(statusClaim));
        if (issuerKeyProvider == null)
            throw new ArgumentNullException(nameof(issuerKeyProvider));

        cancellationToken.ThrowIfCancellationRequested();

        options ??= new StatusListOptions();

        credentialIssuer ??= options.CredentialIssuer;

        if (!options.EnableStatusChecking)
        {
            _logger.LogDebug("Status checking is disabled");
            return new StatusCheckResult { Status = StatusType.NotChecked, StatusValue = -1 };
        }

        if (options.ValidateStatusListIssuer && string.IsNullOrWhiteSpace(credentialIssuer))
            throw new ArgumentException("Credential issuer is required when status list issuer validation is enabled", nameof(credentialIssuer));

        var statusList = statusClaim.StatusList;
        var credentialIndex = statusList.Index;
        var statusListUri = statusList.Uri;

        if (string.IsNullOrEmpty(statusListUri))
            throw new ArgumentException("Status list URI is required", nameof(statusClaim));

        if (credentialIndex < 0)
            throw new ArgumentException("Status list index must be non-negative", nameof(statusClaim));

        _logger.LogInformation("Checking status for Referenced Token index {Index} from URI {Uri}", credentialIndex, statusListUri);

        try
        {
            // Get Status List Token
            var (statusListToken, etag, fromCache) = await GetStatusListTokenAsync(statusListUri, options, cancellationToken);

            // Parse and validate the token
            var statusListPayload = await ParseAndValidateStatusListTokenAsync(statusListToken, issuerKeyProvider, statusListUri, options, credentialIssuer);
            cancellationToken.ThrowIfCancellationRequested();

            // Cache only validated tokens, so that a bad response cannot fail later checks
            if (options.CacheStatusLists && !fromCache)
            {
                CacheStatusListToken(statusListUri, statusListToken, etag, statusListPayload.TimeToLive, options);
            }

            // Check the status
            var statusResult = await CheckTokenStatusAsync(statusListPayload, credentialIndex, options);

            _logger.LogInformation("Status check completed for Referenced Token index {Index}: Status={Status} ({StatusValue})",
                credentialIndex, statusResult.Status.GetName(), statusResult.StatusValue);

            return statusResult;
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested)
        {
            throw CreateCancelledException(ex, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to check status for Referenced Token index {Index} from URI {Uri}", credentialIndex, statusListUri);

            if (options.FailOnStatusCheckError)
                throw;

            // Return conservative result if configured to continue on errors
            return new StatusCheckResult
            {
                Status = StatusType.Invalid,
                StatusValue = -1,
                RetrievedAt = DateTime.UtcNow,
                StatusListUri = statusListUri
            };
        }
    }

    /// <summary>
    /// Retrieves Status List Aggregation from the specified URI.
    /// </summary>
    /// <param name="aggregationUri">The URI of the Status List Aggregation.</param>
    /// <param name="options">Options for the request.</param>
    /// <returns>The Status List Aggregation containing URIs of Status List Tokens.</returns>
    public Task<StatusListAggregation> GetStatusListAggregationAsync(string aggregationUri, StatusListOptions? options = null)
    {
        return GetStatusListAggregationAsync(aggregationUri, options, CancellationToken.None);
    }

    /// <summary>
    /// Retrieves Status List Aggregation from the specified URI, with support for cancellation.
    /// </summary>
    /// <param name="aggregationUri">The URI of the Status List Aggregation.</param>
    /// <param name="options">Options for the request, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Token that cancels the HTTP request, the response body read and the delay between retries.</param>
    /// <returns>The Status List Aggregation containing URIs of Status List Tokens.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task<StatusListAggregation> GetStatusListAggregationAsync(
        string aggregationUri,
        StatusListOptions? options,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(aggregationUri))
            throw new ArgumentException("Aggregation URI cannot be null or empty", nameof(aggregationUri));

        options ??= new StatusListOptions();

        _logger.LogDebug("Fetching Status List Aggregation from URI {Uri}", aggregationUri);

        var json = await FetchAggregationAsync(aggregationUri, options, cancellationToken);
        var aggregation = JsonSerializer.Deserialize<StatusListAggregation>(json, SdJwtConstants.DefaultJsonSerializerOptions);

        if (aggregation?.StatusLists == null || aggregation.StatusLists.Length == 0)
            throw new InvalidOperationException("Invalid Status List Aggregation: no status lists found");

        return aggregation;
    }

    private async Task<string> FetchAggregationAsync(string aggregationUri, StatusListOptions options, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await ExecuteWithRetryAsync(
                () => SendAsync(aggregationUri, "application/json", null, cancellationToken), options.RetryPolicy, cancellationToken);
            response.EnsureSuccessStatusCode();

            return await ReadContentAsync(response, options, "Status List Aggregation", cancellationToken);
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested)
        {
            throw CreateCancelledException(ex, cancellationToken);
        }
    }

    /// <summary>
    /// Creates the exception for a cancelled operation. It always carries the token of the caller, because
    /// the HTTP stack can report a linked token or a network error instead.
    /// </summary>
    private static OperationCanceledException CreateCancelledException(Exception cause, CancellationToken cancellationToken)
    {
        return new OperationCanceledException("The status list operation was cancelled.", cause, cancellationToken);
    }

    /// <summary>
    /// Retrieves a Status List Token from the cache or from the specified URI.
    /// Implements the HTTP fetching rules per RFC 10100,
    /// including Accept header negotiation and conditional requests.
    /// A fetched token is not validated yet, so the caller caches it after validation.
    /// </summary>
    private async Task<(byte[] Token, string? ETag, bool FromCache)> GetStatusListTokenAsync(string uri, StatusListOptions options, CancellationToken cancellationToken)
    {
        var (cacheKey, etagKey) = GetCacheKeys(uri, options);

        // Check cache first
        if (options.CacheStatusLists && _memoryCache.TryGetValue(cacheKey, out byte[]? cachedToken))
        {
            _logger.LogDebug("Retrieved Status List Token from cache for URI {Uri}", uri);
            return (cachedToken!, null, true);
        }

        _logger.LogDebug("Fetching Status List Token from URI {Uri}", uri);

        var mediaType = options.TokenFormat == StatusListTokenFormat.Cwt
            ? StatusListConstants.CwtMediaType
            : StatusListConstants.JwtMediaType;
        var headers = new Dictionary<string, string>(options.CustomHeaders);

        // Use conditional requests if enabled
        if (options.UseConditionalRequests && _memoryCache.TryGetValue(etagKey, out string? etag) && etag != null)
        {
            headers["If-None-Match"] = etag;
        }

        // Perform request with retry logic
        using var response = await ExecuteWithRetryAsync(
            () => SendAsync(uri, mediaType, headers, cancellationToken), options.RetryPolicy, cancellationToken);

        if (response.StatusCode == System.Net.HttpStatusCode.NotModified)
        {
            // Content hasn't changed, return cached version
            if (_memoryCache.TryGetValue(cacheKey, out cachedToken))
                return (cachedToken!, null, true);
        }

        response.EnsureSuccessStatusCode();

        var statusListToken = await ReadBytesAsync(response, options, "Status List Token", cancellationToken);

        return (statusListToken, response.Headers.ETag?.Tag, false);
    }

    /// <summary>
    /// Returns the cache keys of a token and its ETag. The same URI can serve both formats, so they are cached separately.
    /// </summary>
    private static (string Token, string ETag) GetCacheKeys(string uri, StatusListOptions options)
    {
        return ($"status_list:{options.TokenFormat}:{uri}", $"etag:{options.TokenFormat}:{uri}");
    }

    /// <summary>
    /// Caches a validated Status List Token and its ETag for the configured duration, or for the ttl of the token if that is shorter.
    /// </summary>
    private void CacheStatusListToken(string uri, byte[] statusListToken, string? etag, int? timeToLive, StatusListOptions options)
    {
        var (cacheKey, etagKey) = GetCacheKeys(uri, options);

        var cacheDuration = options.CacheDuration;
        if (timeToLive > 0 && timeToLive.Value < cacheDuration.TotalSeconds)
        {
            cacheDuration = TimeSpan.FromSeconds(timeToLive.Value);
        }

        var cacheOptions = new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = cacheDuration,
            Size = 1
        };

        _memoryCache.Set(cacheKey, statusListToken, cacheOptions);

        // Cache ETag for conditional requests
        if (etag != null)
        {
            _memoryCache.Set(etagKey, etag, cacheOptions);
        }

        _logger.LogDebug("Cached Status List Token for URI {Uri} with duration {Duration}", uri, cacheDuration);
    }

    /// <summary>
    /// Parses and validates a Status List Token according to RFC 10100.
    /// </summary>
    private static async Task<StatusListTokenPayload> ParseAndValidateStatusListTokenAsync(
        byte[] statusListToken,
        Func<string, Task<SecurityKey>> issuerKeyProvider,
        string expectedSubject,
        StatusListOptions options,
        string? credentialIssuer)
    {
        var payload = options.TokenFormat == StatusListTokenFormat.Cwt
            ? await ValidateCwtAsync(statusListToken, issuerKeyProvider, expectedSubject, options, credentialIssuer)
            : await ValidateJwtAsync(Encoding.UTF8.GetString(statusListToken), issuerKeyProvider, expectedSubject, options, credentialIssuer);

        // Check token age
        if (options.MaxStatusListAge > TimeSpan.Zero)
        {
            var tokenAge = DateTime.UtcNow - DateTimeOffset.FromUnixTimeSeconds(payload.IssuedAt).DateTime;
            if (tokenAge > options.MaxStatusListAge)
            {
                throw new SecurityTokenException($"Status List Token is too old: {tokenAge.TotalHours:F1} hours");
            }
        }

        // Validate status list structure
        var statusList = payload.StatusList;
        if (statusList.Bits != 1 && statusList.Bits != 2 && statusList.Bits != 4 && statusList.Bits != 8)
            throw new SecurityTokenException($"Invalid bits value: {statusList.Bits}. Must be 1, 2, 4, or 8");

        if (string.IsNullOrEmpty(statusList.List))
            throw new SecurityTokenException("Status List lst field is required");

        return payload;
    }

    private static async Task<StatusListTokenPayload> ValidateCwtAsync(
        byte[] statusListToken,
        Func<string, Task<SecurityKey>> issuerKeyProvider,
        string expectedSubject,
        StatusListOptions options,
        string? credentialIssuer)
    {
        var token = StatusListCwt.Decode(statusListToken);
        var payload = token.Payload;
        EnsureExpectedParties(payload.Subject, token.Issuer, expectedSubject, options, credentialIssuer);

        SecurityKey signingKey;
        if (options.CwtSigningKeyResolver != null)
        {
            signingKey = await options.CwtSigningKeyResolver(token.CreateKeyContext())
                ?? throw new SecurityTokenException("No signing key was resolved for the Status List Token");
        }
        else
        {
            signingKey = await issuerKeyProvider(string.IsNullOrEmpty(token.Issuer) ? payload.Subject : token.Issuer);
        }

        token.VerifySignature(signingKey);

        if (options.ValidateStatusListTiming)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var clockSkew = (long)ClockSkew.TotalSeconds;
            if (payload.ExpiresAt < now - clockSkew)
                throw new SecurityTokenExpiredException("Status List Token has expired");
            if (token.NotBefore > now + clockSkew)
                throw new SecurityTokenNotYetValidException("Status List Token is not valid yet");
        }

        return payload;
    }

    private static void EnsureExpectedParties(
        string? subject,
        string? issuer,
        string expectedSubject,
        StatusListOptions options,
        string? credentialIssuer)
    {
        // Validate subject matches expected URI
        if (subject != expectedSubject)
        {
            throw new SecurityTokenException($"Subject claim mismatch: expected '{expectedSubject}', found '{subject}'");
        }

        if (options.ValidateStatusListIssuer && !string.Equals(issuer, credentialIssuer, StringComparison.Ordinal))
        {
            throw new SecurityTokenException("Status List Token issuer does not match the credential issuer");
        }
    }

    private static int? ReadTimeToLive(JwtSecurityToken jwt)
    {
        var claim = jwt.Claims.FirstOrDefault(c => c.Type == "ttl")?.Value;
        return int.TryParse(claim, out var ttl) ? ttl : null;
    }

    private static async Task<StatusListTokenPayload> ValidateJwtAsync(
        string statusListToken,
        Func<string, Task<SecurityKey>> issuerKeyProvider,
        string expectedSubject,
        StatusListOptions options,
        string? credentialIssuer)
    {
        var tokenHandler = new JwtSecurityTokenHandler();

        // Read token without validation first to get claims
        var unvalidatedToken = tokenHandler.ReadJwtToken(statusListToken);

        // Validate token type
        if (unvalidatedToken.Header.Typ != StatusListConstants.JwtType)
        {
            throw new SecurityTokenException($"Invalid token type: expected '{StatusListConstants.JwtType}', found '{unvalidatedToken.Header.Typ}'");
        }

        EnsureExpectedParties(unvalidatedToken.Subject, unvalidatedToken.Issuer, expectedSubject, options, credentialIssuer);

        SecurityKey signingKey;
        if (options.SigningKeyResolver != null)
        {
            signingKey = await options.SigningKeyResolver(unvalidatedToken)
                ?? throw new SecurityTokenException("No signing key was resolved for the Status List Token");
        }
        else if (!string.IsNullOrEmpty(unvalidatedToken.Issuer))
        {
            signingKey = await issuerKeyProvider(unvalidatedToken.Issuer);
        }
        else
        {
            // Use subject for key resolution if no issuer
            signingKey = await issuerKeyProvider(unvalidatedToken.Subject);
        }

        // Validate token signature and structure
        var validationParameters = new TokenValidationParameters
        {
            ValidateIssuer = options.ValidateStatusListIssuer,
            ValidIssuer = credentialIssuer,
            ValidateAudience = false,
            ValidateLifetime = options.ValidateStatusListTiming,
            // RFC 10100 only recommends exp. Without it, MaxStatusListAge limits how old the token can be.
            RequireExpirationTime = false,
            IssuerSigningKey = signingKey,
            ClockSkew = ClockSkew
        };

        var principal = tokenHandler.ValidateToken(statusListToken, validationParameters, out var validatedToken);
        var jwt = (JwtSecurityToken)validatedToken;

        // Validate required claims
        if (string.IsNullOrEmpty(jwt.Subject))
            throw new SecurityTokenException("Status List Token must have a subject claim");

        var iatClaim = jwt.Claims.FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Iat)?.Value;
        if (string.IsNullOrEmpty(iatClaim) || !long.TryParse(iatClaim, out var iat))
            throw new SecurityTokenException("Status List Token must have a valid iat claim");

        // Extract and validate Status List
        var statusListClaim = jwt.Claims.FirstOrDefault(c => c.Type == "status_list")?.Value
            ?? throw new SecurityTokenException("status_list claim not found in token");

        var statusList = JsonSerializer.Deserialize<StatusListModel>(statusListClaim, SdJwtConstants.DefaultJsonSerializerOptions)
            ?? throw new SecurityTokenException("Failed to deserialize status_list claim");

        // Extract optional claims
        var expClaim = jwt.Claims.FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Exp)?.Value;
        long? exp = null;
        if (!string.IsNullOrEmpty(expClaim) && long.TryParse(expClaim, out var expValue))
        {
            exp = expValue;
        }

        return new StatusListTokenPayload
        {
            Subject = jwt.Subject,
            IssuedAt = iat,
            ExpiresAt = exp,
            TimeToLive = ReadTimeToLive(jwt),
            StatusList = statusList
        };
    }

    /// <summary>
    /// Checks the status of a specific Referenced Token within the Status List.
    /// </summary>
    private async Task<StatusCheckResult> CheckTokenStatusAsync(
        StatusListTokenPayload payload,
        int tokenIndex,
        StatusListOptions options)
    {
        var statusList = payload.StatusList;

        // Decompress Status List
        var statusValues = await StatusListCodec.DecodeAsync(statusList.List, statusList.Bits, options.MaxDecompressedBytes);

        // Check if token index is within range
        if (tokenIndex >= statusValues.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(tokenIndex),
                $"Token index {tokenIndex} is out of range (max: {statusValues.Length - 1})");
        }

        // Get status value for the token
        var statusValue = statusValues[tokenIndex];
        var statusType = StatusTypeExtensions.FromValue(statusValue);

        var result = new StatusCheckResult
        {
            Status = statusType,
            StatusValue = statusValue,
            RetrievedAt = DateTime.UtcNow,
            FromCache = false, // TODO: Track this properly
            StatusListUri = payload.Subject
        };

        return result;
    }

    /// <summary>
    /// Sends a GET request. A request message cannot be sent twice, so every attempt needs its own.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(string uri, string accept, Dictionary<string, string>? headers, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Add("Accept", accept);
        foreach (var header in headers ?? new Dictionary<string, string>())
        {
            request.Headers.Add(header.Key, header.Value);
        }

        return await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private async Task<string> ReadContentAsync(HttpResponseMessage response, StatusListOptions options, string description, CancellationToken cancellationToken)
    {
        return Encoding.UTF8.GetString(await ReadBytesAsync(response, options, description, cancellationToken));
    }

    private Task<byte[]> ReadBytesAsync(HttpResponseMessage response, StatusListOptions options, string description, CancellationToken cancellationToken)
    {
        return BoundedHttpContent.ReadAsync(response.Content, options.MaxResponseBytes, _httpClient.Timeout, description, cancellationToken);
    }

    /// <summary>
    /// Executes an operation with retry logic. An HTTP timeout is retried; cancellation by the caller is not.
    /// </summary>
    private async Task<T> ExecuteWithRetryAsync<T>(Func<Task<T>> operation, RetryPolicy retryPolicy, CancellationToken cancellationToken)
    {
        var lastException = new Exception();

        for (int attempt = 0; attempt <= retryPolicy.MaxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                return await operation();
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastException = ex;

                if (attempt == retryPolicy.MaxRetries)
                    break;

                var delay = retryPolicy.BaseDelay;
                if (retryPolicy.UseExponentialBackoff)
                {
                    delay = TimeSpan.FromMilliseconds(delay.TotalMilliseconds * Math.Pow(2, attempt));
                    delay = delay > retryPolicy.MaxDelay ? retryPolicy.MaxDelay : delay;
                }

                _logger.LogWarning("Operation failed on attempt {Attempt}, retrying in {Delay}ms: {Error}",
                    attempt + 1, delay.TotalMilliseconds, ex.Message);

                await Task.Delay(delay, cancellationToken);
            }
        }

        throw new Exception($"Operation failed after {retryPolicy.MaxRetries + 1} attempts", lastException);
    }

    /// <summary>
    /// Disposes resources used by the StatusListVerifier.
    /// </summary>
    public void Dispose()
    {
        if (_ownsHttpClient)
            _httpClient?.Dispose();

        if (_ownsMemoryCache)
            _memoryCache?.Dispose();
    }
}
