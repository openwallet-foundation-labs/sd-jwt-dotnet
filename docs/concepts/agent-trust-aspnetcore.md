# ASP.NET Core Inbound Verification

> **Level:** Advanced preview extension

## Simple explanation

`SdJwt.Net.AgentTrust.AspNetCore` is middleware that verifies capability tokens on inbound HTTP requests. It sits in the ASP.NET Core pipeline and rejects requests that lack a valid, unexpired, correctly-scoped capability token.

## In one sentence

The middleware extracts an SD-JWT capability token from the `Authorization` header, verifies it, and makes the verified capability available to the endpoint handler.

## What you will learn

- How inbound verification works in the ASP.NET Core pipeline
- What the middleware checks (signature, audience, expiry, replay, policy)
- How to configure trusted issuers and audience binding
- How to access the verified capability in endpoint handlers

## Where it fits

```mermaid
flowchart LR
    Agent["Agent Runtime"] -->|"HTTP + Bearer token"| Pipeline["ASP.NET Core Pipeline"]
    Pipeline --> MW["AgentTrust Middleware"]
    MW --> Verify["Verify SD-JWT signature"]
    Verify --> Checks["Check aud, exp, jti\nEvaluate inbound policy"]
    Checks -->|Invalid| Reject["401/403"]
    Checks -->|Valid| Handler["Endpoint Handler\n(has verified capability)"]
```

## Reading the verified capability

After a successful check, endpoint handlers read the result through `HttpContext` extensions:

| Method                    | Returns                                           |
| ------------------------- | ------------------------------------------------- |
| `GetVerifiedCapability()` | `CapabilityClaim`: tool, action, resource, limits |
| `GetCapabilityContext()`  | `CapabilityContext`: correlation metadata         |
| `GetAgentIssuer()`        | Token issuer                                      |

## What the middleware checks

| Step | Check                                                        | Failure response |
| ---- | ------------------------------------------------------------ | ---------------- |
| 1    | Token present in the configured header                       | 401 Unauthorized |
| 2    | Issuer is trusted and the signature is valid                 | 403 Forbidden    |
| 3    | `aud` matches the configured audience                        | 403 Forbidden    |
| 4    | `exp` has not passed, and the lifetime is within the maximum | 403 Forbidden    |
| 5    | Signing algorithm is allowed                                 | 403 Forbidden    |
| 6    | `jti` has not been used                                      | 403 Forbidden    |
| 7    | Inbound policy permits the call                              | 403 Forbidden    |

The middleware does not check request binding (`req_bind`) or proof of possession (`cnf`). It writes a receipt when policy denies a call and after a permitted call completes. It does not write one when token verification fails.

```mermaid
flowchart TD
    subgraph Pipeline["ASP.NET Core Pipeline"]
        Auth["Authentication\n(OAuth/OIDC)"]
        AT["Agent Trust\nMiddleware"]
        Authz["Authorization\n([Authorize] + [RequireCapability])"]
        EP["Endpoint Handler"]
    end

    Auth --> AT
    AT -->|Verified capability| Authz
    Authz --> EP
```

|                      |                                                                                                                                                                               |
| -------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Audience**         | ASP.NET Core developers adding capability-token verification to HTTP APIs.                                                                                                    |
| **Purpose**          | Explain the inbound verification middleware pipeline: what it checks, how it integrates with standard authentication, and how endpoint handlers access verified capabilities. |
| **Scope**            | Middleware configuration, check table, relationship to `[Authorize]`. Out of scope: MCP interceptors (see [MCP Trust Interceptor](agent-trust-mcp.md)).                       |
| **Success criteria** | Reader can add `UseAgentTrustVerification()` to the ASP.NET Core pipeline and access verified capability claims in endpoint handlers.                                         |

## Relationship to standard ASP.NET Core authentication

This middleware does not replace `[Authorize]` or ASP.NET Core Identity. It adds an additional verification layer:

| Layer                   | What it does                     | Standard                             |
| ----------------------- | -------------------------------- | ------------------------------------ |
| Transport               | TLS/mTLS                         | ASP.NET Core Kestrel                 |
| Authentication          | Proves caller identity           | OAuth/OIDC via `AddAuthentication()` |
| Authorization (coarse)  | Checks roles/scopes              | `[Authorize(Roles=...)]`             |
| Capability verification | Verifies per-action SD-JWT token | Agent Trust middleware               |

Use standard authentication to know who is calling. Use capability verification to know what this specific call is authorized to do.

## Related concepts

- [Agent Trust Kits](agent-trust-kits.md) - package overview and architecture
- [Agent Trust Profile](agent-trust-profile.md) - capability token model and threat model
- [MCP Trust Interceptor](agent-trust-mcp.md) - MCP-specific trust interceptor
- [Agent Trust Operations](agent-trust-ops.md) - deployment modes and operational guidance
