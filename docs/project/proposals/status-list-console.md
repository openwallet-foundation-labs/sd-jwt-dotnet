# Proposal: Status List Console (UI for RFC 10100)

|                    |                                                                                                |
| ------------------ | ---------------------------------------------------------------------------------------------- |
| **Status**         | Proposed                                                                                       |
| **Priority**       | P2 - after Work Package 1 of [Credential Lifecycle Controls](credential-lifecycle-controls.md) |
| **Created**        | 2026-12-31                                                                                     |
| **Package**        | None. Inspector in `samples/StatusListInspector`; console in its own repository                |
| **New package?**   | No                                                                                             |
| **Public API?**    | No new API beyond the lifecycle work package                                                   |
| **Specifications** | [RFC 10100, Token Status List](https://www.rfc-editor.org/rfc/rfc10100)                        |

---

## Decision

Build a UI, but not as a NuGet package. It has two parts that live in different places:

1. A **status inspector** for developers, in **this repository**: decode a Status List Token and explain why a check passes or fails.
2. An **operator console** for the Status Issuer, in a **separate repository**: find a credential, then revoke, suspend, or reinstate it.

Do not build a holder or public status page.

## Is a UI justified?

RFC 10100 does not define or require one. It specifies token formats, HTTP retrieval, and validation, all of which are machine-to-machine. The case for a UI comes from the operational duties the RFC leaves to the Status Issuer.

| Audience            | Justified? | Reason                                                                                                                                |
| ------------------- | ---------- | ------------------------------------------------------------------------------------------------------------------------------------- |
| Issuer operators    | Yes        | Revocation is a human decision with legal effect. It needs search, confirmation, a reason, and an audit trail.                        |
| Developers, support | Yes        | `lst` is compressed and bit-packed, so a failed check cannot be diagnosed by reading the token.                                       |
| Relying Parties     | No         | Status checking belongs in the verification pipeline (`StatusListVerifier`).                                                          |
| Holders             | No         | Wallets already display status. A separate page would add a place where `uri` and `idx` can be correlated.                            |
| Public dashboard    | No         | Section 12.4 warns that outsiders can infer issuance volume and revocation rate. Publishing those figures would do the work for them. |

A package is not justified because the UI depends on each issuer's identity provider, credential database, and approval rules.

## Same repository or separate?

The inspector is a sample. The console is a product. That difference decides where each one belongs.

| Question                                 | Inspector                                         | Console                                                                                                                          |
| ---------------------------------------- | ------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------- |
| Does it change with the library?         | Yes. It shows the library's own validation steps. | Rarely. It should use published packages, as any issuer would.                                                                   |
| Does it need its own releases?           | No. It is never published.                        | Yes. Release Please is set up with one version for this whole repository, so a console feature would release all 21 packages.    |
| Does it bring new dependencies to patch? | Few. No sign-in, database, or stored secrets.     | Many: sign-in, database, UI components, container image. Their security fixes should not wait for, or trigger, library releases. |
| Who maintains it?                        | Library maintainers.                              | People who run web applications. They do not need write access to cryptographic code.                                            |
| What does it cost contributors here?     | One small project in the build.                   | Browser tests, database setup, and image builds in every library pull request.                                                   |

The allocator, lifecycle manager, storage contract, and audit events stay in this repository. They are library features, and issuers need them with or without the console.

Create the console repository only when Phase 2 has shipped and an issuer has committed to using it. An empty repository created earlier would only need maintenance. The cost of separating them is that a change across both needs a library release first, which is acceptable because the console depends only on released APIs.

## What the UI must enforce

| Rule                                                             | Source       | UI behavior                                                                                  |
| ---------------------------------------------------------------- | ------------ | -------------------------------------------------------------------------------------------- |
| `bits` must be able to represent every status used               | Section 7    | Disable Suspend on 1-bit lists. The library now also rejects the change.                     |
| `uri` and `idx` must not be allocated twice                      | Section 13.3 | Indexes are read-only and come from the allocator.                                           |
| Sequential indexes reveal volume                                 | Section 12.4 | The allocator picks random free indexes. The console never offers "next index".              |
| Revoking a batch together can reveal that its tokens are related | Section 13.2 | Warn before a bulk revocation and offer to spread it over several publications.              |
| `SUSPENDED` discloses more than `INVALID`                        | Section 12.8 | Explain this when a list is created with 2 or more bits.                                     |
| Relying Parties cache lists for `ttl`, bounded by `exp`          | Section 13.7 | After a change, show the latest time at which cached copies can still report the old status. |
| Historical resolution has privacy costs                          | Section 12.7 | Off. A request with `time` returns 501.                                                      |

The server enforces every rule. The UI only explains them.

## Architecture

```mermaid
flowchart LR
    Operator["Operator"] -->|"OIDC sign-in"| Console["Console<br/>(Blazor, private network)"]
    Console --> Lifecycle["CredentialLifecycleManager<br/>IStatusIndexAllocator"]
    Lifecycle --> Store[("IStatusListStorage<br/>ETag concurrency")]
    Lifecycle --> Audit[("Append-only audit log")]
    Publisher["Publisher"] --> Store
    Publisher -->|"sign"| Kms["KMS or HSM key"]
    Publisher --> Provider["Status Provider<br/>(CDN, public)"]
    RP["Relying Party"] -->|"GET statuslist+jwt"| Provider
```

- **The console and the Status Provider are separate hosts.** The public host serves static signed tokens and has no access to the database or the signing key.
- **The console changes state; the publisher signs.** Compromising the web application does not expose the signing key.
- **Blazor on .NET 10.** The repository has no JavaScript build, and Blazor can call the existing libraries directly.
- **The mapping from credential to index stays in the issuer database.** It never appears in URLs, logs, or the published list.

## Screens

| Screen            | Purpose                                                                                                             |
| ----------------- | ------------------------------------------------------------------------------------------------------------------- |
| Lists             | URI, `bits`, capacity used, last published, `exp`, `ttl`. Highlights lists close to expiry or full.                 |
| Credential search | Look up by internal credential ID. Shows current status and history.                                                |
| Change status     | New status, required reason, effect on cached copies, confirmation. Revocation is final; only suspension is undone. |
| Audit             | Who changed what, when, and why. Export for auditors.                                                               |
| Inspector         | Paste a token and an index. Shows each Section 8.3 validation step with its result.                                 |

Roles are Viewer, Operator, and Approver. Bulk changes need an Approver who is not the requester.

The inspector accepts pasted tokens only. Fetching a URL supplied by the user would let the server be used to reach internal hosts, so remote fetching stays off unless an operator configures an allowlist.

The console must meet WCAG 2.2 AA, and status must never be shown by color alone.

## Delivery

| Phase | Scope                                                                         | Done when                                                                                                       |
| ----- | ----------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------- |
| 1     | Inspector, in this repository. Needs no storage, sign-in, or new library API. | The RFC 10100 Appendix C test vectors decode correctly, and each failure names the validation step that failed. |
| 2     | Lifecycle Work Package 1: allocator, lifecycle manager, storage, audit.       | Concurrent updates never lose a change, and no index is allocated twice.                                        |
| 3     | Operator console and publisher, in a separate repository.                     | An operator revokes a credential and `StatusListVerifier` reports it as invalid after the next publication.     |

Phase 1 is useful by itself and carries little risk. Decide on Phases 2 and 3 once an issuer has committed to using them.

## Library gaps this depends on

- `IStatusListStorage` has no implementation in `src`.
- There is no index allocator or audit event.
- `ReinstateTokensAsync` also reinstates revoked tokens. The lifecycle manager must limit it to suspended ones.
- `SdJwt.Net.Mdoc` does not read or write the status element of an mdoc, so mdoc issuers cannot use status lists end to end yet.

## Alternatives considered

| Alternative                         | Why not                                                                              |
| ----------------------------------- | ------------------------------------------------------------------------------------ |
| Everything in this repository       | Ties console releases and dependency patches to 21 library packages.                 |
| Everything in a separate repository | The inspector would lag behind the library changes it is meant to explain.           |
| No UI, command line only            | Suits developers, but not operators who need search, approval, and audit.            |
| Razor component NuGet package       | Commits the project to a UI API and its security support without evidence of demand. |
| Browser-only application            | Needs CORS on every Status Provider and cannot safely hold the credential mapping.   |
