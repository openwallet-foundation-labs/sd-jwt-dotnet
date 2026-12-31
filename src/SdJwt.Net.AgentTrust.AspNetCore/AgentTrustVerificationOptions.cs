using Microsoft.AspNetCore.Http;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

namespace SdJwt.Net.AgentTrust.AspNetCore;

/// <summary>
/// Verification middleware options.
/// </summary>
public record AgentTrustVerificationOptions : CapabilityVerificationSettings
{
    /// <summary>
    /// Header that carries the token.
    /// </summary>
    public string TokenHeaderName { get; set; } = "Authorization";

    /// <summary>
    /// Authentication scheme for tokens without a DPoP proof. The <c>DPoP</c> scheme is always accepted
    /// too. Set it to an empty string when the header holds only the token.
    /// </summary>
    public string TokenHeaderPrefix { get; set; } = "Bearer";

    /// <summary>
    /// Header that carries the DPoP proof.
    /// </summary>
    public string DpopHeaderName { get; set; } = "DPoP";

    /// <summary>
    /// Header that carries the idempotency key compared with <see cref="RequestBinding.IdempotencyKey"/>.
    /// </summary>
    public string IdempotencyKeyHeaderName { get; set; } = "Idempotency-Key";

    /// <summary>
    /// Scheme and host clients use, such as <c>https://api.example.com</c>. Set it when a proxy changes
    /// either one. When null, the values come from the request, so restrict the accepted hosts.
    /// </summary>
    public string? PublicOrigin
    {
        get; set;
    }

    /// <summary>
    /// Largest body, in bytes, the middleware reads to check a body hash or payload limit. Larger bodies get status 413.
    /// </summary>
    public int MaxVerifiedBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Adds data from the request to the policy request, such as the signed-in user.
    /// </summary>
    public Action<HttpContext, PolicyRequest>? ConfigurePolicyRequest
    {
        get; set;
    }

    /// <summary>
    /// Excluded path patterns.
    /// </summary>
    public IReadOnlyList<string> ExcludedPaths { get; set; } = ["/health", "/ready", "/.well-known/*"];
}
