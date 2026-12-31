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

| Method                        | Returns                                           |
| ----------------------------- | ------------------------------------------------- |
| `GetVerifiedCapability()`     | `CapabilityClaim`: tool, action, resource, limits |
| `GetCapabilityContext()`      | `CapabilityContext`: correlation metadata         |
| `GetAgentIssuer()`            | Token issuer                                      |
| `GetCapabilityVerification()` | The full verification result                      |

## What the middleware checks

1. The request has exactly one capability token.
2. The token type and signing algorithm are allowed, the issuer is trusted, and the signature is valid.
3. `aud`, `iat`, `exp`, and the maximum lifetime are correct.
4. The request matches `req_bind`, if the token has one: method, URL, body, content type, and idempotency key.
5. The caller proves possession of the key in `cnf`, if the token has one, with DPoP, mTLS, or an SD-JWT key binding JWT.
6. Policy permits the call.
7. The token has not been used before. This is recorded last, so a rejected request does not use up a valid token.

`SecurityMode`, `RequireProofOfPossession`, and `RequireRequestBinding` make steps 4 and 5 mandatory. A receipt is written for every decision before the endpoint runs.

## Responses

| Status | Meaning                                                                              |
| ------ | ------------------------------------------------------------------------------------ |
| 400    | More than one credential was sent                                                    |
| 401    | No token, or the token, its proof of possession, or its request binding is not valid |
| 403    | The token is valid, but it or the policy does not allow this request                 |
| 413    | The body is too large to be read for verification                                    |
| 500    | The verifier is not configured correctly                                             |
| 503    | The key resolver, replay store, or policy engine is unavailable                      |

Responses with status 401 and 403 have a `WWW-Authenticate` header as described in [RFC 6750](https://www.rfc-editor.org/rfc/rfc6750) and [RFC 9449](https://www.rfc-editor.org/rfc/rfc9449).

`[RequireCapability]` is enforced on controllers and on minimal API handlers. If you use `AddAgentTrustPolicy`, call `UseAuthorization()` after `UseAgentTrustVerification()`. Place the middleware before any component that reads the request body.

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
