namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Token type constants for the Agent Trust capability profile.
/// </summary>
public static class AgentTrustTokenTypes
{
    /// <summary>
    /// SD-JWT capability token type for runtime agent trust tokens.
    /// </summary>
    public const string CapabilitySdJwt = "agent-cap+sd-jwt";

    /// <summary>
    /// Content type for agent capability payloads.
    /// </summary>
    public const string CapabilityContentType = "application/agent-capability+json";
}
