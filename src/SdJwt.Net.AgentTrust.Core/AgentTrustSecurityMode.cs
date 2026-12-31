namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Minimum controls the verifier applies. A mode is a floor: the individual
/// <see cref="AgentTrustVerificationContext"/> options can add controls but cannot remove one the mode requires.
/// </summary>
public enum AgentTrustSecurityMode
{
    /// <summary>
    /// No additional controls. Suitable for demos and local development only.
    /// </summary>
    Demo,

    /// <summary>
    /// No additional controls beyond the option defaults, which accept only asymmetric signatures and
    /// use each token once. Suitable for internal pilots.
    /// </summary>
    Pilot,

    /// <summary>
    /// Requires an asymmetric signature, proof of possession, single use, and request binding for MCP
    /// tool calls and for HTTP methods other than GET, HEAD and OPTIONS.
    /// </summary>
    Enterprise,

    /// <summary>
    /// Requires the <see cref="Enterprise"/> controls, plus request binding for every request and a
    /// tool manifest hash that matches the one the verifier expects.
    /// </summary>
    Regulated
}
