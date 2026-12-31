using SdJwt.Net.AgentTrust.Core;

namespace SdJwt.Net.AgentTrust.Policy;

/// <summary>
/// Builds policy requests from token claims, so every adapter gives the engine the same data.
/// </summary>
internal static class PolicyRequestFactory
{
    internal static PolicyRequest Create(
        string agentId,
        CapabilityClaim capability,
        CapabilityContext context,
        DelegationBinding? delegation)
        => new()
        {
            AgentId = agentId,
            TenantId = context.TenantId,
            Tool = capability.Tool,
            ToolId = capability.ToolId,
            Action = capability.Action,
            Resource = capability.Resource,
            DataClassification = capability.DataClassification,
            Context = context,
            DelegationChain = delegation == null || delegation.Depth == 0
                ? null
                : new DelegationChain
                {
                    DelegatedBy = delegation.DelegatedBy ?? string.Empty,
                    Depth = delegation.Depth,
                    MaxDepth = delegation.MaxDepth,
                    ParentTokenId = delegation.ParentTokenId,
                    RootIssuer = delegation.RootIssuer
                }
        };
}
