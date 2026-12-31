using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.Models;
using SdJwt.Net.Utils;
using SdJwt.Net.Verifier;
using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Verifies SD-JWT capability tokens. Every check runs before the token is recorded as used, and any
/// failure to complete a check rejects the token.
/// </summary>
public class CapabilityTokenVerifier
{
    /// <summary>
    /// Time a used token or proof stays on record after it stops being accepted, so that a check which began
    /// before that moment still finds the record.
    /// </summary>
    private static readonly TimeSpan RecordMargin = TimeSpan.FromMinutes(1);

    private readonly INonceStore _nonceStore;
    private readonly ILogger<CapabilityTokenVerifier> _logger;
    private readonly IDpopProofValidator _dpopProofValidator;
    private readonly ISdJwtKeyBindingValidator _keyBindingValidator;
    private readonly IRevocationStore? _revocationStore;

    /// <summary>
    /// Initializes a new verifier.
    /// </summary>
    /// <param name="nonceStore">Replay-prevention nonce store.</param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="dpopProofValidator">Optional DPoP proof validator. Defaults to <see cref="DpopProofValidator"/>.</param>
    /// <param name="keyBindingValidator">Optional SD-JWT key-binding validator. Defaults to <see cref="SdJwtKeyBindingValidator"/>.</param>
    /// <param name="revocationStore">Optional store of revoked tokens, issuers, keys and tools.</param>
    public CapabilityTokenVerifier(
        INonceStore nonceStore,
        ILogger<CapabilityTokenVerifier>? logger = null,
        IDpopProofValidator? dpopProofValidator = null,
        ISdJwtKeyBindingValidator? keyBindingValidator = null,
        IRevocationStore? revocationStore = null)
    {
        _nonceStore = nonceStore ?? throw new ArgumentNullException(nameof(nonceStore));
        _logger = logger ?? NullLogger<CapabilityTokenVerifier>.Instance;
        _dpopProofValidator = dpopProofValidator ?? new DpopProofValidator();
        _keyBindingValidator = keyBindingValidator ?? new SdJwtKeyBindingValidator();
        _revocationStore = revocationStore;
    }

    /// <summary>
    /// Verifies a capability token.
    /// </summary>
    /// <param name="token">SD-JWT capability token.</param>
    /// <param name="options">Verification options.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The verification result.</returns>
    /// <remarks>
    /// A token bound to a holder key or to a request is rejected by this overload, because it has no way
    /// to check the binding. Use the overload that takes an <see cref="AgentTrustVerificationContext"/>.
    /// </remarks>
    public Task<CapabilityVerificationResult> VerifyAsync(
        string token,
        CapabilityVerificationOptions options,
        CancellationToken cancellationToken = default)
    {
        if (options == null)
        {
            return Task.FromResult(CapabilityVerificationResult.Failure(
                "Options are required.", "invalid_options", CapabilityFailureKind.Configuration));
        }

        return VerifyAsync(
            token,
            new AgentTrustVerificationContext
            {
                ExpectedAudience = options.ExpectedAudience,
                TrustedIssuers = options.TrustedIssuers,
                EnforceReplayPrevention = options.EnforceReplayPrevention,
                ClockSkewTolerance = options.ClockSkewTolerance,
                MaxTokenLifetime = options.MaxTokenLifetime,
                AllowedAlgorithms = options.AllowedAlgorithms is { Count: > 0 } algorithms
                    ? algorithms
                    : AgentTrustCrypto.DefaultAlgorithms
            },
            cancellationToken);
    }

    /// <summary>
    /// Verifies a capability token against the request it arrived with.
    /// </summary>
    /// <param name="token">SD-JWT or SD-JWT+KB capability token.</param>
    /// <param name="context">What the verifier expects and the request it received.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The verification result.</returns>
    public async Task<CapabilityVerificationResult> VerifyAsync(
        string token,
        AgentTrustVerificationContext context,
        CancellationToken cancellationToken = default)
    {
        using var activity = AgentTrustActivitySource.Source.StartActivity("AgentTrust.Verify");
        var stopwatch = Stopwatch.StartNew();

        CapabilityVerificationResult result;
        try
        {
            result = await VerifyCoreAsync(token, context, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Capability token verification could not be completed.");
            result = CapabilityVerificationResult.Failure(
                "Verification could not be completed.", "verification_error", CapabilityFailureKind.Unavailable);
        }

        result = result with
        {
            SecurityMode = context?.SecurityMode ?? AgentTrustSecurityMode.Pilot
        };
        AgentTrustMetrics.RecordVerify(result, stopwatch.Elapsed.TotalMilliseconds);
        activity?.SetTag("agent_trust.result", result.IsValid ? "valid" : result.ErrorCode);
        activity?.SetTag("agent_trust.token_id", result.TokenId);
        activity?.SetTag("agent_trust.issuer", result.Issuer);
        if (result.IsValid)
        {
            activity?.SetTag("agent_trust.tool", result.Capability?.Tool);
            activity?.SetTag("agent_trust.action", result.Capability?.Action);
        }
        else
        {
            _logger.LogWarning(
                "Capability token rejected. ErrorCode={ErrorCode} TokenId={TokenId}", result.ErrorCode, result.TokenId);
        }

        return result;
    }

    private async Task<CapabilityVerificationResult> VerifyCoreAsync(
        string token,
        AgentTrustVerificationContext context,
        CancellationToken cancellationToken)
    {
        var configurationFailure = CheckConfiguration(context);
        if (configurationFailure != null)
        {
            return configurationFailure;
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return CapabilityVerificationResult.Failure("Token is required.", "invalid_token");
        }

        var (verified, authenticationFailure) = await AuthenticateAsync(token, context, cancellationToken).ConfigureAwait(false);
        if (verified == null)
        {
            return authenticationFailure!;
        }

        var result = verified.Result;
        var failure = CheckTimes(result, verified.NotBefore, context)
            ?? CheckScope(result, context)
            ?? await CheckRevocationAsync(verified, cancellationToken).ConfigureAwait(false);
        if (failure != null)
        {
            return failure;
        }

        var request = new RequestReader(context);
        (failure, var isRequestBound) = await CheckRequestBindingAsync(verified, context, request, cancellationToken)
            .ConfigureAwait(false);
        if (failure != null)
        {
            return failure;
        }

        var proofs = new List<ProofValidationResult>();
        failure = await CheckProofOfPossessionAsync(verified, context, proofs, cancellationToken).ConfigureAwait(false);
        if (failure != null)
        {
            return failure;
        }

        result = result with
        {
            IsValid = true,
            ProofType = proofs.Count == 0 ? null : string.Join("+", proofs.Select(p => p.ProofType)),
            RequestBindingVerified = isRequestBound,
            ToolManifestVerified = GetExpectedManifestHash(result, context) != null &&
                !string.IsNullOrWhiteSpace(result.Capability!.ToolManifestHash)
        };

        if (context.Authorize != null)
        {
            var authorized = await context.Authorize(result, cancellationToken).ConfigureAwait(false);
            if (authorized is not { IsValid: true })
            {
                return Reject(
                    result,
                    authorized?.Error ?? "The operation is not authorized.",
                    authorized?.ErrorCode ?? "not_authorized",
                    authorized == null || authorized.FailureKind == CapabilityFailureKind.None
                        ? CapabilityFailureKind.InsufficientScope
                        : authorized.FailureKind);
            }

            result = result with
            {
                // The callback can narrow the limits. Nothing else it returns can widen the token.
                Capability = result.Capability! with
                {
                    Limits = CapabilityLimits.Intersect(result.Capability.Limits, authorized.Capability?.Limits)
                }
            };
        }

        if (context.IsDelegationParent)
        {
            return result;
        }

        return await CheckPayloadLimitAsync(result, context, request, cancellationToken).ConfigureAwait(false)
            ?? await ConsumeAsync(result, proofs, context, cancellationToken).ConfigureAwait(false)
            ?? result;
    }

    private static CapabilityVerificationResult? CheckConfiguration(AgentTrustVerificationContext context)
    {
        static CapabilityVerificationResult Invalid(string error)
            => CapabilityVerificationResult.Failure(error, "invalid_options", CapabilityFailureKind.Configuration);

        if (context == null)
        {
            return Invalid("Verification context is required.");
        }

        if (string.IsNullOrWhiteSpace(context.ExpectedAudience))
        {
            return Invalid("An expected audience is required.");
        }

        if (context.ClockSkewTolerance < TimeSpan.Zero || context.MaxTokenLifetime <= TimeSpan.Zero)
        {
            return Invalid("The clock skew must not be negative and the maximum lifetime must be positive.");
        }

        return null;
    }

    /// <summary>
    /// Parses the token, checks its type, algorithm, signature and disclosures, and reads its claims.
    /// </summary>
    private async Task<(VerifiedToken? Token, CapabilityVerificationResult? Failure)> AuthenticateAsync(
        string token,
        AgentTrustVerificationContext context,
        CancellationToken cancellationToken)
    {
        ParsedPresentation parsed;
        string? issuer;
        try
        {
            parsed = SdJwtParser.ParsePresentation(token);
            if (parsed.RawSdJwt.Count(c => c == '.') != 2)
            {
                // The JWT library also reads the five-part encrypted form, which has no readable payload.
                throw new FormatException("The issuer-signed JWT is not a compact JWS.");
            }

            issuer = parsed.UnverifiedSdJwt.Payload.Iss;
        }
        catch (Exception ex) when (IsTokenError(ex))
        {
            _logger.LogDebug(ex, "Capability token could not be parsed.");
            return (null, CapabilityVerificationResult.Failure("Token is malformed.", "verification_failed"));
        }

        var unverified = parsed.UnverifiedSdJwt;
        if (!IsAcceptedType(unverified.Header.Typ, context.AcceptedTokenTypes))
        {
            return (null, CapabilityVerificationResult.Failure("Token type is not accepted.", "invalid_token_type"));
        }

        var allowedAlgorithms = context.AllowedAlgorithms is { Count: > 0 } configured
            ? configured
            : AgentTrustCrypto.DefaultAlgorithms;
        var algorithm = unverified.Header.Alg;
        if (string.IsNullOrEmpty(algorithm) ||
            !allowedAlgorithms.Contains(algorithm, StringComparer.Ordinal) ||
            (context.SecurityMode >= AgentTrustSecurityMode.Enterprise && AgentTrustCrypto.IsSymmetric(algorithm)))
        {
            return (null, CapabilityVerificationResult.Failure("Signing algorithm is not allowed.", "algorithm_not_allowed"));
        }

        IReadOnlyList<SecurityKey> keys;
        try
        {
            keys = await ResolveKeysAsync(issuer, unverified.Header.Kid, context, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Issuer keys could not be resolved.");
            return (null, CapabilityVerificationResult.Failure(
                "Issuer keys could not be resolved.", "issuer_keys_unavailable", CapabilityFailureKind.Unavailable));
        }

        if (keys.Count == 0)
        {
            return (null, CapabilityVerificationResult.Failure("Issuer is not trusted.", "untrusted_issuer"));
        }

        try
        {
            var verification = await new SdVerifier(_ => Task.FromResult(keys[0])).VerifyAsync(
                token,
                new TokenValidationParameters
                {
                    ValidateIssuer = false,
                    ValidateAudience = false,
                    ValidateLifetime = false,
                    RequireExpirationTime = false,
                    RequireSignedTokens = true,
                    ValidateIssuerSigningKey = false,
                    IssuerSigningKeyResolver = (_, _, _, _) => keys,
                    ValidAlgorithms = allowedAlgorithms
                }).ConfigureAwait(false);

            return ReadClaims(token, parsed, verification.ClaimsPrincipal);
        }
        catch (Exception ex) when (IsTokenError(ex))
        {
            _logger.LogDebug(ex, "Capability token validation failed.");
            return (null, CapabilityVerificationResult.Failure("Token validation failed.", "verification_failed"));
        }
    }

    private static async Task<IReadOnlyList<SecurityKey>> ResolveKeysAsync(
        string? issuer,
        string? keyId,
        AgentTrustVerificationContext context,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(issuer))
        {
            return Array.Empty<SecurityKey>();
        }

        if (context.TrustedIssuers != null && context.TrustedIssuers.TryGetValue(issuer, out var trusted))
        {
            return new[] { trusted };
        }

        if (context.KeyResolver == null)
        {
            return Array.Empty<SecurityKey>();
        }

        if (!string.IsNullOrEmpty(keyId))
        {
            var key = await context.KeyResolver.ResolveKeyAsync(issuer, keyId, cancellationToken).ConfigureAwait(false);
            if (key != null)
            {
                return new[] { key };
            }
        }

        return await context.KeyResolver.ResolveKeysAsync(issuer, cancellationToken).ConfigureAwait(false);
    }

    private static (VerifiedToken? Token, CapabilityVerificationResult? Failure) ReadClaims(
        string token,
        ParsedPresentation parsed,
        ClaimsPrincipal claims)
    {
        static (VerifiedToken?, CapabilityVerificationResult?) Invalid(string error, string code = "invalid_claims")
            => (null, CapabilityVerificationResult.Failure(error, code));

        var payload = parsed.UnverifiedSdJwt.Payload;
        if (HasUndisclosedClaimOutsideContext(payload))
        {
            // A digest here could hide a limit on the token's authority from this verifier.
            return Invalid("Token withholds a claim that must be disclosed.", "undisclosed_claim");
        }

        var issuer = GetString(claims, JwtRegisteredClaimNames.Iss);
        var tokenId = GetString(claims, JwtRegisteredClaimNames.Jti);
        var capability = GetObject<CapabilityClaim>(claims, CapabilityClaimNames.Capability);
        var capabilityContext = GetObject<CapabilityContext>(claims, CapabilityClaimNames.Context);
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(tokenId) ||
            capability == null || capabilityContext == null ||
            string.IsNullOrWhiteSpace(capability.Tool) || string.IsNullOrWhiteSpace(capability.Action))
        {
            return Invalid("Required claims are missing.");
        }

        if (!TryGetTime(claims, JwtRegisteredClaimNames.Iat, out var issuedAt) || issuedAt == null ||
            !TryGetTime(claims, JwtRegisteredClaimNames.Exp, out var expiresAt) || expiresAt == null ||
            !TryGetTime(claims, JwtRegisteredClaimNames.Nbf, out var notBefore) ||
            expiresAt <= issuedAt)
        {
            return Invalid("Token time claims are missing or invalid.");
        }

        if (capability.Limits?.HasValidValues == false)
        {
            return Invalid("Token limits are invalid.");
        }

        var delegation = GetObject<DelegationBinding>(claims, CapabilityClaimNames.Delegation);
        var requestBinding = GetObject<RequestBinding>(claims, CapabilityClaimNames.RequestBinding);
        if ((delegation == null && claims.HasClaim(c => c.Type == CapabilityClaimNames.Delegation)) ||
            (requestBinding == null && claims.HasClaim(c => c.Type == CapabilityClaimNames.RequestBinding)) ||
            delegation?.IsConsistent == false)
        {
            return Invalid("Token binding claims are invalid.");
        }

        var confirmation = CnfClaim.Read(payload);
        var result = CapabilityVerificationResult.Success(capability, capabilityContext, tokenId, issuer) with
        {
            IsValid = false,
            Audiences = GetAudiences(claims),
            IssuedAt = issuedAt,
            ExpiresAt = expiresAt,
            TokenHash = DelegationBinding.ComputeTokenHash(token),
            Delegation = delegation,
            IsSenderConstrained = confirmation != null
        };

        return (new VerifiedToken(token, parsed, result, notBefore, requestBinding, confirmation), null);
    }

    private static CapabilityVerificationResult? CheckTimes(
        CapabilityVerificationResult result,
        DateTimeOffset? notBefore,
        AgentTrustVerificationContext context)
    {
        var now = DateTimeOffset.UtcNow;
        var skew = context.ClockSkewTolerance;
        if (result.IssuedAt - now > skew || notBefore - now > skew)
        {
            return Reject(result, "Token is not valid yet.", "token_not_yet_valid");
        }

        if (now - result.ExpiresAt >= skew)
        {
            return Reject(result, "Token is expired.", "token_expired");
        }

        if (result.ExpiresAt - result.IssuedAt > context.MaxTokenLifetime)
        {
            return Reject(result, "Token lifetime exceeds the accepted maximum.", "excessive_lifetime");
        }

        return null;
    }

    private static CapabilityVerificationResult? CheckScope(
        CapabilityVerificationResult result,
        AgentTrustVerificationContext context)
    {
        if (!result.Audiences.Contains(context.ExpectedAudience, StringComparer.Ordinal))
        {
            return Reject(result, "Audience claim mismatch.", "invalid_audience");
        }

        if (result.Delegation?.HasParent == true && context.DelegationParents == null)
        {
            return Reject(
                result, "A delegated token must be verified together with its parents.", "delegation_chain_required");
        }

        var capability = result.Capability!;
        if (!string.IsNullOrWhiteSpace(context.ExpectedToolId) &&
            !string.Equals(capability.Tool, context.ExpectedToolId, StringComparison.Ordinal))
        {
            return Reject(
                result, "Token is for a different tool.", "tool_mismatch", CapabilityFailureKind.InsufficientScope);
        }

        if (!string.IsNullOrWhiteSpace(context.ExpectedAction) &&
            !string.Equals(capability.Action, context.ExpectedAction, StringComparison.Ordinal))
        {
            return Reject(
                result, "Token is for a different action.", "action_mismatch", CapabilityFailureKind.InsufficientScope);
        }

        if (!string.IsNullOrWhiteSpace(context.ExpectedResource) &&
            !ResourceScope.Covers(capability.Resource, context.ExpectedResource))
        {
            return Reject(
                result, "Token is for a different resource.", "resource_mismatch", CapabilityFailureKind.InsufficientScope);
        }

        if (!string.IsNullOrWhiteSpace(context.ExpectedTenantId) &&
            !string.Equals(result.Context!.TenantId, context.ExpectedTenantId, StringComparison.Ordinal))
        {
            return Reject(
                result, "Token is for a different tenant.", "tenant_mismatch", CapabilityFailureKind.InsufficientScope);
        }

        return CheckToolManifest(result, context);
    }

    private static CapabilityVerificationResult? CheckToolManifest(
        CapabilityVerificationResult result,
        AgentTrustVerificationContext context)
    {
        var required = !context.IsDelegationParent &&
            (context.RequireToolManifestBinding || context.SecurityMode >= AgentTrustSecurityMode.Regulated);
        var expected = GetExpectedManifestHash(result, context);
        if (expected == null)
        {
            return required
                ? Reject(result, "No expected manifest hash is configured for the tool.", "manifest_hash_not_configured",
                    CapabilityFailureKind.Configuration)
                : null;
        }

        if (string.IsNullOrWhiteSpace(result.Capability!.ToolManifestHash))
        {
            return required
                ? Reject(result, "Token has no tool manifest hash.", "missing_manifest_hash")
                : null;
        }

        return AgentTrustCrypto.FixedTimeEquals(result.Capability.ToolManifestHash, expected)
            ? null
            : Reject(result, "Tool manifest hash does not match the expected hash.", "manifest_hash_mismatch");
    }

    private static string? GetExpectedManifestHash(CapabilityVerificationResult result, AgentTrustVerificationContext context)
    {
        if (!string.IsNullOrWhiteSpace(context.ExpectedToolSchemaHash))
        {
            return context.ExpectedToolSchemaHash;
        }

        return context.ToolManifestHashes != null &&
            context.ToolManifestHashes.TryGetValue(result.Capability!.Tool, out var hash) &&
            !string.IsNullOrWhiteSpace(hash)
                ? hash
                : null;
    }

    private async Task<CapabilityVerificationResult?> CheckRevocationAsync(
        VerifiedToken verified,
        CancellationToken cancellationToken)
    {
        if (_revocationStore == null)
        {
            return null;
        }

        var result = verified.Result;
        bool revoked;
        try
        {
            var check = new RevocationCheck
            {
                TokenId = result.TokenId,
                Issuer = result.Issuer,
                KeyId = verified.Parsed.UnverifiedSdJwt.Header.Kid,
                AgentId = result.Issuer,
                ToolId = result.Capability!.Tool,
                TenantId = result.Context!.TenantId,
                WorkflowId = result.Context.WorkflowId,
                ManifestHash = result.Capability.ToolManifestHash
            };
            revoked = await _revocationStore.IsRevokedAsync(check, cancellationToken).ConfigureAwait(false);

            // A tool may be revoked under its registry identifier as well as under its name.
            var toolId = result.Capability.ToolId;
            if (!revoked && !string.IsNullOrEmpty(toolId) && !string.Equals(toolId, check.ToolId, StringComparison.Ordinal))
            {
                revoked = await _revocationStore.IsRevokedAsync(check with
                {
                    ToolId = toolId
                }, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "The revocation store did not answer.");
            return Reject(result, "Revocation status could not be checked.", "revocation_store_unavailable",
                CapabilityFailureKind.Unavailable);
        }

        return revoked ? Reject(result, "Token is revoked.", "token_revoked") : null;
    }

    /// <summary>
    /// Compares the token with the request. The second value tells whether the binding covers the content of
    /// the request, not only its address.
    /// </summary>
    private static async Task<(CapabilityVerificationResult? Failure, bool IsComplete)> CheckRequestBindingAsync(
        VerifiedToken verified,
        AgentTrustVerificationContext context,
        RequestReader request,
        CancellationToken cancellationToken)
    {
        var result = verified.Result;
        if (context.IsDelegationParent)
        {
            // A request-bound token authorizes one request by its holder. It cannot be passed on.
            return (verified.RequestBinding == null
                ? null
                : Reject(result, "A token bound to a request cannot be delegated.", "delegation_not_allowed"), false);
        }

        var required = IsRequestBindingRequired(context);
        var binding = verified.RequestBinding;
        if (binding == null)
        {
            return (required
                ? Reject(result, "Token is not bound to a request.", "missing_request_binding")
                : null, false);
        }

        var isMcp = string.Equals(binding.Method, RequestBinding.McpToolCallMethod, StringComparison.Ordinal);
        var usesMcp = isMcp || !string.IsNullOrEmpty(binding.McpToolId) ||
            !string.IsNullOrEmpty(binding.McpArgumentsHash) || !string.IsNullOrEmpty(binding.McpToolSchemaHash);
        var usesHttp = !isMcp || !string.IsNullOrEmpty(binding.BodyHash) ||
            !string.IsNullOrEmpty(binding.ContentType) || !string.IsNullOrEmpty(binding.IdempotencyKey);
        if ((usesMcp && context.McpCall == null) || (usesHttp && context.ActualRequest == null))
        {
            return (Reject(result, "The request the token is bound to was not supplied.", "missing_actual_request"), false);
        }

        if (usesMcp)
        {
            var call = context.McpCall!;
            if ((isMcp && !MatchesIfSet(binding.Uri, context.ExpectedAudience)) ||
                (isMcp && string.IsNullOrEmpty(binding.McpToolId)) ||
                !MatchesIfSet(binding.McpToolId, call.ToolName) ||
                !MatchesIfSet(binding.McpArgumentsHash, call.ArgumentsHash) ||
                !MatchesIfSet(binding.McpToolSchemaHash, call.SchemaHash))
            {
                return (Reject(result, "The tool call does not match the token.", "request_binding_mismatch"), false);
            }
        }

        if (usesHttp)
        {
            var actual = context.ActualRequest!;
            if ((!isMcp && !string.Equals(binding.Method, actual.Method, StringComparison.Ordinal)) ||
                (!isMcp && !HttpTargetUri.MatchesIncludingQuery(binding.Uri, actual.Uri)) ||
                !MatchesIfSet(MediaType(binding.ContentType), MediaType(actual.ContentType)) ||
                !MatchesIfSet(binding.IdempotencyKey, actual.IdempotencyKey))
            {
                return (Reject(result, "The request does not match the token.", "request_binding_mismatch"), false);
            }

            if (!string.IsNullOrEmpty(binding.BodyHash))
            {
                var body = await request.ReadBodyAsync(cancellationToken).ConfigureAwait(false);
                if (body == null)
                {
                    return (MissingBody(result), false);
                }

                if (!AgentTrustCrypto.FixedTimeEquals(RequestBinding.ComputeHash(body), binding.BodyHash))
                {
                    return (Reject(result, "The request body does not match the token.", "request_binding_mismatch"), false);
                }
            }
        }

        if (binding.BindsContent)
        {
            return (null, true);
        }

        if (context.McpCall != null)
        {
            return (required
                ? Reject(result, "Token does not bind the tool arguments.", "incomplete_request_binding")
                : null, false);
        }

        if (!required)
        {
            // Nothing asks for a complete binding, so a large body is not read only to find out.
            return (null, context.ActualRequest?.Body is { Length: 0 });
        }

        return await request.ReadBodyAsync(cancellationToken).ConfigureAwait(false) switch
        {
            null => (MissingBody(result), false),
            { Length: 0 } => (null, true),
            _ => (Reject(result, "Token does not bind the request body.", "incomplete_request_binding"), false)
        };
    }

    private static CapabilityVerificationResult MissingBody(CapabilityVerificationResult result)
        => Reject(result, "The request body was not supplied. Supply an empty one for a request without a body.",
            "missing_request_body");

    private static bool IsRequestBindingRequired(AgentTrustVerificationContext context)
    {
        if (context.RequireRequestBinding || context.SecurityMode >= AgentTrustSecurityMode.Regulated)
        {
            return true;
        }

        return context.SecurityMode == AgentTrustSecurityMode.Enterprise &&
            (context.McpCall != null || context.ActualRequest?.Method is not ("GET" or "HEAD" or "OPTIONS"));
    }

    private async Task<CapabilityVerificationResult?> CheckProofOfPossessionAsync(
        VerifiedToken verified,
        AgentTrustVerificationContext context,
        List<ProofValidationResult> proofs,
        CancellationToken cancellationToken)
    {
        var result = verified.Result;
        if (context.IsDelegationParent)
        {
            return null;
        }

        var cnf = verified.Confirmation;
        if (cnf == null && (context.RequireProofOfPossession || context.SecurityMode >= AgentTrustSecurityMode.Enterprise))
        {
            return Reject(result, "Token is not bound to a holder key.", "missing_cnf");
        }

        if (cnf is null or { IsUsable: true, JwkThumbprint: null } &&
            !string.IsNullOrEmpty(context.ProofMaterial?.DpopProof))
        {
            // RFC 9449, Section 7.1: a proof says nothing about a token that is not bound to its key.
            return Reject(result, "A DPoP proof was sent for a token that is not bound to a key.", "token_not_dpop_bound");
        }

        if (cnf == null)
        {
            return null;
        }

        if (!cnf.IsUsable)
        {
            return Reject(result, "Token cnf claim has no supported sender constraint.", "invalid_cnf");
        }

        if (cnf.JwkThumbprint != null)
        {
            var (proof, failure) = await ValidateHolderKeyAsync(verified, cnf.JwkThumbprint, context, cancellationToken)
                .ConfigureAwait(false);
            if (failure != null)
            {
                return failure;
            }

            proofs.Add(proof!);
        }

        if (cnf.CertificateThumbprint != null)
        {
            var presented = context.ProofMaterial?.MtlsCertificateThumbprint;
            if (string.IsNullOrEmpty(presented))
            {
                return Reject(result, "A client certificate is required.", "missing_client_certificate", CapabilityFailureKind.InvalidProof);
            }

            if (!AgentTrustCrypto.FixedTimeEquals(presented, cnf.CertificateThumbprint))
            {
                return Reject(result, "The client certificate does not match the token.", "mtls_thumbprint_mismatch",
                    CapabilityFailureKind.InvalidProof);
            }

            proofs.Add(ProofValidationResult.Success("mtls", null));
        }

        return null;
    }

    private async Task<(ProofValidationResult? Proof, CapabilityVerificationResult? Failure)> ValidateHolderKeyAsync(
        VerifiedToken verified,
        string thumbprint,
        AgentTrustVerificationContext context,
        CancellationToken cancellationToken)
    {
        var material = context.ProofMaterial;
        ProofValidationResult? proof;
        if (!string.IsNullOrEmpty(material?.DpopProof))
        {
            if (context.ActualRequest == null)
            {
                return (null, Reject(verified.Result, "The request a DPoP proof is for was not supplied.",
                    "missing_actual_request", CapabilityFailureKind.InvalidProof));
            }

            proof = await _dpopProofValidator.ValidateAsync(
                material.DpopProof,
                thumbprint,
                context.ActualRequest.Method,
                context.ActualRequest.Uri,
                DpopProofValidator.ComputeAccessTokenHash(
                    string.IsNullOrEmpty(material.OAuthAccessToken) ? verified.Token : material.OAuthAccessToken),
                material.ExpectedNonce,
                cancellationToken).ConfigureAwait(false);
        }
        else if (!string.IsNullOrEmpty(material?.SdJwtKeyBinding) || verified.Parsed.IsKeyBindingPresentation)
        {
            // The proof must cover the same disclosures as the token whose claims are used.
            var compact = verified.Parsed.CompactSdJwt;
            if (!string.IsNullOrEmpty(material?.SdJwtKeyBinding) &&
                (!material.SdJwtKeyBinding.StartsWith(compact, StringComparison.Ordinal) ||
                    material.SdJwtKeyBinding.IndexOf('~', compact.Length) >= 0))
            {
                return (null, Reject(verified.Result, "The Key Binding JWT was presented with a different SD-JWT.",
                    "kb_token_mismatch", CapabilityFailureKind.InvalidProof));
            }

            proof = await _keyBindingValidator.ValidateAsync(
                string.IsNullOrEmpty(material?.SdJwtKeyBinding) ? verified.Token : material.SdJwtKeyBinding,
                verified.Parsed.RawSdJwt,
                context.ExpectedAudience,
                material?.ExpectedNonce,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return (null, Reject(verified.Result, "Proof of the holder key is required.", "missing_proof",
                CapabilityFailureKind.InvalidProof));
        }

        if (proof is not { IsValid: true })
        {
            return (null, Reject(
                verified.Result,
                proof?.Error ?? "Proof of possession validation failed.",
                proof?.ErrorCode ?? "proof_invalid",
                CapabilityFailureKind.InvalidProof));
        }

        // A custom validator may not report the key it used, but it must not report a different one.
        if (proof.JwkThumbprint != null && !AgentTrustCrypto.FixedTimeEquals(proof.JwkThumbprint, thumbprint))
        {
            return (null, Reject(verified.Result, "The proof was made with a different key.", "proof_key_mismatch",
                CapabilityFailureKind.InvalidProof));
        }

        return (proof, null);
    }

    private static async Task<CapabilityVerificationResult?> CheckPayloadLimitAsync(
        CapabilityVerificationResult result,
        AgentTrustVerificationContext context,
        RequestReader request,
        CancellationToken cancellationToken)
    {
        if (result.Capability!.Limits?.MaxPayloadBytes is not { } maximum)
        {
            return null;
        }

        int? size;
        if (context.McpCall != null)
        {
            size = context.McpCall.PayloadBytes;
        }
        else if (context.ActualRequest != null)
        {
            size = (await request.ReadBodyAsync(cancellationToken).ConfigureAwait(false))?.Length;
        }
        else
        {
            // Without a request this verifier only authenticates the token, and the caller applies its limits.
            return null;
        }

        if (size == null)
        {
            return Reject(result, "The payload size the token limits was not supplied.", "payload_size_unknown",
                CapabilityFailureKind.InsufficientScope);
        }

        return size > maximum
            ? Reject(result, "The request is larger than the token allows.", "payload_too_large",
                CapabilityFailureKind.InsufficientScope)
            : null;
    }

    /// <summary>
    /// Records the proofs and the token as used. This is the last step, so a rejected request does not
    /// use up a valid token.
    /// </summary>
    private async Task<CapabilityVerificationResult?> ConsumeAsync(
        CapabilityVerificationResult result,
        List<ProofValidationResult> proofs,
        AgentTrustVerificationContext context,
        CancellationToken cancellationToken)
    {
        var tokenKey = "cap:" + HashParts(result.Issuer!, result.TokenId!);
        var tokenExpiry = result.ExpiresAt!.Value + context.ClockSkewTolerance;

        // Reading the body, the policy and the key lookup take time that the caller can influence.
        var now = DateTimeOffset.UtcNow;
        if (now >= tokenExpiry)
        {
            return Reject(result, "Token is expired.", "token_expired");
        }

        if (proofs.Any(p => p.ProofExpiresAt <= now))
        {
            return Reject(result, "The proof is expired.", "proof_expired", CapabilityFailureKind.InvalidProof);
        }

        var tokenRecordExpiry = tokenExpiry + RecordMargin;
        try
        {
            foreach (var proof in proofs)
            {
                if (proof.ProofId != null && !await _nonceStore.TryMarkAsUsedAsync(
                    "proof:" + HashParts(proof.ProofType ?? string.Empty, proof.JwkThumbprint ?? tokenKey, proof.ProofId),
                    (proof.ProofExpiresAt ?? tokenExpiry) + RecordMargin,
                    cancellationToken).ConfigureAwait(false))
                {
                    return Reject(result, "The proof was already used.", "proof_replayed", CapabilityFailureKind.InvalidProof);
                }
            }

            if (context.EnforceReplayPrevention || context.SecurityMode >= AgentTrustSecurityMode.Enterprise)
            {
                if (!await _nonceStore.TryMarkAsUsedAsync(tokenKey, tokenRecordExpiry, cancellationToken).ConfigureAwait(false))
                {
                    return Reject(result, "Replay detected.", "replay_detected");
                }
            }
            else if (await CountInvocationAsync(result, tokenKey, tokenRecordExpiry, cancellationToken)
                .ConfigureAwait(false) is { } failure)
            {
                return failure;
            }

            // An invocation limit on a parent covers everything done under the authority it passed on. It is
            // counted last, so repeating a used token does not use up the parent's limit.
            foreach (var parent in context.DelegationParents ?? Array.Empty<CapabilityVerificationResult>())
            {
                var parentFailure = await CountInvocationAsync(
                    parent,
                    "parent:" + HashParts(parent.Issuer!, parent.TokenId!),
                    parent.ExpiresAt!.Value + context.ClockSkewTolerance + RecordMargin,
                    cancellationToken).ConfigureAwait(false);
                if (parentFailure != null)
                {
                    return Reject(result, parentFailure.Error!, parentFailure.ErrorCode!, parentFailure.FailureKind);
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "The replay store did not answer.");
            return Reject(result, "Token use could not be recorded.", "replay_store_unavailable",
                CapabilityFailureKind.Unavailable);
        }
    }

    private async Task<CapabilityVerificationResult?> CountInvocationAsync(
        CapabilityVerificationResult result,
        string tokenKey,
        DateTimeOffset tokenExpiry,
        CancellationToken cancellationToken)
    {
        if (result.Capability!.Limits?.MaxInvocations is not { } maximum)
        {
            return null;
        }

        if (maximum > CapabilityLimits.MaxCountedInvocations)
        {
            return Reject(result, "The invocation limit is too high to be counted.", "limit_not_enforceable",
                CapabilityFailureKind.InsufficientScope);
        }

        // Each use claims one numbered record, which needs no counter operation from the store.
        // The records are claimed in order, so the first free one is found without trying them all.
        var first = 0;
        var last = maximum;
        while (first < last)
        {
            var middle = (first + last) / 2;
            if (await _nonceStore.IsUsedAsync($"{tokenKey}:{middle}", cancellationToken).ConfigureAwait(false))
            {
                first = middle + 1;
            }
            else
            {
                last = middle;
            }
        }

        for (var use = first; use < maximum; use++)
        {
            if (await _nonceStore.TryMarkAsUsedAsync($"{tokenKey}:{use}", tokenExpiry, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }
        }

        return Reject(result, "The token was used the maximum number of times.", "invocation_limit_exceeded",
            CapabilityFailureKind.InsufficientScope);
    }

    /// <summary>
    /// Builds a failure that keeps the claims of an authenticated token, so that the denial can be audited.
    /// </summary>
    private static CapabilityVerificationResult Reject(
        CapabilityVerificationResult result,
        string error,
        string errorCode,
        CapabilityFailureKind kind = CapabilityFailureKind.InvalidToken)
        => result with
        {
            IsValid = false,
            Error = error,
            ErrorCode = errorCode,
            FailureKind = kind
        };

    private static bool IsTokenError(Exception ex)
        => ex is SecurityTokenException or JsonException or ArgumentException or FormatException
            or CryptographicException or NotSupportedException or InvalidOperationException;

    private static bool IsAcceptedType(string? type, IReadOnlyCollection<string>? accepted)
    {
        const string applicationPrefix = "application/";
        if (string.IsNullOrWhiteSpace(type))
        {
            return false;
        }

        // RFC 7515, Section 4.1.9: the "application/" prefix may be left out, and media types ignore case.
        var name = type.StartsWith(applicationPrefix, StringComparison.OrdinalIgnoreCase)
            ? type[applicationPrefix.Length..]
            : type;
        return accepted is { Count: > 0 }
            ? accepted.Contains(name, StringComparer.OrdinalIgnoreCase)
            : string.Equals(name, AgentTrustTokenTypes.CapabilitySdJwt, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasUndisclosedClaimOutsideContext(JwtPayload payload)
    {
        using var document = JsonDocument.Parse(payload.SerializeToJson());
        return document.RootElement.EnumerateObject()
            .Any(member => member.Name == SdJwtConstants.SdClaim ||
                (member.Name != CapabilityClaimNames.Context && ContainsDigest(member.Value)));
    }

    private static bool ContainsDigest(JsonElement value)
        => value.ValueKind switch
        {
            JsonValueKind.Object => value.EnumerateObject()
                .Any(m => m.Name is SdJwtConstants.SdClaim or "..." || ContainsDigest(m.Value)),
            JsonValueKind.Array => value.EnumerateArray().Any(ContainsDigest),
            _ => false
        };

    private static string? GetString(ClaimsPrincipal claims, string name)
        => claims.FindFirst(name) is { } claim && claim.ValueType != JsonClaimValueTypes.Json ? claim.Value : null;

    private static T? GetObject<T>(ClaimsPrincipal claims, string name)
        where T : class
        => claims.FindFirst(name) is { } claim && claim.ValueType == JsonClaimValueTypes.Json
            ? AgentTrustJson.FromClaim<T>(claim.Value)
            : null;

    private static IReadOnlyList<string> GetAudiences(ClaimsPrincipal claims)
    {
        var claim = claims.FindFirst(JwtRegisteredClaimNames.Aud);
        if (claim == null)
        {
            return Array.Empty<string>();
        }

        return claim.ValueType == JsonClaimValueTypes.Json
            ? AgentTrustJson.FromClaim<string[]>(claim.Value) ?? Array.Empty<string>()
            : new[] { claim.Value };
    }

    /// <summary>
    /// Reads a NumericDate. Returns false when the claim is present but not a usable time.
    /// </summary>
    private static bool TryGetTime(ClaimsPrincipal claims, string name, out DateTimeOffset? value)
    {
        value = null;
        var claim = claims.FindFirst(name);
        if (claim == null)
        {
            return true;
        }

        if (!long.TryParse(claim.Value, out var seconds) || seconds < 0 ||
            seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            return false;
        }

        value = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return true;
    }

    private static bool MatchesIfSet(string? bound, string? actual)
        => string.IsNullOrEmpty(bound) || AgentTrustCrypto.FixedTimeEquals(bound, actual);

    private static string? MediaType(string? contentType)
        => contentType?.Split(';')[0].Trim().ToLowerInvariant();

    private static string HashParts(params string[] parts)
        => AgentTrustCrypto.Sha256Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parts)));

    private sealed record VerifiedToken(
        string Token,
        ParsedPresentation Parsed,
        CapabilityVerificationResult Result,
        DateTimeOffset? NotBefore,
        RequestBinding? RequestBinding,
        CnfClaim? Confirmation);

    /// <summary>
    /// Reads the request body at most once, and only when a check needs it. Null means the caller supplied none.
    /// </summary>
    private sealed class RequestReader(AgentTrustVerificationContext context)
    {
        private byte[]? _body;

        internal async Task<byte[]?> ReadBodyAsync(CancellationToken cancellationToken)
        {
            var request = context.ActualRequest!;
            _body ??= request.Body
                ?? (request.ReadBodyAsync == null
                    ? null
                    : await request.ReadBodyAsync(cancellationToken).ConfigureAwait(false));
            return _body;
        }
    }
}
