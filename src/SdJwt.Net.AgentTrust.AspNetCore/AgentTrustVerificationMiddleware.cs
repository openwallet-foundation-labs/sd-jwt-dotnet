using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

namespace SdJwt.Net.AgentTrust.AspNetCore;

/// <summary>
/// ASP.NET Core middleware for inbound capability token verification. The request reaches the application
/// only after the token, its proof and binding, and the policy are checked and the decision is recorded.
/// </summary>
public class AgentTrustVerificationMiddleware
{
    private const string DpopScheme = "DPoP";
    private const string DpopAlgorithms = "ES256 ES384 ES512 PS256 PS384 PS512 RS256 RS384 RS512";

    private readonly RequestDelegate _next;
    private readonly PolicyEnforcedVerifier _verifier;
    private readonly AgentTrustVerificationOptions _options;

    /// <summary>
    /// Initializes middleware.
    /// </summary>
    /// <param name="next">Next middleware.</param>
    /// <param name="verifier">Token verifier.</param>
    /// <param name="policyEngine">Policy engine.</param>
    /// <param name="receiptWriter">Writer that records every decision.</param>
    /// <param name="options">Options.</param>
    /// <param name="keyResolver">Optional key resolver, used when the options have none.</param>
    /// <param name="logger">Optional logger.</param>
    public AgentTrustVerificationMiddleware(
        RequestDelegate next,
        CapabilityTokenVerifier verifier,
        IPolicyEngine policyEngine,
        IReceiptWriter receiptWriter,
        IOptions<AgentTrustVerificationOptions> options,
        IJwksKeyResolver? keyResolver = null,
        ILogger<PolicyEnforcedVerifier>? logger = null)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _verifier = new PolicyEnforcedVerifier(verifier, policyEngine, receiptWriter, logger);
        var configured = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _options = configured with
        {
            KeyResolver = configured.KeyResolver ?? keyResolver
        };
    }

    /// <summary>
    /// Middleware execution.
    /// </summary>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var required = context.GetEndpoint()?.Metadata.GetOrderedMetadata<RequireCapabilityAttribute>() ?? [];
        if (required.Count == 0 && IsExcluded(context.Request.Path))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        if (context.GetCapabilityVerification() is { } earlier && IsErrorHandling(context))
        {
            // An error page runs the pipeline again for a request whose token is already used.
            await ContinueAsync(context, earlier, required).ConfigureAwait(false);
            return;
        }

        var headers = context.Request.Headers;
        var tokenHeader = headers[_options.TokenHeaderName];
        if (tokenHeader.Count > 1)
        {
            Challenge(context, StatusCodes.Status400BadRequest, _options.TokenHeaderPrefix, "invalid_request");
            return;
        }

        if (!TryReadToken(tokenHeader, out var token, out var isDpop))
        {
            // RFC 6750, Section 3.1: a request without credentials gets a challenge with no error code.
            Challenge(context, StatusCodes.Status401Unauthorized, _options.TokenHeaderPrefix, null);
            Challenge(context, StatusCodes.Status401Unauthorized, DpopScheme, null);
            return;
        }

        var proofHeader = headers[_options.DpopHeaderName];
        isDpop |= string.IsNullOrEmpty(_options.TokenHeaderPrefix) && proofHeader.Count > 0;
        if (isDpop && (proofHeader.Count != 1 || string.IsNullOrWhiteSpace(proofHeader)))
        {
            Challenge(context, StatusCodes.Status401Unauthorized, DpopScheme, "invalid_dpop_proof");
            return;
        }

        var body = new BoundedBody(context.Request, _options.MaxVerifiedBodyBytes);
        var certificate = context.Connection.ClientCertificate;
        var result = await _verifier.VerifyAsync(
            token,
            _options.CreateContext() with
            {
                ExpectedToolId = required.Count > 0 ? required[^1].Tool : null,
                ExpectedAction = required.Count > 0 ? required[^1].Action : null,
                ExpectedResource = required.Count > 0 ? required[^1].Resource : null,
                ActualRequest = new HttpRequestBinding
                {
                    Method = context.Request.Method,
                    Uri = GetRequestUri(context.Request),
                    ContentType = context.Request.ContentType,
                    IdempotencyKey = SingleValue(headers[_options.IdempotencyKeyHeaderName]),
                    Body = body.IsKnownToBeEmpty ? [] : null,
                    ReadBodyAsync = body.ReadAsync
                },
                ProofMaterial = new ProofMaterial
                {
                    // A proof sent with the Bearer scheme is ignored, so a token bound to a DPoP key is
                    // rejected there, as RFC 9449, Section 7.2 requires.
                    DpopProof = isDpop ? proofHeader.ToString() : null,
                    MtlsCertificateThumbprint = certificate == null
                        ? null
                        : MtlsSenderConstraintValidator.ComputeCertificateThumbprint(certificate)
                }
            },
            request => _options.ConfigurePolicyRequest?.Invoke(context, request),
            context.RequestAborted).ConfigureAwait(false);

        if (!result.IsValid)
        {
            Reject(context, result, isDpop, body.FailureStatus);
            return;
        }

        context.Items[AgentTrustContextKeys.VerificationResult] = result;
        await ContinueAsync(context, result, required).ConfigureAwait(false);
    }

    private async Task ContinueAsync(
        HttpContext context,
        CapabilityVerificationResult result,
        IReadOnlyList<RequireCapabilityAttribute> required)
    {
        // The attribute is only a filter in MVC, so it is checked here for every kind of endpoint.
        if (required.All(r => r.IsMetBy(result.Capability)))
        {
            await _next(context).ConfigureAwait(false);
        }
        else
        {
            Challenge(context, StatusCodes.Status403Forbidden, _options.TokenHeaderPrefix, "insufficient_scope");
        }
    }

    private static bool IsErrorHandling(HttpContext context)
        => context.Features.Get<IExceptionHandlerFeature>() != null ||
            context.Features.Get<IStatusCodeReExecuteFeature>() != null;

    private void Reject(HttpContext context, CapabilityVerificationResult result, bool isDpop, int? bodyStatus)
    {
        var scheme = isDpop ? DpopScheme : _options.TokenHeaderPrefix;
        if (bodyStatus != null)
        {
            context.Response.StatusCode = bodyStatus.Value;
            return;
        }

        switch (result.FailureKind)
        {
            case CapabilityFailureKind.InvalidProof
                when !isDpop && result.ErrorCode is "missing_client_certificate" or "mtls_thumbprint_mismatch":
                Challenge(context, StatusCodes.Status401Unauthorized, scheme, "invalid_token");
                break;
            case CapabilityFailureKind.InvalidProof:
                Challenge(context, StatusCodes.Status401Unauthorized, DpopScheme, isDpop ? "invalid_dpop_proof" : "invalid_token");
                break;
            case CapabilityFailureKind.InsufficientScope:
                Challenge(context, StatusCodes.Status403Forbidden, scheme, "insufficient_scope");
                break;
            case CapabilityFailureKind.Unavailable:
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                break;
            case CapabilityFailureKind.Configuration:
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                break;
            default:
                Challenge(context, StatusCodes.Status401Unauthorized, scheme, "invalid_token");
                break;
        }
    }

    private static void Challenge(HttpContext context, int statusCode, string scheme, string? error)
    {
        context.Response.StatusCode = statusCode;
        var isDpop = string.Equals(scheme, DpopScheme, StringComparison.OrdinalIgnoreCase);
        var parameters = new List<string>();
        if (error != null)
        {
            parameters.Add($"error=\"{error}\"");
        }

        if (isDpop)
        {
            parameters.Add($"algs=\"{DpopAlgorithms}\"");
        }

        var name = string.IsNullOrEmpty(scheme) ? "Bearer" : scheme;
        context.Response.Headers.Append(
            HeaderNames.WWWAuthenticate,
            parameters.Count == 0 ? name : $"{name} {string.Join(", ", parameters)}");
    }

    private bool TryReadToken(StringValues header, out string token, out bool isDpop)
    {
        var value = header.ToString().Trim();
        token = value;
        isDpop = false;
        if (value.Length == 0)
        {
            return false;
        }

        var separator = value.IndexOf(' ');
        if (separator < 0)
        {
            return string.IsNullOrEmpty(_options.TokenHeaderPrefix);
        }

        var scheme = value[..separator];
        token = value[(separator + 1)..].Trim();
        isDpop = string.Equals(scheme, DpopScheme, StringComparison.OrdinalIgnoreCase);
        return token.Length > 0 &&
            (isDpop || string.Equals(scheme, _options.TokenHeaderPrefix, StringComparison.OrdinalIgnoreCase));
    }

    private string GetRequestUri(HttpRequest request)
    {
        // The target as it was sent. Request.Path is decoded and may have been rewritten, so the URL the
        // client signed cannot be rebuilt from it.
        var target = request.HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (!string.IsNullOrEmpty(target) && target[0] != '/')
        {
            // Absolute form, "GET http://host/path".
            var authority = target.IndexOf("://", StringComparison.Ordinal);
            var path = authority < 0 ? -1 : target.IndexOfAny(['/', '?'], authority + 3);
            target = path < 0 ? null : target[path] == '?' ? "/" + target[path..] : target[path..];
        }

        if (string.IsNullOrEmpty(target))
        {
            target = UriHelper.BuildRelative(request.PathBase, request.Path, request.QueryString);
        }

        // The server treats these as ordinary characters. A URI parser would cut the URL short or change it.
        target = target.Replace("#", "%23", StringComparison.Ordinal).Replace("\\", "%5C", StringComparison.Ordinal);
        var origin = string.IsNullOrEmpty(_options.PublicOrigin)
            ? $"{request.Scheme}://{request.Host.ToUriComponent()}"
            : _options.PublicOrigin.TrimEnd('/');
        return origin + target;
    }

    private static string? SingleValue(StringValues values) => values.Count == 1 ? values.ToString() : null;

    private bool IsExcluded(PathString path)
    {
        var candidate = path.Value ?? string.Empty;
        foreach (var pattern in _options.ExcludedPaths)
        {
            if (pattern.EndsWith('*'))
            {
                if (candidate.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (string.Equals(candidate, pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Buffers the request body up to a limit and rewinds it for the application.
    /// </summary>
    private sealed class BoundedBody(HttpRequest request, int limit)
    {
        /// <summary>
        /// Status for a body that could not be read because of the client. Null when there was no such failure.
        /// </summary>
        internal int? FailureStatus
        {
            get; private set;
        }

        internal bool IsKnownToBeEmpty
            => request.ContentLength == 0 ||
                request.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == false;

        internal async Task<byte[]> ReadAsync(CancellationToken cancellationToken)
        {
            if (request.ContentLength > limit)
            {
                throw TooLarge();
            }

            // An earlier component may have read the body. A buffered one is read again from its start.
            var isRepeatable = request.Body.CanSeek;
            request.EnableBuffering();
            request.Body.Position = 0;
            using var buffer = new MemoryStream();
            try
            {
                var chunk = new byte[8192];
                int read;
                while ((read = await request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + read > limit)
                    {
                        throw TooLarge();
                    }

                    buffer.Write(chunk, 0, read);
                }
            }
            catch (BadHttpRequestException ex)
            {
                FailureStatus = ex.StatusCode;
                throw;
            }

            if (buffer.Length < request.ContentLength || (!isRepeatable && buffer.Length == 0 && MayHaveBody()))
            {
                throw new InvalidOperationException(
                    "The request body was read before the capability token was verified. Move that component after this middleware, or enable buffering before it.");
            }

            request.Body.Position = 0;
            return buffer.ToArray();
        }

        private bool MayHaveBody()
            => request.ContentLength == null &&
                request.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true;

        private InvalidDataException TooLarge()
        {
            FailureStatus = StatusCodes.Status413PayloadTooLarge;
            return new InvalidDataException("The request body is larger than the middleware is configured to verify.");
        }
    }
}
