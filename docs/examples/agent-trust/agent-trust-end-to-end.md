# Agent Trust End-to-End Example

| Field    | Value                                    |
| -------- | ---------------------------------------- |
| Level    | Intermediate                             |
| Maturity | Preview                                  |
| Runnable | Conceptual (paste into a console app)    |
| Packages | AgentTrust.Core, Policy, Maf, AspNetCore |
| Source   | Inline                                   |

> **Preview boundary:** This example uses Agent Trust preview packages. Agent Trust is a project-defined pattern for scoped agent/tool authorization. It is not an IETF, OpenID Foundation, MCP, or OWF standard.

This example demonstrates an end-to-end path:

1. Agent runtime evaluates policy and mints a capability SD-JWT.
2. Agent sends the token to a tool API.
3. Tool API verifies token + policy and authorizes endpoint execution.

```mermaid
sequenceDiagram
    participant Agent as Agent Runtime
    participant Policy as Policy Engine
    participant Issuer as Token Issuer
    participant Tool as Tool API

    Agent->>Policy: Evaluate (agent, tool, action)
    Policy-->>Agent: Allow + constraints
    Agent->>Issuer: Mint SD-JWT capability
    Issuer-->>Agent: Signed token (exp=45s)
    Agent->>Tool: HTTP GET + Bearer token
    Tool->>Tool: Verify signature, aud, exp, jti
    Tool->>Tool: Evaluate inbound policy
    Tool-->>Agent: 200 OK (authorized)
```

---

## 1. Shared Setup

```csharp
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;
using System.Security.Cryptography;

// The agent holds the private key. The tool API gets only the public key.
var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var signingKey = new ECDsaSecurityKey(ecdsa) { KeyId = "finance-eu-1" };
var publicKey = new ECDsaSecurityKey(ECDsa.Create(ecdsa.ExportParameters(false))) { KeyId = "finance-eu-1" };

var policyEngine = new DefaultPolicyEngine(
    new PolicyBuilder()
        .Deny("*", "ledger", "Delete")
        .Allow("agent://finance-*", "ledger", "Read", c =>
        {
            c.MaxLifetime(TimeSpan.FromSeconds(45));
            c.Limits(new CapabilityLimits { MaxResults = 100 });
        })
        .Build());
```

---

## 2. Agent Runtime (Outbound)

```csharp
// McpTrustAdapter lives in the AgentTrust.Maf package (MAF/MCP adapter layer)
using SdJwt.Net.AgentTrust.Maf;

var issuer = new CapabilityTokenIssuer(
    signingKey,
    SecurityAlgorithms.EcdsaSha256,
    new MemoryNonceStore());

var mcpAdapter = new McpTrustAdapter(
    issuer,
    policyEngine,
    "agent://finance-eu",
    toolAudienceMapping: new Dictionary<string, string> { ["ledger"] = "https://tools.example.com" },
    toolActionMapping: new Dictionary<string, string> { ["ledger"] = "Read" });

var token = await mcpAdapter.MintForToolCallAsync(
    toolName: "ledger",
    context: new CapabilityContext
    {
        CorrelationId = Guid.NewGuid().ToString("N"),
        WorkflowId = "wf-ledger-sync"
    });

using var http = new HttpClient();
http.DefaultRequestHeaders.Add("Authorization", $"Bearer {token.Token}");
var response = await http.GetAsync("https://tools.example.com/ledger/entries");
```

---

## 3. Tool API (Inbound)

```csharp
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.AspNetCore;
using SdJwt.Net.AgentTrust.Policy;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddSingleton<IPolicyEngine>(policyEngine);
builder.Services.AddAgentTrustVerification(options =>
{
    options.Audience = "https://tools.example.com";
    options.TrustedIssuers = new Dictionary<string, SecurityKey>
    {
        ["agent://finance-eu"] = publicKey
    };
});

var app = builder.Build();
app.UseAgentTrustVerification();
app.MapControllers();
app.Run();
```

Controller:

```csharp
using Microsoft.AspNetCore.Mvc;
using SdJwt.Net.AgentTrust.AspNetCore;

[ApiController]
[Route("ledger")]
public sealed class LedgerController : ControllerBase
{
    [HttpGet("entries")]
    [RequireCapability("ledger", "Read")]
    public IActionResult GetEntries()
    {
        var issuer = HttpContext.GetAgentIssuer();
        var context = HttpContext.GetCapabilityContext();
        return Ok(new
        {
            issuer,
            correlationId = context?.CorrelationId,
            entries = new[] { "entry-1", "entry-2" }
        });
    }
}
```

---

## 4. Expected Outcomes

- Token missing, invalid, expired, or already used: `401`
- Capability mismatch or policy deny: `403`
- Valid token + allowed action: `200`

---

## Related

- [MCP Tool Governance Demo](mcp-tool-governance-demo.md) -- full runnable demo
- [Demo Scenarios](demo-scenarios.md) -- scenario catalogue
- [Agent Trust Integration Guide](../../guides/agent-trust-integration.md)
- [Agent Trust Kits](../../concepts/agent-trust-kits.md)

## 5. Hardening Notes

1. Replace in-memory nonce store in production.
2. Keep capability token TTL short.
3. Scope audiences per tool endpoint, not per environment.
4. Persist receipts in centralized observability stack.
5. Hold signing keys in a KMS or HSM.
6. Use `Enterprise` or `Regulated` security mode for actions that change data.
