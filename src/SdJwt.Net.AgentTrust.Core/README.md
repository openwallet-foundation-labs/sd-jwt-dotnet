# SdJwt.Net.AgentTrust.Core

Issue and verify short-lived SD-JWT capability tokens for agent-to-tool and agent-to-agent calls.

> Preview. Agent Trust is a project-defined profile, not an IETF, OpenID Foundation, or OWF standard.

## Install

```bash
dotnet add package SdJwt.Net.AgentTrust.Core
```

## What This Package Provides

-   `CapabilityTokenIssuer` mints capability tokens.
-   `CapabilityTokenVerifier` verifies them in one fail-closed pipeline.
-   `SenderConstraint` binds a token to a DPoP key, an mTLS certificate, or an SD-JWT key binding key.
-   `RequestBinding` binds a token to an HTTP request or an MCP tool call.
-   `INonceStore`, `IReceiptWriter`, `IKeyCustodyProvider`, `IJwksKeyResolver`, and `IRevocationStore` are the extension points. `MemoryNonceStore` and `InMemoryKeyCustodyProvider` are for development only.
-   `AgentTrustMetrics` and `AgentTrustActivitySource` record metrics and traces without a dependency on OpenTelemetry.

## Quick Start

```csharp
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using System.Security.Cryptography;

using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var signingKey = new ECDsaSecurityKey(ecdsa) { KeyId = "assistant-1-2026" };
var publicKey = new ECDsaSecurityKey(ECDsa.Create(ecdsa.ExportParameters(false))) { KeyId = signingKey.KeyId };

var issuer = new CapabilityTokenIssuer(signingKey, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore());
var minted = issuer.Mint(new CapabilityTokenOptions
{
    Issuer = "agent://assistant-1",
    Audience = "https://tool-api.example.com",
    Capability = new CapabilityClaim
    {
        Tool = "crm",
        Action = "Read",
        Resource = "customers/42",
        Limits = new CapabilityLimits { MaxResults = 25 }
    },
    Context = new CapabilityContext { CorrelationId = Guid.NewGuid().ToString("N") },
    Lifetime = TimeSpan.FromMinutes(1)
});

var verifier = new CapabilityTokenVerifier(new MemoryNonceStore());
var result = await verifier.VerifyAsync(
    minted.Token,
    new AgentTrustVerificationContext
    {
        ExpectedAudience = "https://tool-api.example.com",
        TrustedIssuers = new Dictionary<string, SecurityKey> { ["agent://assistant-1"] = publicKey },
        ExpectedToolId = "crm",
        ExpectedAction = "Read",
        ExpectedResource = "customers/42"
    });

if (!result.IsValid)
{
    // FailureKind tells you how to respond. ErrorCode identifies the check that failed.
    Console.WriteLine($"{result.FailureKind}: {result.ErrorCode}");
}
```

Take the expected tool, action, and resource from the request that the server is about to run, never from the token.

When you fill in `ActualRequest` yourself, set `Body` to an empty array for a request without a body. If the body is not supplied, checks that need it fail.

## What the Verifier Checks

-   Token type, and signing algorithm against an allowlist. The default list is ES256, ES384, ES512, PS256, PS384, and PS512.
-   Signature, with the issuer's key selected by `kid` when a key resolver is used.
-   `iss`, `aud`, `iat`, `exp`, `jti`, `cap`, and `ctx`. The lifetime must not exceed `MaxTokenLifetime`.
-   Tool, action, resource, and tenant, when the context sets the expected value.
-   Request binding, tool manifest hash, and proof of possession. A token that carries a request binding or a holder key is rejected if the matching request data or proof is missing. A manifest hash is compared when the verifier has an expected value, and is required in `Regulated` mode or with `RequireToolManifestBinding`.
-   Policy, when the context sets `Authorize`.
-   Revocation, when an `IRevocationStore` is supplied.
-   Replay. The token ID is recorded last, so a rejected request does not use up a valid token.

`MaxInvocations` (at most 1000) and `MaxPayloadBytes` are enforced by the verifier. `MaxResults` must be enforced by the tool, because only the tool sees the results.

The holder of a token can withhold a claim that its issuer made disclosable. This library lets issuers do so only for correlation data in `ctx`. If you trust issuers that use other software, set `ExpectedTenantId`, or require `ctx.tenantId` in the policy, so that a withheld tenant is a denial.

## Security Modes

A mode sets the minimum controls. Individual options can add controls but cannot remove one that the mode requires.

| Mode         | Minimum controls                                                                                                                               |
| ------------ | ---------------------------------------------------------------------------------------------------------------------------------------------- |
| `Demo`       | None beyond the configured options                                                                                                             |
| `Pilot`      | None beyond the configured options. This is the default                                                                                        |
| `Enterprise` | Asymmetric signature, proof of possession, replay prevention, and request binding for MCP calls and HTTP methods other than GET, HEAD, OPTIONS |
| `Regulated`  | `Enterprise`, plus request binding for every request and a tool manifest hash that matches the expected one                                    |

## Before Production

-   Give each agent its own asymmetric key, held in a KMS or HSM. An issuer's verification key must not be able to sign.
-   Implement `INonceStore` on shared storage when more than one instance verifies tokens. `TryMarkAsUsedAsync` must be atomic.
-   Implement `IReceiptWriter` on durable, append-only storage.
-   Use `Enterprise` or `Regulated` mode for actions that change data.

## Related Packages

-   `SdJwt.Net.AgentTrust.Policy`
-   `SdJwt.Net.AgentTrust.AspNetCore`
-   `SdJwt.Net.AgentTrust.Mcp`
-   `SdJwt.Net.AgentTrust.A2A`
