# SdJwt.Net.AgentTrust.Policy

Policy decisions for Agent Trust: a rule engine, and helpers that apply a decision when a token is minted or verified.

> Preview. APIs may change between releases.

## Install

```bash
dotnet add package SdJwt.Net.AgentTrust.Policy
```

## What This Package Provides

-   `IPolicyEngine` is the extension point for policy decisions.
-   `DefaultPolicyEngine` and `PolicyBuilder` provide wildcard allow and deny rules.
-   `PolicyEnforcedMinter` evaluates policy, applies the constraints, mints the token, and writes a receipt.
-   `PolicyEnforcedVerifier` verifies a token, evaluates policy before the token is used up, and writes a receipt.

## Quick Start

```csharp
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

var policyEngine = new DefaultPolicyEngine(new PolicyBuilder()
    .Deny("*", "payments", "Delete")
    .Allow("agent://ops-*", "payments", "Read", c =>
    {
        c.MaxLifetime(TimeSpan.FromSeconds(45));
        c.Limits(new CapabilityLimits { MaxResults = 100 });
    })
    .Build());

var decision = await policyEngine.EvaluateAsync(new PolicyRequest
{
    AgentId = "agent://ops-eu",
    Tool = "payments",
    Action = "Read",
    Resource = "merchant/42",
    Context = new CapabilityContext { CorrelationId = "corr-1" }
});
```

To mint a token under the same policy:

```csharp
var minter = new PolicyEnforcedMinter(policyEngine, receiptWriter);

// Throws AgentTrustPolicyDeniedException when policy denies the request.
var token = await minter.MintAsync(tokenIssuer, tokenOptions);
```

## Rule Semantics

-   `*` matches any number of characters in agent, tool, action, and resource patterns. Allow rules are case-sensitive. Deny rules ignore case, and also match a request that covers more than the pattern.
-   An allow rule for `customers/*` does not match a resource with `..` or percent-encoded separators in it.
-   Every rule needs an effect and agent, tool, and action patterns. The engine rejects incomplete rules when it is created.
-   Rules run by descending priority, and the first match decides. `PolicyBuilder` gives deny rules a higher priority than allow rules, so the order in which you add them does not matter.
-   A request that matches no rule is denied.
-   Constraints only narrow a token: the shorter lifetime and the lower limits win.
-   An obligation that the token does not meet is a denial. For example, `RequireProofOfPossession` denies a token without a sender constraint, and `RequireRequestBinding` denies one that does not cover the arguments or body.
-   `RequireApproval` and the effects `RequireApproval` and `StepUpRequired` are denials. The packages do not run approval workflows.

## Delegation

A delegated request is allowed only by a rule that covers it. `AllowDelegation` does not change what the agent may do on its own authority:

```csharp
var rules = new PolicyBuilder()
    .AllowDelegation("agent://orchestrator", "agent://analyst", maxDepth: 1, c => c.AllowAction("Read"))
    .Build();
```

## Related Packages

-   `SdJwt.Net.AgentTrust.Core`
-   `SdJwt.Net.AgentTrust.Policy.Opa`
-   `SdJwt.Net.AgentTrust.A2A`
