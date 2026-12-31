using SdJwt.Net.AgentTrust.Core;
using System.Security.Cryptography;
using System.Text;

namespace SdJwt.Net.AgentTrust.A2A;

/// <summary>
/// Checks that a delegated token comes from its parent and carries no more authority than the parent.
/// A restriction the parent sets must be present in the child: leaving it out would widen the child.
/// </summary>
public static class AttenuationValidator
{
    /// <summary>
    /// Validates a delegated token against its parent.
    /// </summary>
    /// <param name="parent">Verified parent token.</param>
    /// <param name="child">Verified child token.</param>
    /// <returns>Validation result with details of any violations.</returns>
    public static AttenuationValidationResult Validate(
        CapabilityVerificationResult parent,
        CapabilityVerificationResult child)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(child);
        if (parent.Capability == null || parent.Context == null || child.Capability == null || child.Context == null)
        {
            return AttenuationValidationResult.Invalid(["The token claims are missing."]);
        }

        var violations = new List<string>();
        CheckLink(parent, child, violations);
        CheckCapability(parent.Capability, child.Capability, violations);

        if (parent.Context.TenantId != null && !Same(parent.Context.TenantId, child.Context.TenantId))
        {
            violations.Add("Child tenant differs from parent tenant.");
        }

        if (parent.IsSenderConstrained && !child.IsSenderConstrained)
        {
            violations.Add("Child is not bound to a holder key, but its parent is.");
        }

        if (parent.ExpiresAt == null || child.ExpiresAt == null || child.ExpiresAt > parent.ExpiresAt)
        {
            violations.Add("Child expiry exceeds parent expiry.");
        }

        return violations.Count == 0
            ? AttenuationValidationResult.Valid()
            : AttenuationValidationResult.Invalid(violations);
    }

    private static void CheckLink(
        CapabilityVerificationResult parent,
        CapabilityVerificationResult child,
        List<string> violations)
    {
        var link = child.Delegation;
        if (link == null || link.Depth < 1)
        {
            violations.Add("Child token does not name a parent.");
            return;
        }

        if (!Same(link.ParentTokenId, parent.TokenId) || !SameHash(link.ParentTokenHash, parent.TokenHash))
        {
            violations.Add("Child token names a different parent.");
        }

        if (!Same(link.DelegatedBy, parent.Issuer) || !Same(link.DelegatedTo, child.Issuer) ||
            !parent.Audiences.Contains(child.Issuer, StringComparer.Ordinal))
        {
            violations.Add("Child issuer is not the agent the parent was issued to.");
        }

        var parentLink = parent.Delegation;
        var expectedDepth = (parentLink?.Depth ?? 0) + 1;
        if (link.Depth != expectedDepth || link.Depth > link.MaxDepth || link.MaxDepth > (parentLink?.MaxDepth ?? link.MaxDepth))
        {
            violations.Add($"Child delegation depth must be {expectedDepth} and within the parent's maximum.");
        }

        var rootIssuer = parentLink is { Depth: > 0 } ? parentLink.RootIssuer : parent.Issuer;
        if (!Same(link.RootIssuer, rootIssuer))
        {
            violations.Add("Child root issuer does not match the chain's root issuer.");
        }

        if (parentLink?.AllowedDownstreamAudiences is { } allowed &&
            (!child.Audiences.All(a => allowed.Contains(a, StringComparer.Ordinal)) ||
            link.AllowedDownstreamAudiences?.All(a => allowed.Contains(a, StringComparer.Ordinal)) != true))
        {
            violations.Add("Child audience is not one the parent allows.");
        }
    }

    private static void CheckCapability(CapabilityClaim parent, CapabilityClaim child, List<string> violations)
    {
        if (!Same(parent.Tool, child.Tool))
        {
            violations.Add("Child tool differs from parent tool.");
        }

        if (!Same(parent.ToolId, child.ToolId))
        {
            violations.Add("Child tool id differs from parent tool id.");
        }

        if (!Same(parent.Action, "*") && !Same(parent.Action, child.Action))
        {
            violations.Add("Child action is not within parent action.");
        }

        if (!ResourceScope.Covers(parent.Resource, child.Resource))
        {
            violations.Add("Child resource is not within parent resource.");
        }

        foreach (var (name, parentValue, childValue) in new[]
        {
            ("purpose", parent.Purpose, child.Purpose),
            ("tool version", parent.ToolVersion, child.ToolVersion),
            ("tool manifest hash", parent.ToolManifestHash, child.ToolManifestHash),
            ("resource type", parent.ResourceType, child.ResourceType),
            ("data classification", parent.DataClassification, child.DataClassification)
        })
        {
            if (parentValue != null && !Same(parentValue, childValue))
            {
                violations.Add($"Child {name} differs from parent {name}.");
            }
        }

        if (IsHigher(child.Limits?.MaxResults, parent.Limits?.MaxResults) ||
            IsHigher(child.Limits?.MaxInvocations, parent.Limits?.MaxInvocations) ||
            IsHigher(child.Limits?.MaxPayloadBytes, parent.Limits?.MaxPayloadBytes))
        {
            violations.Add("Child limits exceed parent limits.");
        }
    }

    private static bool IsHigher(int? child, int? parent) => parent != null && (child == null || child > parent);

    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.Ordinal);

    private static bool SameHash(string? left, string? right)
        => left != null && right != null &&
            CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));
}
