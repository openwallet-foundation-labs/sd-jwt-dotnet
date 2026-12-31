# SdJwt.Net.AgentTrust.Mcp

Capability tokens for Model Context Protocol (MCP) tool calls. This package does not reference the MCP C# SDK: your code calls it before sending a tool call and before running a tool.

> Preview. APIs may change between releases.

## Install

```bash
dotnet add package SdJwt.Net.AgentTrust.Mcp
```

## Client Side

```csharp
using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Mcp;

var interceptor = new McpClientTrustInterceptor(tokenIssuer, policyEngine, new McpClientTrustOptions
{
    AgentId = "agent://billing-1",
    ToolAudienceMapping = new Dictionary<string, string> { ["get_invoice"] = "https://billing.example.com" },
    ToolActionMapping = new Dictionary<string, string> { ["get_invoice"] = "Read" },
    BindArguments = true
});

var result = await interceptor.BeforeToolCallAsync(new McpToolCall
{
    ToolName = "get_invoice",
    Arguments = new Dictionary<string, object> { ["id"] = "INV-1" }
});
// Send result.Token with the call, in the X-Agent-Trust-Token header by default.
```

A tool without a mapped audience or action is not called. There is no default action.

Do not send the capability token in the `Authorization` header of an MCP request. MCP reserves that header for the OAuth access token.

## Server Side

```csharp
var guard = new McpServerTrustGuard(tokenVerifier, policyEngine, new McpServerTrustOptions
{
    Audience = "https://billing.example.com",
    TrustedIssuers = new Dictionary<string, SecurityKey> { ["agent://billing-1"] = agentPublicKey },
    ToolActionMapping = new Dictionary<string, string> { ["get_invoice"] = "Read" },
    RequireRequestBinding = true
}, receiptWriter);

var decision = await guard.VerifyToolCallAsync(new McpToolCallRequest
{
    ToolName = "get_invoice",
    Token = token,
    Arguments = arguments
});
if (!decision.IsValid)
{
    // Do not run the tool. decision.FailureKind says why.
}
```

-   Pass the tool name and arguments that the server is about to run, not values from the token.
-   `ToolActionMapping` states what each tool does. The guard rejects a token for a different action.
-   Set `McpToolCallRequest.Resource` when a token may be limited to a resource. The guard rejects such a token if the call does not name one.
-   With `BindArguments`, the token carries a hash of the canonical JSON arguments ([RFC 8785](https://www.rfc-editor.org/rfc/rfc8785)), so it cannot be used with other arguments.
-   `ToolManifestHashes`, set on both sides, ties a token to the tool definition that was reviewed.
-   `McpToolCallRequest.Proof` carries a DPoP proof, certificate thumbprint, or key binding JWT for sender-constrained tokens.
-   The guard accepts a single token. For delegated authority, validate the chain with `DelegationChainValidator` from `SdJwt.Net.AgentTrust.A2A`.

## Registration

`AddMcpClientTrust` and `AddMcpServerTrust` register these types with dependency injection. Call each once. Without a registered `IPolicyEngine`, every call is denied.

## Related Packages

-   `SdJwt.Net.AgentTrust.Core`
-   `SdJwt.Net.AgentTrust.Policy`
-   `SdJwt.Net.AgentTrust.A2A`
