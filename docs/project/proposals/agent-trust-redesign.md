# Proposal: Agent Trust Redesign

|                    |                                                                                                                                                                                                     |
| ------------------ | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Status**         | Proposed                                                                                                                                                                                            |
| **Progress**       | Phase 1 is complete. Phases 2 to 5 are not started                                                                                                                                                  |
| **Created**        | 2026-12-31                                                                                                                                                                                          |
| **Package**        | `SdJwt.Net.AgentTrust.*`                                                                                                                                                                            |
| **New package?**   | One: `SdJwt.Net.Delegation`. Four existing packages are retired or merged                                                                                                                           |
| **Public API?**    | Yes, breaking. All affected packages are Preview                                                                                                                                                    |
| **Specifications** | [Delegate SD-JWT](https://datatracker.ietf.org/doc/draft-ietf-oauth-delegate-sd-jwt/), [MCP 2026-07-28 authorization](https://modelcontextprotocol.io/specification/2026-07-28/basic/authorization) |

---

## Decision

Stop building a general agent authorization framework. Build the one part that needs SD-JWT: **verifiable, offline-checkable delegation of narrow authority from a user to an agent, and from one agent to another**.

1. Implement the OAuth working group's Delegate SD-JWT draft in a new `SdJwt.Net.Delegation` package.
2. Rebuild Agent Trust as a thin profile on top of it, with one fail-closed verification pipeline.
3. Use existing standards for identity, access tokens, and policy decisions instead of project-specific ones.
4. Reduce eight Agent Trust packages to three.

## Why change

The design has three structural problems. The text below describes the packages before Phase 1.

- **The token does not use SD-JWT features.** Capability tokens carry no selective disclosures, so they behave like ordinary JWTs with a different `typ`.
- **Delegation is asserted, not proven.** A delegated token names a parent token ID. Nothing in it proves that the parent authorized the child. Phase 1 corrected this with a project-specific chain of tokens. Phase 3 replaces that format with the standard one.
- **The adapters do not connect to the real SDKs.** The MCP, Microsoft Agent Framework, and A2A packages do not reference the SDKs or protocol types that they are named after.

The standards have also moved since the design was written:

| Area               | Position on 2026-12-31                                                                                                                                | Effect on Agent Trust                                                  |
| ------------------ | ----------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------- |
| Delegate SD-JWT    | OAuth working group draft -00, October 2026. Replaces the earlier individual draft. Supports multi-hop chains and names agentic systems as a use case | Direct fit. Replaces the custom `delegation` claim                     |
| Transaction Tokens | OAuth working group draft -11, waiting for write-up                                                                                                   | Preferred for call-chain context inside one trust domain               |
| Identity chaining  | [RFC 10092](https://datatracker.ietf.org/doc/rfc10092/), December 2026                                                                                | Preferred for crossing trust domains with an authorization server      |
| Agent identity     | WIMSE working group draft [AIMS](https://datatracker.ietf.org/doc/draft-ietf-wimse-aims/) -01, November 2026                                          | Agent identity comes from the workload platform, not from this library |
| MCP                | Revision 2026-07-28 is stateless. A server is an OAuth resource server, must validate token audience, and must not pass tokens through                | Agent Trust must not use the `Authorization` header on MCP calls       |
| A2A                | Version 1.0 defines no delegation or capability token. Extensions are declared by URI                                                                 | Agent Trust can be a declared A2A extension                            |
| AuthZEN            | [Authorization API 1.0](https://openid.net/specs/authorization-api-1_0-final.html) is final, January 2026                                             | Standard request and response for external policy decisions            |
| AP2                | Version 0.2 mandates are SD-JWTs that cite Delegate SD-JWT                                                                                            | A second consumer for the same package                                 |

Microsoft's [Agent Governance Toolkit](https://microsoft.github.io/agent-governance-toolkit/packages/dotnet-sdk/) now covers policy rules, MCP tool scanning, and audit for .NET. Competing there would duplicate a larger project. Its identity model does not cover holder-bound SD-JWT delegation, which is where this library is strong.

## Where Agent Trust fits

Use the first row that matches. Agent Trust applies only to the last two.

| Need                                                                                                   | Use                                  |
| ------------------------------------------------------------------------------------------------------ | ------------------------------------ |
| A client calls an MCP server or API                                                                    | OAuth access token for that audience |
| Context follows a request through services in one trust domain                                         | Transaction Tokens                   |
| An agent crosses domains and both have authorization servers                                           | RFC 10092                            |
| A user or organization delegates limited authority that a third party must verify without calling back | Delegate SD-JWT                      |
| An agent passes part of that authority to another agent                                                | Delegate SD-JWT, additional hop      |

## Target design

```mermaid
sequenceDiagram
    participant User as User or organization
    participant A as Agent A
    participant B as Agent B
    participant Tool as Tool server

    User->>A: SD-JWT with constraints, cnf = key A
    A->>B: KB-SD-JWT with narrower constraints, cnf = key B
    B->>Tool: OAuth access token, plus chain and final KB-JWT
    Tool->>Tool: Check each signature against the previous cnf
    Tool->>Tool: Check each hop only narrows authority
    Tool->>Tool: Check aud, nonce, request hash, replay, policy
```

Each hop is signed with the key that the previous hop named in `cnf`. The tool server needs to trust only the first issuer. Intermediate agents need no registration.

### Token profile

| Element           | Current                                      | Proposed                                                                                                                            |
| ----------------- | -------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------- |
| Chain             | `delegation.ParentTokenId`                   | Delegate SD-JWT serialization, bound by `sd_hash` or `issuer_jwt_hash`                                                              |
| Authority         | Custom `cap` object, PascalCase member names | `authorization_details` ([RFC 9396](https://www.rfc-editor.org/rfc/rfc9396)) with a registered `type`                               |
| Request integrity | `req_bind` with method, URI, and body hash   | Hash of the MCP tool name and arguments, canonicalized with [RFC 8785](https://www.rfc-editor.org/rfc/rfc8785), in the final KB-JWT |
| Possession        | Optional and off by default                  | Always required. There is no bearer mode                                                                                            |
| Transport         | `Authorization` header or a custom header    | `Agent-Capability` header, separate from the OAuth token                                                                            |
| Revocation        | Unimplemented interface                      | `SdJwt.Net.StatusList` for grants that live longer than a few minutes                                                               |

The draft does not define attenuation rules or a maximum depth. The Agent Trust profile must define both:

- Every constraint in a child must be equal to or narrower than its parent. An absent constraint in a child inherits the parent value.
- An unknown constraint type fails verification.
- `exp` cannot increase from one hop to the next.
- The verifier sets the maximum depth. The token cannot raise it.

### Verification pipeline

One pipeline serves HTTP, MCP, and A2A. Each step must pass before the next one runs:

1. Parse the token within size and depth limits.
2. Check `typ` and `alg` against explicit allowlists. A missing `typ` fails.
3. Verify the first signature against a trusted issuer key selected by `kid`.
4. Verify each hop against the previous `cnf`, in both directions.
5. Validate `iat`, `nbf`, and `exp`. All three are required.
6. Check that authority only narrows.
7. Verify the final key binding: `aud`, `nonce`, `iat`, and request hash.
8. Match the requested tool, action, and resource, which come from the server and not from the token.
9. Check grant status and evaluate policy.
10. Reserve the `jti` for the full acceptance window, including clock skew.
11. Write a receipt for every outcome, including failures.

Replay state changes only at step 10, so a failed or stolen attempt cannot use up a valid token.

### Options that cannot mislead

Replace `AgentTrustSecurityMode` and its separate switches with named presets that set real values, for example `AgentTrustProfile.Production()`. Validate options at startup, and fail if a preset needs a component that is missing, such as a distributed replay store.

## Packages

| Package                    | Proposal                                            | Reason                                                                      |
| -------------------------- | --------------------------------------------------- | --------------------------------------------------------------------------- |
| `SdJwt.Net.Delegation`     | **New**                                             | Delegate SD-JWT for any use, including AP2 and OpenID4VP `transaction_data` |
| `AgentTrust.Core`          | **Keep, rewrite**                                   | Token profile, pipeline, policy interface, receipts, metrics                |
| `AgentTrust.AspNetCore`    | **Keep, rewrite**                                   | Implement as an `AuthenticationHandler` with standard 401 and 403 responses |
| `AgentTrust.Mcp`           | **Keep, rewrite**                                   | Implement as filters for the official `ModelContextProtocol` 2.x SDK        |
| `AgentTrust.Policy`        | Merge into Core                                     | Too small to version separately                                             |
| `AgentTrust.OpenTelemetry` | Merge into Core                                     | Metrics need only `System.Diagnostics.Metrics`                              |
| `AgentTrust.Policy.Opa`    | Replace with an AuthZEN client                      | One standard client works with any conforming decision point                |
| `AgentTrust.A2A`           | Retire, then publish an A2A extension specification | The A2A .NET SDK is still a prerelease                                      |
| `AgentTrust.Maf`           | Retire                                              | An agent's MCP calls go through the MCP package                             |

Phase 1 already removed the Core interfaces and models that had no implementation or caller, such as the capability authority, introspection, tool registry, workload identity, and receipt signer. Add each one back when working code needs it.

## Plan

| Phase         | Scope                                                                | Done when                                                                                       |
| ------------- | -------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------- |
| 1. Harden     | Correct the current verifier, adapters, and options. No new features | Every review finding has a regression test that failed first                                    |
| 2. Reduce     | Mark retired packages as deprecated on NuGet. Remove unused types    | Four Agent Trust packages or fewer build and publish                                            |
| 3. Delegate   | `SdJwt.Net.Delegation`, marked Spec-Tracking                         | Two-hop and three-hop chains verify, and altered, reordered, widened, and mis-bound chains fail |
| 4. Integrate  | New Core profile, ASP.NET Core handler, and MCP filters              | An end-to-end sample runs a delegated call against an MCP SDK server                            |
| 5. Contribute | A2A extension specification and feedback on the draft                | An issue is filed for each ambiguity found in the draft                                         |

Phase 1 does not depend on the rest. It is complete, and it stands even if this proposal is rejected.

## Risks

- **The draft will change.** Revision -00 has internal inconsistencies, such as whether `sd_hash` is required for the delegate key binding. Keep the package Preview, isolate the serialization code, and pin the draft revision in the documentation.
- **Chains add size.** Each hop adds a signature and disclosures. Set a default depth of 3 and measure header size in Phase 3. Send larger chains in request metadata.
- **Offline chains are hard to revoke.** The draft defines no mechanism. Use short lifetimes and status lists.

## Alternatives considered

| Alternative                                     | Why not                                                                                            |
| ----------------------------------------------- | -------------------------------------------------------------------------------------------------- |
| Correct the defects and keep the current design | Leaves a custom format for a problem that a working group is now standardizing                     |
| Use only Transaction Tokens                     | They need a token service in each trust domain and do not support third-party offline verification |
| Retire Agent Trust completely                   | Gives up a use case that fits this library and that AP2 is already adopting                        |

## Open decisions

1. Can the four packages be retired in the next major release, or do they need one release marked as obsolete?
2. Does `SdJwt.Net.Delegation` ship separately, or inside the core `SdJwt.Net` package once the draft is stable?
3. Does the [v0.9 architecture specification](../../proposals/agent-trust-enterprise-architecture-sdk-spec-v0.8.md) stay as background, or is it archived when this proposal is accepted?
