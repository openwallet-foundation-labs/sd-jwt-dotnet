# Tutorial: Agent Trust Kits

> **Preview:** Agent Trust packages are preview trust extensions under active development. APIs may change between releases.

Build a bounded agent-to-tool trust flow using capability SD-JWTs.

**Time:** 25 minutes  
**Level:** Intermediate  
**Sample:** `samples/SdJwt.Net.Samples/02-Intermediate/06-AgentTrustKits.cs`

## What you will learn

- How to mint capability tokens for tool calls
- How to enforce policy-based allow/deny decisions
- How to verify capability tokens in ASP.NET Core
- How MAF middleware and MCP adapter fit into the flow

## Simple explanation

Agent Trust lets an AI agent prove what it is allowed to do. Instead of a broad API key, the agent presents a capability token (an SD-JWT) that specifies exactly which tools it can call, with what parameters, until what time.

## Packages used

| Package                       | Purpose                                   |
| ----------------------------- | ----------------------------------------- |
| `SdJwt.Net.AgentTrust.Core`   | Capability token minting and verification |
| `SdJwt.Net.AgentTrust.Policy` | Rule-based policy evaluation              |

## Where this fits

```mermaid
flowchart LR
    A["Orchestrator mints\ncapability token"] --> B["Agent presents\ntoken to tool"]
    B --> C["Tool verifies\ntoken + policy"]
    style A fill:#2a6478,color:#fff
    style B fill:#2a6478,color:#fff
    style C fill:#2a6478,color:#fff
```

## Step 1: Install packages

```bash
dotnet add package SdJwt.Net.AgentTrust.Core
dotnet add package SdJwt.Net.AgentTrust.Policy
dotnet add package SdJwt.Net.AgentTrust.AspNetCore
dotnet add package SdJwt.Net.AgentTrust.Maf
```

## Step 2: Define policy rules

```csharp
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

var rules = new PolicyBuilder()
    .Deny("*", "billing", "Delete")
    .Allow("agent://finance-*", "billing", "Read", c =>
    {
        c.MaxLifetime(TimeSpan.FromSeconds(60));
        c.Limits(new CapabilityLimits { MaxResults = 50 });
    })
    .Build();

var policyEngine = new DefaultPolicyEngine(rules);
```

## Step 3: Mint a capability token

```csharp
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Maf;
using System.Security.Cryptography;

var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var signingKey = new ECDsaSecurityKey(ecdsa) { KeyId = "finance-eu-1" };
var issuer = new CapabilityTokenIssuer(
    signingKey,
    SecurityAlgorithms.EcdsaSha256,
    new MemoryNonceStore());

var adapter = new McpTrustAdapter(
    issuer,
    policyEngine,
    "agent://finance-eu",
    toolAudienceMapping: new Dictionary<string, string> { ["billing"] = "https://tools.example.com" },
    toolActionMapping: new Dictionary<string, string> { ["billing"] = "Read" });

var tokenResult = await adapter.MintForToolCallAsync(
    "billing",
    new CapabilityContext { CorrelationId = Guid.NewGuid().ToString("N") });
```

The two mappings state who each tool belongs to and what it does. A tool that is missing from either one is not called.

## Step 4: Verify in ASP.NET Core tool API

The tool API needs only the public key:

```csharp
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.AspNetCore;
using SdJwt.Net.AgentTrust.Policy;

var publicKey = new ECDsaSecurityKey(ECDsa.Create(ecdsa.ExportParameters(false))) { KeyId = "finance-eu-1" };

builder.Services.AddSingleton<IPolicyEngine>(policyEngine);
builder.Services.AddAgentTrustVerification(options =>
{
    options.Audience = "https://tools.example.com";
    options.TrustedIssuers = new Dictionary<string, SecurityKey>
    {
        ["agent://finance-eu"] = publicKey
    };
});

app.UseAgentTrustVerification();
```

Protect endpoint:

```csharp
[RequireCapability("billing", "Read")]
[HttpGet("invoices/{id}")]
public IActionResult GetInvoice(string id) => Ok();
```

## Step 5: Send request with token

Set request header:

```text
Authorization: Bearer <tokenResult.Token>
```

## Demo vs production

This tutorial keeps the signing key and the replay store in memory. In production, hold the key in a KMS or HSM, register an `INonceStore` on shared storage, and write receipts to durable storage.

Set `options.SecurityMode` to `Enterprise` for actions that change data. It requires proof of possession and request binding.

## Common mistakes

- Using overly broad scopes (grant minimum required permissions per action)
- Setting long expiry times on capability tokens (short-lived tokens limit blast radius)

## Run the sample

```bash
cd samples/SdJwt.Net.Samples
dotnet run -- 2.6
```

## Troubleshooting

1. `401 Unauthorized`: the token is missing, expired, already used, signed by an untrusted key, or for a different audience. The `WWW-Authenticate` header and the server log give the reason.
2. `403 Forbidden`: the token is valid, but the policy or the `RequireCapability` attribute does not allow the request.
3. Every request is denied: check that an `IPolicyEngine` is registered.
4. `503 Service Unavailable`: the key resolver, replay store, or policy engine could not be reached.

## Next steps

- [Agent Trust Integration Guide](../../guides/agent-trust-integration.md) - OPA, MCP, A2A, and OTel integration
- [Agent Trust Kits](../../concepts/agent-trust-kits.md)
- [Agent Trust End-to-End Example](../../examples/agent-trust/agent-trust-end-to-end.md)

### Extended packages

After completing this tutorial, explore the extended Agent Trust ecosystem:

| Package                              | What it adds                                                                                                   |
| ------------------------------------ | -------------------------------------------------------------------------------------------------------------- |
| `SdJwt.Net.AgentTrust.OpenTelemetry` | Connects the built-in metrics and traces to OpenTelemetry                                                      |
| `SdJwt.Net.AgentTrust.Policy.Opa`    | Externalize policy to Open Policy Agent via HTTP; always fails closed                                          |
| `SdJwt.Net.AgentTrust.Mcp`           | `McpClientTrustInterceptor` mints tokens for MCP tool calls; `McpServerTrustGuard` verifies them               |
| `SdJwt.Net.AgentTrust.A2A`           | `A2ADelegationIssuer` mints narrower tokens from a parent; `DelegationChainValidator` verifies the whole chain |
