using System.Text.Json;
using SdJwt.Net.Vc.Models;

namespace SdJwt.Net.Vc.Metadata;

/// <summary>
/// Resolves and validates JWT VC Issuer Metadata documents.
/// </summary>
public interface IJwtVcIssuerMetadataResolver
{
    /// <summary>
    /// Resolves and validates issuer metadata for the given issuer identifier.
    /// </summary>
    /// <param name="issuer">Issuer identifier (<c>iss</c>).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The validated issuer metadata result.</returns>
    Task<JwtVcIssuerMetadataResolutionResult> ResolveAsync(string issuer, CancellationToken cancellationToken = default);
}

/// <summary>
/// Options for issuer metadata resolution.
/// </summary>
public class JwtVcIssuerMetadataResolverOptions
{
    /// <summary>
    /// Maximum response body size in bytes.
    /// </summary>
    public int MaxResponseBytes { get; set; } = 512 * 1024;

    /// <summary>
    /// Whether private/local hosts are allowed.
    /// </summary>
    public bool AllowPrivateHosts { get; set; } = false;
}

/// <summary>
/// Resolution output for JWT VC Issuer Metadata.
/// </summary>
/// <param name="Metadata">Validated metadata object.</param>
/// <param name="SourceUri">Source URI used to retrieve metadata.</param>
/// <param name="RawJson">Raw response JSON.</param>
public record JwtVcIssuerMetadataResolutionResult(JwtVcIssuerMetadata Metadata, Uri SourceUri, string RawJson);

/// <summary>
/// HTTP resolver for JWT VC Issuer Metadata.
/// </summary>
public class JwtVcIssuerMetadataResolver(HttpClient httpClient, JwtVcIssuerMetadataResolverOptions? options = null) : IJwtVcIssuerMetadataResolver
{
    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly JwtVcIssuerMetadataResolverOptions _options = options ?? new JwtVcIssuerMetadataResolverOptions();

    /// <inheritdoc />
    public async Task<JwtVcIssuerMetadataResolutionResult> ResolveAsync(string issuer, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var issuerUri) ||
            !string.Equals(issuerUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(issuerUri.Query) ||
            !string.IsNullOrEmpty(issuerUri.Fragment))
        {
            throw new InvalidOperationException("Issuer identifier must be an HTTPS URL with no query or fragment.");
        }

        if (HasDotSegments(issuer))
        {
            throw new InvalidOperationException("Issuer identifier path must not contain dot-segments.");
        }

        var metadataUri = BuildWellKnownUri(issuerUri);
        var payloadBytes = await RemoteDocumentClient.GetAsync(
            _httpClient, metadataUri, "application/json", _options.MaxResponseBytes, _options.AllowPrivateHosts,
            "Issuer metadata", cancellationToken).ConfigureAwait(false);

        var rawJson = System.Text.Encoding.UTF8.GetString(payloadBytes);
        var metadata = JsonSerializer.Deserialize<JwtVcIssuerMetadata>(rawJson, SdJwtConstants.DefaultJsonSerializerOptions)
            ?? throw new InvalidOperationException("Issuer metadata response could not be parsed.");

        ValidateMetadata(metadata, issuer);
        return new JwtVcIssuerMetadataResolutionResult(metadata, metadataUri, rawJson);
    }

    private void ValidateMetadata(JwtVcIssuerMetadata metadata, string expectedIssuer)
    {
        if (string.IsNullOrWhiteSpace(metadata.Issuer))
        {
            throw new InvalidOperationException("Issuer metadata is missing required 'issuer' property.");
        }

        if (!string.Equals(metadata.Issuer, expectedIssuer, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Issuer metadata 'issuer' does not match credential 'iss'.");
        }

        var hasJwksUri = !string.IsNullOrWhiteSpace(metadata.JwksUri);
        var hasJwks = metadata.Jwks != null;
        if (hasJwksUri == hasJwks)
        {
            throw new InvalidOperationException("Issuer metadata must contain exactly one of 'jwks_uri' or 'jwks'.");
        }

        if (hasJwksUri)
        {
            if (!Uri.TryCreate(metadata.JwksUri, UriKind.Absolute, out var jwksUri) ||
                !string.Equals(jwksUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("'jwks_uri' must be an absolute HTTPS URL.");
            }
            RemoteDocumentClient.ValidateUrl(jwksUri, _options.AllowPrivateHosts);
        }

        if (hasJwks && (metadata.Jwks!.Keys == null || metadata.Jwks.Keys.Length == 0))
        {
            throw new InvalidOperationException("'jwks' must contain at least one key.");
        }
    }

    private static Uri BuildWellKnownUri(Uri issuerUri)
    {
        var issuerPath = issuerUri.AbsolutePath;
        if (issuerPath != "/")
        {
            issuerPath = issuerPath.TrimEnd('/');
        }
        else
        {
            issuerPath = string.Empty;
        }

        var builder = new UriBuilder(issuerUri)
        {
            Path = $"{SdJwtConstants.JwtVcIssuerWellKnownUri}{issuerPath}",
            Query = string.Empty,
            Fragment = string.Empty
        };
        return builder.Uri;
    }

    // Uri removes dot-segments while parsing, so this has to look at the original string
    private static bool HasDotSegments(string issuer)
    {
        var path = issuer[(issuer.IndexOf("//", StringComparison.Ordinal) + 2)..];
        return path.Replace("%2e", ".", StringComparison.OrdinalIgnoreCase)
            .Split('/', '\\')
            .Skip(1)
            .Any(segment => segment is "." or "..");
    }
}
