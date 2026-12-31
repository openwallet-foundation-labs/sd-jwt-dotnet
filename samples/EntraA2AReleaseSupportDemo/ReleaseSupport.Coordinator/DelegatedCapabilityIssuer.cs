using ReleaseSupport.Shared;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

namespace ReleaseSupport.Coordinator;

/// <summary>
/// Mints scoped capability tokens for the release investigation tool. The coordinator grants its own
/// authority here. It would use <c>A2ADelegationIssuer</c> to pass on authority it received from another agent.
/// Encodes repository, package, and version as a composite resource URI.
/// </summary>
public class DelegatedCapabilityIssuer
{
    private readonly CapabilityTokenIssuer _issuer;
    private readonly PolicyEnforcedMinter _minter;

    /// <summary>
    /// Initializes the capability issuer.
    /// </summary>
    public DelegatedCapabilityIssuer(CapabilityTokenIssuer issuer, PolicyEnforcedMinter minter)
    {
        _issuer = issuer ?? throw new ArgumentNullException(nameof(issuer));
        _minter = minter ?? throw new ArgumentNullException(nameof(minter));
    }

    /// <summary>
    /// Mints a delegation token scoped to a specific release investigation.
    /// Resource is encoded as <c>owner/repo|packageId|version</c>.
    /// </summary>
    public async Task<CapabilityTokenResult> MintAsync(
        string coordinatorId,
        string investigatorId,
        string repository,
        string packageId,
        string version,
        string action,
        CancellationToken ct = default)
    {
        var options = new CapabilityTokenOptions
        {
            Issuer = coordinatorId,
            Audience = investigatorId,
            Capability = new CapabilityClaim
            {
                Tool = Constants.Tools.ReleaseInvestigation,
                Action = action,
                Resource = $"{repository}|{packageId}|{version}",
                Purpose = "agent-delegation"
            },
            Context = new CapabilityContext
            {
                CorrelationId = Guid.NewGuid().ToString("N"),
                WorkflowId = "release-support",
                TenantId = Constants.Agents.DevTenantId
            },
            Lifetime = Constants.DefaultCapabilityLifetime
        };

        return await _minter.MintAsync(_issuer, options, cancellationToken: ct);
    }
}
