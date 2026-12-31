using Microsoft.AspNetCore.Http;
using SdJwt.Net.AgentTrust.Core;

namespace SdJwt.Net.AgentTrust.AspNetCore;

/// <summary>
/// HttpContext extensions for capability access.
/// </summary>
public static class HttpContextCapabilityExtensions
{
    /// <summary>
    /// Gets the result of the verification, or null when the request was not verified.
    /// </summary>
    public static CapabilityVerificationResult? GetCapabilityVerification(this HttpContext context)
        => context.Items.TryGetValue(AgentTrustContextKeys.VerificationResult, out var value)
            ? value as CapabilityVerificationResult
            : null;

    /// <summary>
    /// Gets the verified capability claim. Its limits are the lower of the token's and the policy's. The
    /// middleware applies the payload limit; the application applies <see cref="CapabilityLimits.MaxResults"/>.
    /// </summary>
    public static CapabilityClaim? GetVerifiedCapability(this HttpContext context)
        => context.GetCapabilityVerification()?.Capability;

    /// <summary>
    /// Gets capability context.
    /// </summary>
    public static CapabilityContext? GetCapabilityContext(this HttpContext context)
        => context.GetCapabilityVerification()?.Context;

    /// <summary>
    /// Gets token issuer id.
    /// </summary>
    public static string? GetAgentIssuer(this HttpContext context)
        => context.GetCapabilityVerification()?.Issuer;
}
