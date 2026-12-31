# MCP Trust Interceptor

> **Level:** Advanced preview extension

## Simple explanation

The MCP trust interceptor adds capability-token authorization to Model Context Protocol tool calls. The client side attaches a scoped SD-JWT to each outgoing tool call. The server side verifies the token before executing the tool.

## In one sentence

`SdJwt.Net.AgentTrust.Mcp` ensures every MCP tool call carries a short-lived, per-action capability token that the server verifies before execution.

## What you will learn

- How the client interceptor attaches tokens to outgoing MCP calls
- How the server guard verifies tokens on incoming calls
- How to configure audience mapping and trusted issuers

## Why MCP needs per-tool authorization

MCP gives agents access to tools. Without per-tool authorization, an agent with access to one MCP server can call any tool on that server. If the agent is compromised (e.g., via prompt injection), the attacker can invoke any tool the agent can reach.

The MCP trust interceptor constrains this: each tool call requires a fresh capability token scoped to that specific tool and action. A token minted for `member.lookup/read` cannot be used to call `payments.transfer/execute`.

## How it works

```mermaid
sequenceDiagram
    participant Agent as Agent Runtime
    participant Interceptor as McpClientTrustInterceptor
    participant Policy as Policy Engine
    participant Issuer as Capability Issuer
    participant Guard as McpServerTrustGuard
    participant Tool as MCP Tool

    Agent->>Interceptor: Call tool (name, args)
    Interceptor->>Policy: Evaluate(agent, tool, action)
    Policy-->>Interceptor: Permit
    Interceptor->>Issuer: Mint token (tool, action, audience)
    Issuer-->>Interceptor: SD-JWT capability token
    Interceptor->>Guard: Tool call + token
    Guard->>Guard: Verify signature, aud, exp, tool, action, arguments
    Guard->>Policy: Evaluate(agent, tool, action)
    Policy-->>Guard: Permit
    Guard->>Guard: Record token as used
    Guard-->>Tool: Verified capability
    Tool-->>Agent: Result
```

### Client side

Your code calls `McpClientTrustInterceptor` before each tool call. The package does not reference the official MCP C# SDK. The interceptor:

1. Looks up the audience and action of the tool in your mappings. A tool without either is not called
2. Asks the policy engine whether the call is allowed
3. If permitted, mints a capability token for the tool, action, and optional resource
4. With `BindArguments`, adds a hash of the canonical arguments ([RFC 8785](https://www.rfc-editor.org/rfc/rfc8785)) to the token
5. Returns the token, which your code attaches to the outgoing call

### Server side

Your code calls `McpServerTrustGuard` before it runs a tool. The guard:

1. Receives an `McpToolCallRequest` with the tool name, arguments, and token
2. Verifies the signature, audience, and lifetime
3. Compares the token's tool, action, and resource with the call. A token that is limited to a resource is rejected if the call names none
4. Compares the request binding and tool manifest hash with the actual call
5. Checks proof of possession, if the token is bound to a key
6. Evaluates policy, then records the token as used
7. Writes a receipt and returns the result

The guard rejects a bound token if you call the overload that has no arguments. It accepts a single token: for delegated calls, use [`DelegationChainValidator`](agent-trust-a2a.md#verify-a-chain-at-the-tool).

### Where to send the token

The default header is `X-Agent-Trust-Token`. Do not use the `Authorization` header on MCP requests, because MCP uses it for the OAuth access token.

### Tool trust manifest

`McpToolTrustManifest` is a data model that lists a tool's name, audience, actions, and maximum token lifetime. The guard does not read it. To tie a token to a reviewed tool definition, set `ToolManifestHashes` on both sides.

|                      |                                                                                                                                                               |
| -------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Audience**         | Platform engineers integrating Agent Trust with MCP tool servers.                                                                                             |
| **Purpose**          | Explain how capability tokens are attached to outgoing MCP tool calls and verified on the server side before execution.                                       |
| **Scope**            | Client interceptor, server guard, tool trust manifests, audience mapping. Out of scope: core token model (see [Agent Trust Profile](agent-trust-profile.md)). |
| **Success criteria** | Reader can wire `McpClientTrustInterceptor` and `McpServerTrustGuard` into an MCP pipeline and configure tool trust manifests.                                |

## Classes

| Class                       | Purpose                                                                        |
| --------------------------- | ------------------------------------------------------------------------------ |
| `McpToolTrustManifest`      | Data model for a tool's audience and actions. Not read by the guard            |
| `McpToolCall`               | Represents a tool invocation with name, arguments, and metadata                |
| `McpClientTrustInterceptor` | Attaches capability tokens to outgoing MCP tool calls                          |
| `McpServerTrustGuard`       | Verifies capability tokens on incoming MCP tool executions                     |
| `McpToolCallRequest`        | The call that the server is about to run, with its token and proofs            |
| `McpClientTrustOptions`     | Client configuration: agent ID, audience and action mappings, argument binding |
| `McpServerTrustOptions`     | Server configuration: audience, trusted issuers, action mapping, security mode |

## Related concepts

- [Agent Trust Kits](agent-trust-kits.md) - package overview and architecture
- [Agent Trust Profile](agent-trust-profile.md) - capability token model and threat model
- [Agent Trust Integration Guide](../guides/agent-trust-integration.md) - step-by-step wiring guide
