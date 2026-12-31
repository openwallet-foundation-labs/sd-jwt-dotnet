using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SdJwt.Net.AgentTrust.Core;

namespace SdJwt.Net.AgentTrust.AspNetCore;

/// <summary>
/// Requires tool/action capability for endpoint execution. Names are compared exactly.
/// </summary>
/// <remarks>
/// Works on controllers and on minimal API handlers. For a minimal API, <see cref="AgentTrustVerificationMiddleware"/>
/// makes the check, so routing must select the endpoint first. <c>WebApplication</c> does this unless the
/// application calls <c>UseRouting</c> itself, in which case that call belongs before <c>UseAgentTrustVerification</c>.
/// </remarks>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public class RequireCapabilityAttribute : Attribute, IAuthorizationFilter
{
    /// <summary>
    /// Initializes attribute.
    /// </summary>
    public RequireCapabilityAttribute(string tool, string action)
    {
        Tool = tool;
        Action = action;
    }

    /// <summary>
    /// Required tool.
    /// </summary>
    public string Tool
    {
        get; set;
    }

    /// <summary>
    /// Required action.
    /// </summary>
    public string Action
    {
        get; set;
    }

    /// <summary>
    /// Optional required resource. A token that is not limited to a resource, or whose resource covers this one, meets it.
    /// </summary>
    public string? Resource
    {
        get; set;
    }

    /// <inheritdoc/>
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var capability = context.HttpContext.GetVerifiedCapability();
        if (capability == null)
        {
            context.Result = new StatusCodeResult(StatusCodes.Status401Unauthorized);
        }
        else if (!IsMetBy(capability))
        {
            // A ForbidResult would need an authentication scheme, which this package does not register.
            context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
        }
    }

    internal bool IsMetBy(CapabilityClaim? capability)
        => capability != null &&
            string.Equals(capability.Tool, Tool, StringComparison.Ordinal) &&
            string.Equals(capability.Action, Action, StringComparison.Ordinal) &&
            (string.IsNullOrWhiteSpace(Resource) || ResourceScope.Covers(capability.Resource, Resource));
}
