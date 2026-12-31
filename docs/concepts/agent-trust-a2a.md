# Agent-to-Agent Delegation

> **Level:** Advanced preview extension

> **Current limits:** This package does not implement the A2A protocol, and its `AgentCard` type is not the A2A Agent Card. `DelegationChainValidator` can verify only a single token: it rejects chains of two or more. See the [Agent Trust redesign proposal](../project/proposals/agent-trust-redesign.md).

## Simple explanation

When one agent delegates a subtask to another agent, the delegation must be bounded: the sub-agent should not gain more authority than the original caller, and the delegation chain should not go infinitely deep.

## In one sentence

`SdJwt.Net.AgentTrust.A2A` mints delegated capability tokens with a policy check and a depth limit, and provides a separate check that a child token does not exceed its parent.

## What you will learn

- How delegation chains work in Agent Trust
- How `maxDepth` prevents unbounded delegation
- How capability constraints are inherited and narrowed

## Why delegation chains matter

Consider an orchestrator agent that delegates a "look up member" task to a specialist agent, which in turn delegates a "query database" subtask to a data agent. Without enforcement:

- The data agent might claim broader authority than the orchestrator intended
- The chain might grow to arbitrary depth, making audit impossible
- There is no cryptographic proof that the original caller authorized the final action

Agent Trust delegation tokens record the parent token ID and depth. They do not yet prove that the parent authorized the child.

## How it works

### Delegation rules

| Rule                 | What it means                                                                                                      |
| -------------------- | ------------------------------------------------------------------------------------------------------------------ |
| Depth tracking       | `A2ADelegationIssuer` increments `delegation.Depth` and refuses to mint once it reaches `MaxDepth`.                |
| Capability narrowing | `AttenuationValidator` checks that a child is equal to or narrower than its parent. Your application must call it. |
| Policy check         | Each delegation is evaluated by the policy engine before the token is minted.                                      |

### Delegation token structure

A delegation token extends the standard capability token with:

| Claim                      | Purpose                                                   |
| -------------------------- | --------------------------------------------------------- |
| `delegation.ParentTokenId` | Token ID supplied by the caller for the parent capability |
| `delegation.Depth`         | Current depth in the chain                                |
| `delegation.MaxDepth`      | Maximum allowed chain depth                               |

All standard capability token claims (`iss`, `aud`, `exp`, `jti`, `cap`, `ctx`) are also present. The delegation token is a full SD-JWT with its own signature.

|                      |                                                                                                                                                                               |
| -------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Audience**         | Architects designing multi-agent delegation topologies with bounded authority.                                                                                                |
| **Purpose**          | Explain how delegated tokens are minted, how `MaxDepth` limits delegation, and how to check that authority narrows.                                                           |
| **Scope**            | Delegation token structure, chain validation, depth tracking, capability narrowing. Out of scope: single-hop token model (see [Agent Trust Profile](agent-trust-profile.md)). |
| **Success criteria** | Reader can mint a delegated token with `A2ADelegationIssuer` and check it with `AttenuationValidator`.                                                                        |

## Classes

| Class                             | Purpose                                                                    |
| --------------------------------- | -------------------------------------------------------------------------- |
| `AgentCard`                       | Project-specific agent description. Not compatible with the A2A Agent Card |
| `DelegationChainValidator`        | Verifies one token and a maximum depth. Rejects longer chains              |
| `A2ADelegationIssuer`             | Mints delegation tokens with policy check and depth control                |
| `A2ADelegationOptions`            | Delegation configuration: issuer, audience, capability, depth              |
| `DelegationChainValidationResult` | Typed result with `Valid`/`Invalid` factory methods                        |
| `AttenuationValidator`            | Validates child capabilities are equal or narrower than parent             |
| `AttenuationValidationResult`     | Typed result with `IsValid` and `Violations` list                          |

### Attenuation rules

`AttenuationValidator` checks these rules when you pass it the parent and child token options:

| Rule               | Enforcement                                                                  |
| ------------------ | ---------------------------------------------------------------------------- |
| Lifetime           | Child lifetime must not exceed parent lifetime                               |
| Tool match         | Child tool must match parent tool                                            |
| Action narrowing   | Parent wildcard (`*`) allows any child action; otherwise must match exactly  |
| Resource narrowing | Exact match, wildcard parent, or prefix narrowing (child starts with parent) |
| Tenant match       | Child tenant must match parent tenant if specified                           |
| Delegation depth   | Child depth must equal parent depth + 1 and not exceed maxDepth              |
| Root issuer        | `rootIssuer` must remain consistent through the chain                        |

## Related concepts

- [Agent Trust Kits](agent-trust-kits.md) - package overview and architecture
- [Agent Trust Profile](agent-trust-profile.md) - capability token model and threat model
- [Agent Trust Operations](agent-trust-ops.md) - deployment modes and operational guidance
