namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Machine-enforceable limits on a capability grant.
/// </summary>
public record CapabilityLimits
{
    /// <summary>
    /// Maximum number of returned rows. The verifier cannot see results, so the tool must apply this limit.
    /// </summary>
    public int? MaxResults
    {
        get; set;
    }

    /// <summary>
    /// Maximum number of times one token is accepted, up to 1000. A verifier that enforces single use accepts it once.
    /// </summary>
    public int? MaxInvocations
    {
        get; set;
    }

    /// <summary>
    /// Maximum request size in bytes: the HTTP body, or the canonical MCP arguments. Applied by the verifier.
    /// </summary>
    public int? MaxPayloadBytes
    {
        get; set;
    }

    internal const int MaxCountedInvocations = 1000;

    internal bool HasValidValues => !(MaxInvocations <= 0 || MaxResults < 0 || MaxPayloadBytes < 0);

    /// <summary>
    /// Combines two sets of limits, keeping the lower value of each.
    /// </summary>
    /// <param name="first">First limits, or null for none.</param>
    /// <param name="second">Second limits, or null for none.</param>
    /// <returns>The combined limits, or null when there are none.</returns>
    public static CapabilityLimits? Intersect(CapabilityLimits? first, CapabilityLimits? second)
    {
        if (first == null || second == null)
        {
            return first ?? second;
        }

        return new CapabilityLimits
        {
            MaxResults = Lower(first.MaxResults, second.MaxResults),
            MaxInvocations = Lower(first.MaxInvocations, second.MaxInvocations),
            MaxPayloadBytes = Lower(first.MaxPayloadBytes, second.MaxPayloadBytes)
        };
    }

    private static int? Lower(int? first, int? second)
        => first == null ? second : second == null ? first : Math.Min(first.Value, second.Value);
}
