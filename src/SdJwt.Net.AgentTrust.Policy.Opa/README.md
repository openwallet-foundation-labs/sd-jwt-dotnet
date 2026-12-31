# SdJwt.Net.AgentTrust.Policy.Opa

An `IPolicyEngine` that asks an [Open Policy Agent](https://www.openpolicyagent.org/) (OPA) server for each decision.

> Preview. APIs may change between releases.

## Install

```bash
dotnet add package SdJwt.Net.AgentTrust.Policy.Opa
```

## Usage

```csharp
using SdJwt.Net.AgentTrust.Policy.Opa;

builder.Services.AddAgentTrustOpaPolicy(options =>
{
    options.BaseUrl = "https://opa.internal.example.com";
    options.PolicyPath = "/v1/data/agenttrust/allow";
    options.Timeout = TimeSpan.FromSeconds(2);
});
```

`BaseUrl` must use HTTPS unless OPA runs on the same host. If a service mesh already protects the connection, set `AllowInsecureHttp`. Redirects are not followed, and invalid options stop the application at startup.

Use `IHttpClientBuilder` with the client name `OpaHttpPolicyEngine.HttpClientName` to add authentication, a client certificate, or retries.

## Policy Result

The rule can return a boolean:

```rego
package agenttrust

default allow := false

allow if {
    input.agentId == "agent://ops-eu"
    input.tool == "payments"
    input.action == "Read"
}
```

It can also return an object with `allow`, and optionally `denialReason`, `denialCode`, `constraints`, `obligations`, `policyId`, and `policyVersion`. An unknown member in a permit, or in its `constraints` or `obligations`, causes a denial, so a misspelled restriction is never ignored.

## Failure Behavior

The engine always fails closed:

| Situation                                                    | Denial code           |
| ------------------------------------------------------------ | --------------------- |
| The rule returns false                                       | `opa_denied`          |
| The rule is undefined, for example because the path is wrong | `opa_undefined`       |
| OPA cannot be reached, times out, or returns invalid data    | `policy_engine_error` |

The ASP.NET Core middleware returns 503 for `policy_engine_error` and 403 for the others.

## Input

The `input` document contains `agentId`, `userId`, `tenantId`, `tool`, `toolId`, `action`, `resource`, `dataClassification`, `correlationId`, `workflowId`, `stepId`, `delegatedBy`, `rootIssuer`, `delegationDepth`, `delegationMaxDepth`, `requestBinding`, `approval`, and `attributes`. Empty members are left out.

## Related Packages

-   `SdJwt.Net.AgentTrust.Policy`
