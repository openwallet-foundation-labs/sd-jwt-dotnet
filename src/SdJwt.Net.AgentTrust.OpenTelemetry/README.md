# SdJwt.Net.AgentTrust.OpenTelemetry

Connects Agent Trust metrics and traces to OpenTelemetry.

> Preview. APIs may change between releases.

## Install

```bash
dotnet add package SdJwt.Net.AgentTrust.OpenTelemetry
```

## Usage

```csharp
using SdJwt.Net.AgentTrust.OpenTelemetry;

builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddAgentTrustInstrumentation())
    .WithMetrics(m => m.AddAgentTrustInstrumentation());
```

`SdJwt.Net.AgentTrust.Core` and `SdJwt.Net.AgentTrust.Policy` record the token and policy metrics themselves. You do not need to call anything else.

To count audit receipts, including the ones that could not be written, register your receipt writer like this:

```csharp
builder.Services.AddAgentTrustReceiptWriter<LoggingReceiptWriter>();
```

`TelemetryReceiptWriter` without an inner writer only counts receipts. It does not store them.

See [Agent Trust Operations](https://github.com/openwallet-foundation-labs/sd-jwt-dotnet/blob/main/docs/concepts/agent-trust-ops.md#opentelemetry-integration) for the list of metrics.

## Related Packages

-   `SdJwt.Net.AgentTrust.Core`
