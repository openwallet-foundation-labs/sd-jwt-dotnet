# SdJwt.Net.StatusList - Status List Management

[![NuGet Version](https://img.shields.io/nuget/v/SdJwt.Net.StatusList.svg)](https://www.nuget.org/packages/SdJwt.Net.StatusList/)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](https://opensource.org/licenses/Apache-2.0)

Implementation of Token Status List token creation and verification for revocation and suspension workflows, aligned with `RFC 10100`.

## Features

-   **Status List Token Issuance**: Create signed `statuslist+jwt` and `statuslist+cwt` tokens
-   **Verifier Support**: Fetch, validate, and evaluate status list entries
-   **Multi-bit Status Values**: 1, 2, 4, or 8 bits per credential entry
-   **RFC 10100 Encoding**: ZLIB-compressed byte arrays and media type negotiation for the JWT and CWT formats
-   **Caching and Retry Options**: HTTP retrieval and cache controls in verifier options
-   **Resource Limits**: `MaxResponseBytes` and `MaxDecompressedBytes` bound downloaded and decompressed lists (16 MiB each by default)
-   **X.509 Support**: Publish and resolve the signing certificate through the `x5c` header, as HAIP requires
-   **Operational Helpers**: APIs for revoke, suspend, reinstate, and aggregation

## Installation

```bash
dotnet add package SdJwt.Net.StatusList
```

## Quick Start

### Create a Status List Token

```csharp
using SdJwt.Net.StatusList.Issuer;
using SdJwt.Net.StatusList.Models;

var statusManager = new StatusListManager(statusKey, SecurityAlgorithms.EcdsaSha256);

// 0 = valid, 1 = invalid, 2 = suspended (using 2 bits)
var statusValues = new byte[]
{
    (byte)StatusType.Valid,
    (byte)StatusType.Invalid,
    (byte)StatusType.Suspended
};

var statusListToken = await statusManager.CreateStatusListTokenAsync(
    subject: "https://issuer.example.com/status/1",
    statusValues: statusValues,
    bits: 2,
    issuer: "https://issuer.example.com");
```

### Check Credential Status

Status checking is disabled unless `EnableStatusChecking` is set. A disabled check returns `StatusType.NotChecked`, which is never valid. When `ValidateStatusListIssuer` is enabled, provide the issuer from the already validated credential; a missing or different Status List Token issuer fails the check.

```csharp
using SdJwt.Net.StatusList.Verifier;
using SdJwt.Net.StatusList.Models;

var statusVerifier = new StatusListVerifier(httpClient);

var statusClaim = new StatusClaim
{
    StatusList = new StatusListReference
    {
        Index = 1,
        Uri = "https://issuer.example.com/status/1"
    }
};

var statusResult = await statusVerifier.CheckStatusAsync(
    statusClaim,
    issuer => ResolveStatusIssuerKeyAsync(issuer),
    options: new StatusListOptions { EnableStatusChecking = true },
    credentialIssuer: "https://issuer.example.com");

if (statusResult.IsValid)
{
    Console.WriteLine("Credential status is valid.");
}
else
{
    Console.WriteLine($"Credential status is {statusResult.Status} ({statusResult.StatusValue}).");
}
```

To cancel a check, pass a `CancellationToken` as the fifth argument. It cancels the HTTP request, the response body read, and the delay between retries. Cancellation throws `OperationCanceledException`, even when `FailOnStatusCheckError` is `false`. An HTTP timeout is not cancellation and follows the retry policy.

```csharp
var statusResult = await statusVerifier.CheckStatusAsync(
    statusClaim, issuerKeyProvider, options, credentialIssuer, cancellationToken);
```

### Use X.509 Certificates (HAIP)

```csharp
// Issuer: signing certificate first, then intermediates. Leave out the trust anchor.
var statusManager = new StatusListManager(
    statusKey, SecurityAlgorithms.EcdsaSha256, new[] { signingCertificate });

// Verifier: X5cIssuerSigningKeyResolver is in SdJwt.Net.Vc and validates the chain against your trusted roots
var options = new StatusListOptions
{
    EnableStatusChecking = true,
    SigningKeyResolver = token => x5cResolver.ResolveSigningKeyAsync(token)
};
```

### Use CWT Status Lists

Use the CWT format when your ecosystem profile asks for it, for example with COSE-based credentials. The format is fixed by your profile, so the verifier requests and accepts only the one you choose. The default is JWT.

```csharp
// Issuer: serve the bytes as application/statuslist+cwt
byte[] token = await statusManager.CreateStatusListCwtAsync(
    "https://issuer.example.com/status/1", statusValues, bits: 2, timeToLive: 3600, issuer: "https://issuer.example.com");
byte[] updated = await statusManager.UpdateStatusListCwtAsync(
    token, new Dictionary<int, StatusType> { [42] = StatusType.Invalid });

// Verifier
var options = new StatusListOptions
{
    EnableStatusChecking = true,
    TokenFormat = StatusListTokenFormat.Cwt,
    // Optional: resolve the key from the x5chain header instead of the issuer key provider
    CwtSigningKeyResolver = context => Task.FromResult(x5cResolver.ResolveSigningKey(context.CertificateChain))
};
StatusClaim statusClaim = StatusClaim.FromCbor(encodedStatusClaim);
var result = await statusVerifier.CheckStatusAsync(statusClaim, issuerKeyProvider, options, credentialIssuer);
```

Supported algorithms are ES256, ES384, ES512, PS256, PS384, and PS512. HS256, HS384, and HS512 produce a COSE_Mac0 message and suit only closed systems that share a key.

To use a list with mdoc credentials, pass `statusClaim.ToCbor()` to `MdocIssuerBuilder.WithStatus` and check the reference in an `IMdocRevocationProvider`. See [Revocation with a Token Status List](../SdJwt.Net.Mdoc/README.md#revocation-with-a-token-status-list) in the `SdJwt.Net.Mdoc` README.

## Common Use Cases

-   **Revocation**: Mark credentials as invalid when compromised
-   **Temporary Suspension**: Pause credentials during investigations
-   **High-volume Checking**: Cache and validate status lists in verifier gateways
-   **Lifecycle Governance**: Track status transitions as part of audit and compliance

## Documentation

For complete workflows, see:

-   [Revocation guide](../../docs/guides/managing-revocation.md)
-   [Architecture deep dive](../../docs/concepts/ecosystem-architecture.md)

## License

Licensed under the [Apache License 2.0](https://opensource.org/licenses/Apache-2.0).
