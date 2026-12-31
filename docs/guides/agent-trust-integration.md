# How to integrate preview Agent Trust into tool APIs

| Field                | Value                                                  |
| -------------------- | ------------------------------------------------------ |
| **Package maturity** | Preview (SdJwt.Net.AgentTrust.\*)                      |
| **Code status**      | Runnable package APIs with illustrative service wiring |
| **Related concept**  | [Agent Trust Kits](../concepts/agent-trust-kits.md)    |

> Agent Trust packages are preview extensions. APIs, token formats, and policy schemas may change in future releases.

|                      |                                                                                                                                                                                                                                                                      |
| -------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Audience**         | Developers wiring Agent Trust into AI agent runtimes and tool APIs.                                                                                                                                                                                                  |
| **Purpose**          | Walk through an end-to-end flow: defining policy, minting bounded capability tokens in the agent runtime, and verifying them in an ASP.NET Core tool API, using `SdJwt.Net.AgentTrust.*` packages.                                                                   |
| **Scope**            | Policy definition, token minting with MAF adapter, ASP.NET Core middleware/authorization setup, controller-level capability enforcement, and production hardening. Out of scope: architecture and threat model (see [Agent Trust](../concepts/agent-trust-kits.md)). |
| **Success criteria** | Reader can define allow/deny policy rules, mint capability tokens for tool calls, verify tokens via middleware, and enforce per-endpoint capability requirements.                                                                                                    |

## What your application still owns

This guide does not provide: production signing key custody, agent identity attestation, trust anchor governance, audit log storage, rate limiting, or production policy authoring and lifecycle management.

---

## Prerequisites

```bash
dotnet add package SdJwt.Net.AgentTrust.Core
dotnet add package SdJwt.Net.AgentTrust.Policy
dotnet add package SdJwt.Net.AgentTrust.AspNetCore
dotnet add package SdJwt.Net.AgentTrust.Maf
# Optional packages for extended scenarios:
dotnet add package SdJwt.Net.AgentTrust.OpenTelemetry  # Metrics and telemetry
dotnet add package SdJwt.Net.AgentTrust.Policy.Opa     # OPA external policy
dotnet add package SdJwt.Net.AgentTrust.Mcp            # MCP protocol trust
dotnet add package SdJwt.Net.AgentTrust.A2A            # Agent-to-agent delegation
```

---

## 1. Define policy

```csharp
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

var rules = new PolicyBuilder()
    .Deny("*", "payments", "Delete")
    .Allow("agent://ops-*", "payments", "Read", c =>
    {
        c.MaxLifetime(TimeSpan.FromSeconds(60));
        c.Limits(new CapabilityLimits { MaxResults = 200 });
    })
    .Build();

IPolicyEngine policyEngine = new DefaultPolicyEngine(rules);
```

---

## 2. Mint tokens in the agent runtime

Each agent signs with its own private key. Only the public key goes to the tool API.

```csharp
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Maf;
using System.Security.Cryptography;

// Demo only: load the key from a KMS or HSM in production.
var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var signingKey = new ECDsaSecurityKey(ecdsa) { KeyId = "ops-eu-2026" };
var issuer = new CapabilityTokenIssuer(signingKey, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore());

var adapter = new McpTrustAdapter(
    issuer,
    policyEngine,
    "agent://ops-eu",
    toolAudienceMapping: new Dictionary<string, string> { ["payments"] = "https://tools.example.com" },
    toolActionMapping: new Dictionary<string, string> { ["payments"] = "Read" });

var tokenResult = await adapter.MintForToolCallAsync(
    toolName: "payments",
    context: new CapabilityContext { CorrelationId = Guid.NewGuid().ToString("N") });
```

The action comes from your mapping, never from the tool arguments, because the model controls those. The adapter throws `AgentTrustPolicyDeniedException` when policy denies the call.

Send `tokenResult.Token` as `Authorization: Bearer <token>`.

---

## 3. Verify tokens in ASP.NET Core tool API

```csharp
using SdJwt.Net.AgentTrust.AspNetCore;
using SdJwt.Net.AgentTrust.Policy;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddSingleton<IPolicyEngine>(policyEngine);
builder.Services.AddAgentTrustJwks(new Dictionary<string, string>
{
    ["agent://ops-eu"] = "https://ops-eu.example.com/.well-known/jwks.json"
});
builder.Services.AddAgentTrustVerification(options =>
{
    options.Audience = "https://tools.example.com";
    options.PublicOrigin = "https://tools.example.com";
});

var app = builder.Build();
app.UseAgentTrustVerification();
app.MapControllers();
app.Run();
```

To configure keys directly instead of loading them from a JWKS endpoint, set `options.TrustedIssuers`. Without a registered `IPolicyEngine`, every request is denied.

Controller example:

```csharp
using Microsoft.AspNetCore.Mvc;
using SdJwt.Net.AgentTrust.AspNetCore;

[ApiController]
[Route("payments")]
public sealed class PaymentsController : ControllerBase
{
    [HttpGet("{id}")]
    [RequireCapability("payments", "Read")]
    public IActionResult GetPayment(string id)
    {
        var issuer = HttpContext.GetAgentIssuer();
        var ctx = HttpContext.GetCapabilityContext();
        return Ok(new { id, issuer, correlationId = ctx?.CorrelationId });
    }
}
```

If you prefer named authorization policies, register one with `AddAuthorizationBuilder().AddAgentTrustPolicy("payments.read", "payments", "Read")`, and call `app.UseAuthorization()` after `app.UseAgentTrustVerification()`.

The middleware returns 401 for a missing or invalid token and 403 when the token or policy does not allow the request. See [the full status table](../concepts/agent-trust-aspnetcore.md#responses).

---

## 4. Production hardening checklist

1. Use an asymmetric key per agent, held in a KMS or HSM.
2. Register an `INonceStore` on shared storage. `TryMarkAsUsedAsync` must check and record in one atomic step.
3. Register an `IReceiptWriter` that writes to durable, append-only storage.
4. Set `SecurityMode` to `Enterprise` or `Regulated` for actions that change data.
5. Give each tool or service its own audience.
6. Test the policy for every high-risk tool action.

---

## 5. OpenTelemetry observability

Add metrics for token operations and policy decisions:

```csharp
using SdJwt.Net.AgentTrust.OpenTelemetry;

// In your OpenTelemetry setup
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddAgentTrustInstrumentation());

// Optional: also count the receipts that were written or that failed
builder.Services.AddAgentTrustReceiptWriter<LoggingReceiptWriter>();
```

Defined metrics:

| Metric                               | Type      | Description                  |
| ------------------------------------ | --------- | ---------------------------- |
| `agent_trust.capability.minted`      | Counter   | Tokens successfully minted   |
| `agent_trust.capability.verified`    | Counter   | Tokens successfully verified |
| `agent_trust.capability.rejected`    | Counter   | Token verification failures  |
| `agent_trust.policy.evaluated`       | Counter   | Policy evaluations           |
| `agent_trust.policy.denials`         | Counter   | Policy denials               |
| `agent_trust.replay.detected`        | Counter   | Replay attempts detected     |
| `agent_trust.pop.failed`             | Counter   | Proof-of-possession failures |
| `agent_trust.request_binding.failed` | Counter   | Request binding mismatches   |
| `agent_trust.receipt.written`        | Counter   | Audit receipts written       |
| `agent_trust.mint.duration`          | Histogram | Token minting latency        |
| `agent_trust.verify.duration`        | Histogram | Token verification latency   |

The Core and Policy packages record these metrics when tokens are minted, verified, and evaluated. Only `agent_trust.receipt.written` needs `TelemetryReceiptWriter`.

Distributed tracing activities are available via `AgentTrustActivitySource`.

---

## 6. OPA external policy engine

To externalize policy evaluation to Open Policy Agent:

```csharp
using SdJwt.Net.AgentTrust.Policy.Opa;

builder.Services.AddAgentTrustOpaPolicy(options =>
{
    options.BaseUrl = "http://localhost:8181";
    options.PolicyPath = "/v1/data/agenttrust/allow";
    options.Timeout = TimeSpan.FromSeconds(5);
});
```

The `OpaHttpPolicyEngine` implements `IPolicyEngine` and sends the `PolicyRequest` to OPA as JSON. The rule can return a boolean, or an object with `allow` and optional constraints. An error, a timeout, or an undefined rule denies the request.

---

## 7. MCP protocol trust

These types do not depend on the MCP C# SDK. Call the interceptor before you send a tool call, and the guard before you run a tool:

```csharp
using SdJwt.Net.AgentTrust.Mcp;

// Client side
builder.Services.AddMcpClientTrust(options =>
{
    options.AgentId = "agent://billing-1";
    options.ToolAudienceMapping = new Dictionary<string, string>
    {
        ["calculate_invoice"] = "https://billing.example.com"
    };
    options.ToolActionMapping = new Dictionary<string, string>
    {
        ["calculate_invoice"] = "Read"
    };
    options.BindArguments = true;
});

// Server side
builder.Services.AddMcpServerTrust(options =>
{
    options.Audience = "https://billing.example.com";
    options.TrustedIssuers = new Dictionary<string, SecurityKey>
    {
        ["agent://billing-1"] = agentPublicKey
    };
    options.ToolActionMapping = new Dictionary<string, string>
    {
        ["calculate_invoice"] = "Read"
    };
    options.RequireRequestBinding = true;
});
```

Before the tool runs, pass the guard the call that the server is about to make:

```csharp
var decision = await guard.VerifyToolCallAsync(new McpToolCallRequest
{
    ToolName = toolName,
    Token = token,
    Arguments = arguments,
    Resource = resource // What the call reads or changes. Null when the tool has no resources.
});
```

Send the capability token in its own header, `X-Agent-Trust-Token` by default. MCP uses the `Authorization` header for the OAuth access token.

---

## 8. Agent-to-agent delegation

```csharp
using SdJwt.Net.AgentTrust.A2A;

builder.Services.AddAgentTrustA2A(maxDelegationDepth: 3, trustedRoots: ["agent://orchestrator"]);
```

- The delegating agent calls `A2ADelegationIssuer.DelegateAsync` with the tokens that gave it its authority. The issuer refuses to mint a token that exceeds them.
- `trustedRoots` lists the issuers that may start a chain. Without it, any trusted agent can. `Enterprise` and `Regulated` modes require it.
- The tool calls `DelegationChainValidator.ValidateChainAsync` with the whole chain, from the root token to the last one.

The HTTP middleware and the MCP guard accept a single token, so call the validator yourself for delegated calls. The [MCP demo server](https://github.com/openwallet-foundation-labs/sd-jwt-dotnet/blob/main/samples/McpTrustDemo/McpTrustDemo.Server/Program.cs) shows how. See also [Agent-to-Agent Delegation](../concepts/agent-trust-a2a.md).

---

## 9. Security modes

`AgentTrustSecurityMode` sets the minimum controls. Options can add controls but cannot remove one that the mode requires.

| Mode              | Minimum controls                                                                                                                   |
| ----------------- | ---------------------------------------------------------------------------------------------------------------------------------- |
| `Demo`            | None beyond the configured options                                                                                                 |
| `Pilot` (default) | None beyond the configured options                                                                                                 |
| `Enterprise`      | Asymmetric signature, proof of possession, replay prevention, and request binding for MCP calls and HTTP requests that change data |
| `Regulated`       | `Enterprise`, plus request binding for every request and a matching tool manifest hash                                             |

These options are available on the ASP.NET Core, MCP, and direct verification settings:

| Option                       | Default                      | Effect                                                  |
| ---------------------------- | ---------------------------- | ------------------------------------------------------- |
| `AllowedAlgorithms`          | ES256/384/512, PS256/384/512 | Rejects other signing algorithms, including HS256       |
| `EnforceReplayPrevention`    | `true`                       | Rejects a token that was already used                   |
| `RequireProofOfPossession`   | `false`                      | Requires a matching DPoP, mTLS, or key binding proof    |
| `RequireRequestBinding`      | `false`                      | Requires a token bound to the actual request            |
| `RequireToolManifestBinding` | `false`                      | Requires the tool manifest hash that the server expects |

A token that carries a request binding or sender constraint is always checked against it, even when the option is `false`.

---

## See also

- [Agent Trust Kits](../concepts/agent-trust-kits.md)
- [Agent Trust Tutorial](../tutorials/intermediate/07-agent-trust-kits.md)
- [Agent Trust Examples](../examples/agent-trust/agent-trust-end-to-end.md)
