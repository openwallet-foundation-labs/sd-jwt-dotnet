# SdJwt.Net.AgentTrust.Maf

Framework-neutral middleware that adds Agent Trust capability tokens to agent tool calls. This package does not reference the Microsoft Agent Framework or MCP SDKs.

> Preview. APIs may change between releases.

## Install

```bash
dotnet add package SdJwt.Net.AgentTrust.Maf
```

## What This Package Provides

-   `AgentTrustMiddleware` evaluates policy and mints a token before each tool call.
-   `McpTrustAdapter` mints a token for a single tool call when you do not have a pipeline.
-   `IAgentBuilder` and `FunctionCallContext` are the types you implement or fill in to connect your agent framework.
-   `AddAgentTrust` and `UseAgentTrust` register the services and the middleware.

## Adapter Example

```csharp
using Microsoft.IdentityModel.Tokens;
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Maf;
using SdJwt.Net.AgentTrust.Policy;

var tokenIssuer = new CapabilityTokenIssuer(signingKey, SecurityAlgorithms.EcdsaSha256, new MemoryNonceStore());
var policy = new DefaultPolicyEngine(new PolicyBuilder().Allow("agent://assistant-1", "sql", "Read").Build());

var adapter = new McpTrustAdapter(
    tokenIssuer,
    policy,
    "agent://assistant-1",
    toolAudienceMapping: new Dictionary<string, string> { ["sql"] = "https://sql.tools.example.com" },
    toolActionMapping: new Dictionary<string, string> { ["sql"] = "Read" });

var token = await adapter.MintForToolCallAsync(
    "sql",
    new CapabilityContext { CorrelationId = Guid.NewGuid().ToString("N") });
```

## Middleware Behavior

-   `ToolActionMapping` states what each tool does. For a tool that is not listed, the middleware uses `FunctionCallContext.ActionName`, so do not fill that from anything the model controls.
-   A call that policy denies, or for which no token can be minted, is not made. There is no fail-open option.
-   The token is written to the call metadata as `<prefix> <token>` under `TokenHeaderName`. A token left over from an earlier attempt is removed first.
-   `AddAgentTrust` denies every call until you set `PolicyEngineType` or register an `IPolicyEngine`. A type that you set there replaces an earlier registration.

## Related Packages

-   `SdJwt.Net.AgentTrust.Core`
-   `SdJwt.Net.AgentTrust.Policy`
-   `SdJwt.Net.AgentTrust.Mcp`
