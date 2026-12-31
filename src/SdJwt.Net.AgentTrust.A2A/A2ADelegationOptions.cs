using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;

namespace SdJwt.Net.AgentTrust.A2A;

/// <summary>
/// Options for passing on part of the authority an agent received.
/// </summary>
public record A2ADelegationOptions
{
    /// <summary>
    /// The tokens that give this agent its authority, from the root token to the one issued to this agent. Their
    /// signatures are checked, but not proof of a holder key. When the last one is bound to a key, verify the
    /// request it arrived with before delegating.
    /// </summary>
    public IReadOnlyList<string> ParentTokens { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Keys of the agents that issued <see cref="ParentTokens"/>.
    /// </summary>
    public IReadOnlyDictionary<string, SecurityKey> TrustedIssuers
    {
        get; set;
    } = new Dictionary<string, SecurityKey>();

    /// <summary>
    /// Resolver for issuers that are not in <see cref="TrustedIssuers"/>.
    /// </summary>
    public IJwksKeyResolver? KeyResolver
    {
        get; set;
    }

    /// <summary>
    /// Signing algorithms accepted for <see cref="ParentTokens"/>. Null means the verifier's defaults.
    /// </summary>
    public IReadOnlyCollection<string>? AllowedAlgorithms
    {
        get; set;
    }

    /// <summary>
    /// Longest lifetime accepted for a parent token.
    /// </summary>
    public TimeSpan MaxParentLifetime { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// This agent. It must be an audience of the last parent token, and it issues the new token.
    /// </summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>
    /// Audience of the new token: the next agent, or the tool it is for.
    /// </summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>
    /// Capability being delegated. It must not exceed the parent's.
    /// </summary>
    public CapabilityClaim Capability { get; set; } = new();

    /// <summary>
    /// Context for correlation. A missing tenant is copied from the parent.
    /// </summary>
    public CapabilityContext Context { get; set; } = new();

    /// <summary>
    /// Requested token lifetime. The token never outlives its parent.
    /// </summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Deepest delegation permitted below this token's root. Null keeps the parent's value.
    /// </summary>
    public int? MaxDepth
    {
        get; set;
    }

    /// <summary>
    /// Audiences the next agent may delegate to. Null keeps the parent's list.
    /// </summary>
    public IReadOnlyList<string>? AllowedDownstreamAudiences
    {
        get; set;
    }

    /// <summary>
    /// Key of the caller that will present the new token. Required when the parent token is bound to a key.
    /// </summary>
    public SenderConstraint? SenderConstraint
    {
        get; set;
    }

    /// <summary>
    /// Request the new token is limited to.
    /// </summary>
    public RequestBinding? RequestBinding
    {
        get; set;
    }
}
