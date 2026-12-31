# SdJwt.Net.Vc - Verifiable Credentials

[![NuGet Version](https://img.shields.io/nuget/v/SdJwt.Net.Vc.svg)](https://www.nuget.org/packages/SdJwt.Net.Vc/)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](https://opensource.org/licenses/Apache-2.0)

Implementation of **SD-JWT-based Verifiable Credentials** aligned with [draft-ietf-oauth-sd-jwt-vc-28](https://datatracker.ietf.org/doc/draft-ietf-oauth-sd-jwt-vc/28/). Provides strongly-typed models and validation for verifiable credentials using the SD-JWT format.

## Features

-   **Draft 28 Alignment**: SD-JWT VC issuance and verification, including `aka_vcts` type matching, `x5c`-only issuers, and validation of credentials against claim metadata
-   **Type Safety**: Strongly-typed models for all VC components
-   **Media Type Support**: Requires `dc+sd-jwt`. The legacy `vc+sd-jwt` type is rejected unless you [opt in](#accept-legacy-credentials-during-migration)
-   **X.509 Issuers**: Issue and verify credentials with an `x5c` certificate chain, including ES256 as HAIP requires
-   **Safe Metadata Retrieval**: HTTPS only, size and time limits, and no requests to internal addresses
-   **Status Integration**: Built-in support for status claims and revocation checking
-   **VCT Validation**: Collision-Resistant Name validation for VCT claims

## Installation

```bash
dotnet add package SdJwt.Net.Vc
```

## Quick Start

### Issue a Verifiable Credential

```csharp
using SdJwt.Net.Vc.Issuer;

var vcIssuer = new SdJwtVcIssuer(issuerKey, SecurityAlgorithms.EcdsaSha256);

var vcPayload = new SdJwtVcPayload
{
    Issuer = "https://university.example.edu",
    Subject = "did:example:student123",
    IssuedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
    ExpiresAt = DateTimeOffset.UtcNow.AddYears(4).ToUnixTimeSeconds(),
    AdditionalData = new Dictionary<string, object>
    {
        ["degree"] = "Bachelor of Science",
        ["major"] = "Computer Science",
        ["gpa"] = 3.8,
        ["graduation_date"] = "2024-06-15"
    }
};

var credential = vcIssuer.Issue(
    "https://university.edu/credentials/degree",
    vcPayload,
    sdOptions,
    holderJwk);
```

### Verify a Verifiable Credential

```csharp
using SdJwt.Net.Vc.Verifier;

var vcVerifier = new SdJwtVcVerifier(keyResolver);
var expectedNonce = "nonce-123";

var result = await vcVerifier.VerifyAsync(
    presentation,
    validationParams,
    kbJwtValidationParameters: kbParams,
    expectedKbJwtNonce: expectedNonce,
    expectedVctType: "https://university.edu/credentials/degree");

var verifiedClaims = result.ClaimsPrincipal;
var verifiedVct = result.VctType;
```

### Issue and Verify with an X.509 Certificate

```csharp
var options = new SdIssuanceOptions
{
    // Signing certificate first, then intermediates. Leave out the trust anchor.
    SigningCertificateChain = new[] { signingCertificate, intermediateCertificate }
};
var credential = vcIssuer.Issue(vct, vcPayload, options, holderJwk);

var resolverOptions = new X5cIssuerSigningKeyResolverOptions();
resolverOptions.TrustedRoots.Add(trustAnchorCertificate);
var vcVerifier = new SdJwtVcVerifier(new X5cIssuerSigningKeyResolver(resolverOptions));
```

### Accept Legacy Credentials During Migration

SD-JWT VC draft-28 requires `typ` to be `dc+sd-jwt`. If you still receive credentials issued with `vc+sd-jwt`, enable the switch until those credentials are reissued:

```csharp
var policy = new SdJwtVcVerificationPolicy { AcceptLegacyTyp = true };
var result = await vcVerifier.VerifyAsync(presentation, validationParams, verificationPolicy: policy);
```

See [Migrating from vc+sd-jwt](../../docs/guides/migrating-legacy-sd-jwt-vc-type.md).

### Retrieve Metadata Safely

Issuer and type metadata URLs come from the credential, so treat them as untrusted. The resolvers reject internal host names and addresses. On .NET 8 or later, use the provided client as well, because it also checks the addresses that DNS returns and every redirect target:

```csharp
using var httpClient = MetadataHttpClientFactory.Create();
var typeResolver = new TypeMetadataResolver(httpClient);
```

On `netstandard2.1` that client is not available, so restrict outbound traffic at the network level.

## Real-World Examples

-   **Medical Licenses**: Healthcare professional credentials
-   **University Degrees**: Academic achievement verification
-   **Employment Records**: Job position and verification workflows
-   **Government IDs**: Citizen identity credentials

## Documentation

For more examples and integration patterns, see the [main repository](https://openwallet-foundation-labs.github.io/sd-jwt-dotnet/).

## License

Licensed under the [Apache License 2.0](https://opensource.org/licenses/Apache-2.0).
