namespace SdJwt.Net.AgentTrust.Policy.Opa;

/// <summary>
/// Configuration options for the OPA policy engine.
/// </summary>
public class OpaOptions
{
    /// <summary>
    /// Base URL of the OPA server (e.g., <c>http://localhost:8181</c>). HTTPS is required except on loopback.
    /// </summary>
    public string BaseUrl { get; set; } = "http://localhost:8181";

    /// <summary>
    /// Permits plain HTTP to another host. Anyone who can change that traffic can permit any request, so set this
    /// only when the network itself authenticates and encrypts it, as a service mesh does.
    /// </summary>
    public bool AllowInsecureHttp
    {
        get; set;
    }

    /// <summary>
    /// Data API path of the decision. It may name a boolean rule or an object with an <c>allow</c> member.
    /// </summary>
    public string PolicyPath { get; set; } = "/v1/data/agenttrust/allow";

    /// <summary>
    /// Timeout for OPA HTTP requests. Defaults to 5 seconds.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);
}
