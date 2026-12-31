# SdJwt.Net.AgentTrust.AspNetCore

ASP.NET Core middleware that verifies Agent Trust capability tokens on inbound HTTP requests.

> Preview. APIs may change between releases.

## Install

```bash
dotnet add package SdJwt.Net.AgentTrust.AspNetCore
```

## Setup

```csharp
using SdJwt.Net.AgentTrust.AspNetCore;
using SdJwt.Net.AgentTrust.Policy;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddSingleton<IPolicyEngine>(new DefaultPolicyEngine(
    new PolicyBuilder().Allow("agent://assistant-1", "crm", "Read").Build()));
builder.Services.AddAgentTrustJwks(new Dictionary<string, string>
{
    ["agent://assistant-1"] = "https://assistant-1.example.com/.well-known/jwks.json"
});
builder.Services.AddAgentTrustVerification(options =>
{
    options.Audience = "https://tool-api.example.com";
    options.PublicOrigin = "https://tool-api.example.com";
});

var app = builder.Build();
app.UseAgentTrustVerification();
app.MapControllers();
app.Run();
```

Without a registered `IPolicyEngine`, every request is denied. Invalid options stop the application at startup.

```csharp
[ApiController]
[Route("tools/customers")]
public sealed class CustomersController : ControllerBase
{
    [HttpGet("{id}")]
    [RequireCapability("crm", "Read")]
    public IActionResult GetCustomer(string id)
    {
        var capability = HttpContext.GetVerifiedCapability();
        return Ok(new { id, capability?.Resource });
    }
}
```

`RequireCapability` works on controllers and on minimal API handlers. It compares the tool and action, and the resource if you set `Resource`. If the resource depends on the request, compare it in the handler, for example with `ResourceScope.Covers(capability.Resource, requested)`.

If you use named policies instead (`AddAgentTrustPolicy`), or call `UseRouting` yourself, the order matters:

```csharp
app.UseRouting();
app.UseAgentTrustVerification();
app.UseAuthorization();
```

Place the middleware before any component that reads the request body. A body that was already read cannot be verified, and the request is rejected.

## Responses

| Status | Meaning                                                                                                             |
| ------ | ------------------------------------------------------------------------------------------------------------------- |
| 400    | More than one credential was sent                                                                                   |
| 401    | No token, or the token or its proof of possession is not valid. `WWW-Authenticate` names the scheme and error       |
| 403    | The token is valid, but it or the policy does not allow this request                                                |
| 413    | The body is larger than `MaxVerifiedBodyBytes` and must be read for verification, or larger than the server accepts |
| 500    | The verifier is not configured correctly                                                                            |
| 503    | A dependency such as the key resolver, replay store, or policy engine is unavailable                                |

A receipt is written for every decision before the endpoint runs.

## Proof of Possession and Request Binding

-   Tokens bound to a DPoP key must use `Authorization: DPoP <token>` with a proof in the `DPoP` header. A DPoP-bound token sent as `Bearer` is rejected, and so is an unbound token sent as `DPoP`.
-   Tokens bound to a certificate are compared with the client certificate of the connection.
-   Tokens bound to a request are compared with the actual method, URL, body, content type, and idempotency key.

Set `PublicOrigin` when a proxy ends TLS or changes the host, because both DPoP and request binding compare the public URL.

Set `RequireProofOfPossession` and `RequireRequestBinding` to refuse tokens without them, or set `SecurityMode` to `Enterprise` or `Regulated`. See the [Core README](../SdJwt.Net.AgentTrust.Core/README.md#security-modes).

## Key Resolution

`AddAgentTrustJwks` loads issuer keys over HTTPS, without following redirects. It caches them for one hour, reloads when a token names an unknown `kid`, and keeps using the last good keys for up to one more hour if the endpoint is down. If the issuer publishes an empty key set, its keys stop being trusted at the next reload. Only public signature keys are used. List all issuers in one call.

## Defaults

| Option                    | Default                               |
| ------------------------- | ------------------------------------- |
| `TokenHeaderName`         | `Authorization`                       |
| `TokenHeaderPrefix`       | `Bearer`                              |
| `ExcludedPaths`           | `/health`, `/ready`, `/.well-known/*` |
| `EnforceReplayPrevention` | `true`                                |
| `MaxVerifiedBodyBytes`    | 1 MiB                                 |
| `MaxTokenLifetime`        | 5 minutes                             |

The default replay store is in memory. Register an `INonceStore` on shared storage before you run more than one instance.

## Related Packages

-   `SdJwt.Net.AgentTrust.Core`
-   `SdJwt.Net.AgentTrust.Policy`
