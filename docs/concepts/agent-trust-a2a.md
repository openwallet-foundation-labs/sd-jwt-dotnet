# Agent-to-Agent Delegation

> **Level:** Advanced preview extension

> This package does not implement the A2A protocol. `AgentTrustMetadata` is project metadata, not the A2A Agent Card. The token format may change if the profile moves to [Delegate SD-JWT](../project/proposals/agent-trust-redesign.md).

## Simple explanation

When one agent delegates a subtask to another agent, the delegation must be bounded: the sub-agent should not gain more authority than the original caller, and the delegation chain should not go infinitely deep.

## In one sentence

`SdJwt.Net.AgentTrust.A2A` mints capability tokens that are linked to a parent and never exceed it, and verifies the whole chain at the tool.

## What you will learn

- How delegation chains work in Agent Trust
- How `maxDepth` prevents unbounded delegation
- How capability constraints are inherited and narrowed

## Why delegation chains matter

Consider an orchestrator agent that delegates a "look up member" task to a specialist agent, which in turn delegates a "query database" subtask to a data agent. Without enforcement:

- The data agent might claim broader authority than the orchestrator intended
- The chain might grow to arbitrary depth, making audit impossible
- There is no cryptographic proof that the original caller authorized the final action

With Agent Trust, the tool receives every token in the chain. Each one is signed, and each names the next agent as its audience, so the chain shows who gave which authority to whom.

## How it works

```mermaid
sequenceDiagram
    participant O as Orchestrator
    participant A as Analyst agent
    participant T as Tool server

    O->>A: Root token (aud = analyst)
    A->>A: Verify root token, apply policy, mint narrower token
    A->>T: Root token + delegated token (aud = tool)
    T->>T: Verify every signature and link
    T->>T: Check that authority only narrows
    T->>T: Apply policy to the delegated request
    T-->>A: Result
```

### Delegation rules

| Rule                 | What it means                                                                                                                                                        |
| -------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Linked tokens        | A delegated token contains the ID and SHA-256 hash of its parent. Its issuer must be an audience of the parent.                                                      |
| Depth limit          | The depth increases by one at each hop. It cannot exceed the `MaxDepth` of the chain or the maximum that the verifier sets.                                          |
| Capability narrowing | `A2ADelegationIssuer` refuses to mint a token that is wider than its parent, and `DelegationChainValidator` checks this again.                                       |
| Policy check         | Policy is evaluated when the token is minted and, if you use `PolicyEnforcedVerifier`, when the chain is verified.                                                   |
| Single use           | Only the last token is used up. A parent can be used for more than one delegation, up to its `MaxInvocations` limit if it has one. A rejected replay does not count. |

### Delegation token structure

A delegation token extends the standard capability token with:

| Claim                                   | Purpose                                        |
| --------------------------------------- | ---------------------------------------------- |
| `delegation.ParentTokenId`              | ID of the parent token                         |
| `delegation.ParentTokenHash`            | Hash of the parent token                       |
| `delegation.RootIssuer`                 | Issuer of the first token in the chain         |
| `delegation.DelegatedBy`                | Agent that issued the parent token             |
| `delegation.DelegatedTo`                | Agent that issues this token                   |
| `delegation.Depth`                      | Position in the chain. The root token has none |
| `delegation.MaxDepth`                   | Maximum allowed chain depth                    |
| `delegation.AllowedDownstreamAudiences` | Optional list of permitted audiences           |

All standard capability token claims (`iss`, `aud`, `exp`, `jti`, `cap`, `ctx`) are also present. The delegation token is a full SD-JWT with its own signature.

|                      |                                                                                                                                                                               |
| -------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Audience**         | Architects designing multi-agent delegation topologies with bounded authority.                                                                                                |
| **Purpose**          | Explain how delegated tokens are minted, how the chain is verified, and how authority narrows at each hop.                                                                    |
| **Scope**            | Delegation token structure, chain validation, depth tracking, capability narrowing. Out of scope: single-hop token model (see [Agent Trust Profile](agent-trust-profile.md)). |
| **Success criteria** | Reader can mint a delegated token with `A2ADelegationIssuer` and verify the chain with `DelegationChainValidator`.                                                            |

## Classes

| Class                             | Purpose                                                              |
| --------------------------------- | -------------------------------------------------------------------- |
| `A2ADelegationIssuer`             | Verifies the parent tokens, applies policy, and mints a narrower one |
| `A2ADelegationOptions`            | Parent tokens, audience, capability, lifetime, and sender constraint |
| `DelegationChainValidator`        | Verifies a chain, from the root token to the last one                |
| `DelegationChainValidationResult` | Result with the depth, root issuer, and verified last token          |
| `AttenuationValidator`            | Compares two verified tokens. The two classes above call it          |
| `AgentTrustMetadata`              | Project-specific agent description                                   |

### Attenuation rules

| Rule             | Enforcement                                                                                                                                  |
| ---------------- | -------------------------------------------------------------------------------------------------------------------------------------------- |
| Expiry           | The child must not expire after its parent                                                                                                   |
| Tool             | Must be the same                                                                                                                             |
| Action           | Must be the same, unless the parent action is `*`                                                                                            |
| Resource         | Must be the same, or below a parent resource that ends in `/` or `/*`. `accounts/1` does not cover `accounts/10`                             |
| Limits           | Must not be higher. A child cannot leave out a limit that the parent has                                                                     |
| Tenant           | Must match when the parent names one                                                                                                         |
| Tool details     | Version, manifest hash, resource type, data classification, and purpose must match when the parent names them. The tool ID must always match |
| Holder key       | Must be present when the parent has one                                                                                                      |
| Delegation depth | Must be the parent depth plus one, and within the maximum                                                                                    |
| Root issuer      | Must stay the same through the chain                                                                                                         |

## Verify a chain at the tool

The HTTP middleware and the MCP guard accept a single token and reject a delegated one that arrives without its parents. For delegated calls, send the parent tokens with the request and call `DelegationChainValidator` in your handler. The verifier must know the key of every agent in the chain.

Knowing a key does not mean that the agent may grant authority of its own. Pass `trustedRoots` to `AddAgentTrustA2A` or `DelegationChainValidator` to list the issuers that may start a chain. `Enterprise` and `Regulated` modes require this list. Do not add agents that only delegate to the trusted issuers of an endpoint that accepts single tokens, unless policy limits what they may do there.

The [MCP demo](../examples/agent-trust/mcp-tool-governance-demo.md) includes a working example.

## Related concepts

- [Agent Trust Kits](agent-trust-kits.md) - package overview and architecture
- [Agent Trust Profile](agent-trust-profile.md) - capability token model and threat model
- [Agent Trust Operations](agent-trust-ops.md) - deployment modes and operational guidance
