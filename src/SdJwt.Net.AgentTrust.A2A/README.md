# SdJwt.Net.AgentTrust.A2A

Delegated capability tokens for multi-agent workflows. This package does not implement the A2A protocol.

> Preview. APIs may change between releases.

## Install

```bash
dotnet add package SdJwt.Net.AgentTrust.A2A
```

## How Delegation Works

1. A root agent mints an ordinary capability token whose audience is the next agent.
2. That agent uses `A2ADelegationIssuer` to mint a narrower token. The new token contains the hash of its parent.
3. The tool receives the whole chain, from the root token to the last one, and checks it with `DelegationChainValidator`.

## Delegate

```csharp
using SdJwt.Net.AgentTrust.A2A;
using SdJwt.Net.AgentTrust.Core;

var delegated = await delegationIssuer.DelegateAsync(new A2ADelegationOptions
{
    ParentTokens = [rootToken],
    TrustedIssuers = new Dictionary<string, SecurityKey> { ["agent://orchestrator"] = orchestratorPublicKey },
    Issuer = "agent://analyst",
    Audience = "https://tools.example.com",
    Capability = new CapabilityClaim { Tool = "sql_query", Action = "Read" },
    Context = new CapabilityContext { CorrelationId = correlationId }
});
```

The issuer verifies the parent tokens, applies policy, and refuses to mint a token that exceeds its parent. The new token never outlives the parent. If the parent is bound to a holder key, the new token must be bound to one too (`SenderConstraint`).

The issuer checks the signatures of the parent tokens, not that the sender holds their keys. Verify the request that brought a key-bound token before you delegate from it.

## Validate

```csharp
var result = await chainValidator.ValidateChainAsync(
    [rootToken, delegated.Token],
    new AgentTrustVerificationContext
    {
        ExpectedAudience = "https://tools.example.com",
        TrustedIssuers = trustedAgentKeys,
        ExpectedToolId = "sql_query",
        ExpectedAction = "Read"
    });
```

The validator checks every signature and every link. It rejects a chain that is reordered, incomplete, too deep, or wider than its parent. Only the last token is used up, so an agent can delegate from the same parent more than once while it is valid.

The verifier must know the key of every agent in the chain, either in `TrustedIssuers` or through a key resolver.

## Trusted Roots

Every trusted issuer can sign a first token of its own, so an agent that should only pass on authority could also grant it. List the issuers that may start a chain:

```csharp
builder.Services.AddAgentTrustA2A(maxDelegationDepth: 3, trustedRoots: ["agent://orchestrator"]);
```

This registers both services. `Enterprise` and `Regulated` modes reject every chain until the list is set.

## Related Packages

-   `SdJwt.Net.AgentTrust.Core`
-   `SdJwt.Net.AgentTrust.Policy`
