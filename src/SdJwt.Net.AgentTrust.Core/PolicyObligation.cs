namespace SdJwt.Net.AgentTrust.Core;

/// <summary>
/// Obligation imposed by a policy decision. An adapter that cannot meet an obligation treats the
/// decision as a denial.
/// </summary>
public sealed record PolicyObligation
{
    /// <summary>
    /// Whether an audit receipt must be written before the operation runs.
    /// </summary>
    public bool RequireReceipt
    {
        get; init;
    }

    /// <summary>
    /// Whether human approval is still outstanding. The adapters have no approval workflow, so this denies
    /// the request. Obtain the approval, pass it in the policy request, and evaluate again.
    /// </summary>
    public bool RequireApproval
    {
        get; init;
    }

    /// <summary>
    /// Whether request binding MUST be present and validated.
    /// </summary>
    public bool RequireRequestBinding
    {
        get; init;
    }

    /// <summary>
    /// Whether proof-of-possession MUST be validated.
    /// </summary>
    public bool RequireProofOfPossession
    {
        get; init;
    }

    /// <summary>
    /// Whether the tool manifest hash MUST be present and validated.
    /// </summary>
    public bool RequireToolManifestBinding
    {
        get; init;
    }

    /// <summary>
    /// Claims that MUST be disclosed, such as <c>ctx.correlationId</c>.
    /// </summary>
    public IReadOnlyList<string> RequiredDisclosures { get; init; } = [];
}
