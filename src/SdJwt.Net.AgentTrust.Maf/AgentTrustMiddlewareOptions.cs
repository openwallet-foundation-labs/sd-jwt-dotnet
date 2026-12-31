using SdJwt.Net.AgentTrust.Core;

namespace SdJwt.Net.AgentTrust.Maf;

/// <summary>
/// Middleware configuration options.
/// </summary>
public record AgentTrustMiddlewareOptions
{
    /// <summary>
    /// Issuer agent identifier. Required.
    /// </summary>
    public string AgentId { get; set; } = string.Empty;

    /// <summary>
    /// Default token lifetime.
    /// </summary>
    public TimeSpan DefaultTokenLifetime { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Tool to audience mapping. A tool that is not listed cannot be called.
    /// </summary>
    public IReadOnlyDictionary<string, string> ToolAudienceMapping
    {
        get; set;
    } = new Dictionary<string, string>();

    /// <summary>
    /// Mapping of tool names to the action each tool performs. A listed action is used instead of
    /// <see cref="FunctionCallContext.ActionName"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string> ToolActionMapping
    {
        get; set;
    } = new Dictionary<string, string>();

    /// <summary>
    /// Mapping of tool names to approved manifest hashes. A listed hash is put in the token.
    /// </summary>
    public IReadOnlyDictionary<string, string> ToolManifestHashes
    {
        get; set;
    } = new Dictionary<string, string>();

    /// <summary>
    /// Holder key each token is bound to. The host sends the matching proof with the call.
    /// </summary>
    public SenderConstraint? SenderConstraint
    {
        get; set;
    }

    /// <summary>
    /// Header name used for token propagation.
    /// </summary>
    public string TokenHeaderName { get; set; } = "Authorization";

    /// <summary>
    /// Authentication scheme written before the token. Use <c>DPoP</c> for tokens bound to a DPoP key.
    /// </summary>
    public string TokenHeaderPrefix { get; set; } = "Bearer";
}
