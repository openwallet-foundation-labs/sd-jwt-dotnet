# SD-JWT .NET Documentation

![SD-JWT .NET Logo](images/sdjwtnet.svg)

A .NET ecosystem for **Selective Disclosure JSON Web Tokens**, verifiable credentials, wallet interoperability, and delegated agent trust. 21 NuGet packages plus an ASP.NET Core issuer reference server. 2,500+ xUnit tests. RFC 9901, OpenID4VC, SIOPv2, W3C VCDM 2.0, ISO 18013-5, eIDAS 2.0, and preview Agent Trust extensions.

---

## The Big Picture

Digital credential systems have five common jobs:

1. **Issue** a credential into a wallet.
2. **Store** it safely.
3. **Present** only the required claims.
4. **Verify** the credential and holder binding.
5. **Check** trust, status, and policy.

SD-JWT .NET provides .NET packages for each part of that lifecycle.

```mermaid
flowchart LR
    Issuer["Issuer<br/>Creates credential"]
    Wallet["Wallet / Holder<br/>Stores credential"]
    Verifier["Verifier<br/>Requests proof"]
    Status["Status List<br/>Revocation / suspension"]
    Trust["Trust Layer<br/>Federation / EUDIW"]
    Profile["Assurance Profile<br/>HAIP"]
    Agent["Agent Runtime<br/>Preview Agent Trust"]
    Tool["Tool / API<br/>Verifies capability"]

    Issuer -->|"OID4VCI<br/>Issue"| Wallet
    Wallet -->|"OID4VP / DC API<br/>Present"| Verifier
    Verifier -->|"Check"| Status
    Verifier -->|"Resolve"| Trust
    Verifier -->|"Validate"| Profile
    Agent -->|"Capability SD-JWT"| Tool
```

Each concept page in this documentation focuses on one part of that lifecycle. If you are new to digital credentials, read the concept pages in order before diving into code.

---

## Who this is for

| You Are                                     | Start Here                                                                    | Goal                                                      |
| ------------------------------------------- | ----------------------------------------------------------------------------- | --------------------------------------------------------- |
| **Decision Maker** evaluating adoption      | [Capability Matrix](project/capabilities.md)                                  | Understand ecosystem coverage and roadmap                 |
| **Architect** designing a credential system | [Ecosystem Architecture](concepts/ecosystem-architecture.md)                  | Design issuer, verifier, wallet, and trust infrastructure |
| **Developer** building an integration       | [15-Minute Quickstart](getting-started/quickstart.md)                         | Issue, present, and verify your first SD-JWT              |
| **Security Engineer** reviewing the stack   | [HAIP Profile Validation](concepts/haip.md)                                   | Validate cryptographic and policy controls                |
| **Operations** preparing for production     | [Deployment Patterns](concepts/ecosystem-architecture.md#deployment-patterns) | Plan infrastructure and key management                    |

---

## Choose Your Path

### I need core SD-JWT

- [15-Minute Quickstart](getting-started/quickstart.md)
- [SD-JWT](concepts/sd-jwt.md)
- [Core Package README](../src/SdJwt.Net/README.md)

### I am building issuer, verifier, or wallet infrastructure

- [Ecosystem Architecture](concepts/ecosystem-architecture.md)
- [OpenID4VCI](concepts/openid4vci.md)
- [OpenID4VP](concepts/openid4vp.md)
- [Presentation Exchange](concepts/presentation-exchange.md)
- [mdoc](concepts/mdoc.md)
- [HAIP](concepts/haip.md)
- [EUDIW / ARF Reference Infrastructure](concepts/eudiw.md)

### I am securing AI agents or enterprise tool calls

- [Agent Trust Profile](concepts/agent-trust-profile.md)
- [Agent Trust Kits](concepts/agent-trust-kits.md)
- [Agent Trust Integration Guide](guides/agent-trust-integration.md)
- [MCP Trust Demo](examples/agent-trust/mcp-tool-governance-demo.md)

---

## Why SD-JWT .NET?

| Pillar                         | What It Means                                                                                                      |
| ------------------------------ | ------------------------------------------------------------------------------------------------------------------ |
| **Standards-Aligned Coverage** | RFC 9901, OpenID4VCI/VP 1.0, DIF PEX v2.1.1, OpenID Federation 1.1, HAIP 1.0, ISO 18013-5, plus tracked drafts     |
| **Enterprise Security**        | HAIP Final flow/profile validation, algorithm enforcement, constant-time operations, replay prevention, zero-trust |
| **Maturity-Labeled Packages**  | Stable, Spec-Tracking, Profile, Reference, and Preview classifications in [MATURITY.md](../MATURITY.md)            |
| **Full Credential Lifecycle**  | Issuance, presentation, revocation, trust resolution, status checking, wallet storage                              |

---

## Learning path

```mermaid
flowchart LR
    QS[Quickstart<br/>15 min] --> Tutorials[Tutorials<br/>3 weeks]
    Tutorials --> Concepts[Concepts<br/>Architecture]
    Concepts --> Guides[How-To Guides<br/>Task-oriented]
    Guides --> Reference[Reference<br/>Lookup]
    Reference --> UseCases[Use Cases<br/>Industry]
```

### Week 1: Fundamentals

1. [15-Minute Quickstart](getting-started/quickstart.md) - Build Issuer + Wallet + Verifier
2. [Running the Samples](getting-started/running-the-samples.md) - Explore the interactive CLI
3. [SD-JWT](concepts/sd-jwt.md) - How selective disclosure works

### Week 2: Standards & protocols

1. [Beginner → Advanced Tutorials](tutorials/index.md) - 19 hands-on tutorials
2. [Ecosystem Architecture](concepts/ecosystem-architecture.md) - Package map and deployment patterns
3. [OpenID4VCI](concepts/openid4vci.md) + [OpenID4VP](concepts/openid4vp.md) - Issuance and presentation protocols

### Week 3: Production

1. [HAIP Profile Validation](concepts/haip.md) - HAIP Final flows, credential profiles, and policy enforcement
2. [How-To Guides](guides/issuing-credentials.md) - Task-oriented implementation guides
3. [Reference Patterns](reference-patterns/index.md) - Industry reference patterns and trust workflows

---

## Documentation map

| Section                                                      | Purpose                                         | Start With                                                   |
| ------------------------------------------------------------ | ----------------------------------------------- | ------------------------------------------------------------ |
| [`getting-started/`](getting-started/quickstart.md)          | First-run tutorials and environment setup       | [quickstart.md](getting-started/quickstart.md)               |
| [`concepts/`](concepts/index.md)                             | Architecture, design, and protocol explanations | [Concepts Index](concepts/index.md)                          |
| [`tutorials/`](tutorials/index.md)                           | Step-by-step tutorials (beginner → advanced)    | [Tutorials Index](tutorials/index.md)                        |
| [`guides/`](guides/issuing-credentials.md)                   | Task-oriented implementation guides             | [Issuing Credentials](guides/issuing-credentials.md)         |
| [`reference-patterns/`](reference-patterns/index.md)         | Industry reference patterns and trust workflows | [Reference Patterns Index](reference-patterns/index.md)      |
| [`examples/`](examples/index.md)                             | End-to-end integration examples                 | [Examples Index](examples/index.md)                          |
| [`project/`](project/index.md)                               | Capabilities, standards, platform support       | [Project Index](project/index.md)                            |
| [`project/security.md`](project/security.md)                 | Security model and deployment guidance          | [Security Model](project/security.md)                        |
| [`project/platform-support.md`](project/platform-support.md) | Target frameworks, platforms, and benchmarks    | [Platform Support](project/platform-support.md)              |
| [`project/standards-status.md`](project/standards-status.md) | Specification status and package maturity       | [Standards and Maturity Status](project/standards-status.md) |
| [`project/proposals/`](project/proposals/)                   | Design proposals for planned features           | [Proposals Index](project/proposals/)                        |

---

## Ecosystem packages

### Core

| Package                                                         | Specification                | Status        |
| --------------------------------------------------------------- | ---------------------------- | ------------- |
| [`SdJwt.Net`](../src/SdJwt.Net/README.md)                       | RFC 9901 (SD-JWT)            | Stable        |
| [`SdJwt.Net.Vc`](../src/SdJwt.Net.Vc/README.md)                 | SD-JWT VC draft-28           | Spec-Tracking |
| [`SdJwt.Net.StatusList`](../src/SdJwt.Net.StatusList/README.md) | Token Status List, RFC 10100 | Spec-Tracking |
| [`SdJwt.Net.VcDm`](../src/SdJwt.Net.VcDm/README.md)             | W3C VCDM 2.0                 | Stable        |

### Protocols

| Package                                                                             | Specification          | Status        |
| ----------------------------------------------------------------------------------- | ---------------------- | ------------- |
| [`SdJwt.Net.Oid4Vci`](../src/SdJwt.Net.Oid4Vci/README.md)                           | OpenID4VCI 1.0 Final   | Stable        |
| [`SdJwt.Net.Oid4Vp`](../src/SdJwt.Net.Oid4Vp/README.md)                             | OpenID4VP 1.0 + DC API | Stable        |
| [`SdJwt.Net.SiopV2`](../src/SdJwt.Net.SiopV2/README.md)                             | SIOPv2 draft 13        | Spec-Tracking |
| [`SdJwt.Net.PresentationExchange`](../src/SdJwt.Net.PresentationExchange/README.md) | DIF PEX v2.1.1         | Stable        |
| [`SdJwt.Net.OidFederation`](../src/SdJwt.Net.OidFederation/README.md)               | OpenID Federation 1.1  | Stable        |

### Profiles and formats

| Package                                             | Specification   | Status  |
| --------------------------------------------------- | --------------- | ------- |
| [`SdJwt.Net.HAIP`](../src/SdJwt.Net.HAIP/README.md) | HAIP 1.0 Final  | Profile |
| [`SdJwt.Net.Mdoc`](../src/SdJwt.Net.Mdoc/README.md) | ISO 18013-5 mDL | Stable  |

### Reference infrastructure

| Package                                                                         | Purpose                                          | Status    |
| ------------------------------------------------------------------------------- | ------------------------------------------------ | --------- |
| [`SdJwt.Net.Wallet`](../src/SdJwt.Net.Wallet/README.md)                         | Holder-side reference framework                  | Reference |
| [`SdJwt.Net.Eudiw`](../src/SdJwt.Net.Eudiw/README.md)                           | EUDIW / ARF reference helpers                    | Reference |
| [`SdJwt.Net.Oid4Vci.AspNetCore`](../src/SdJwt.Net.Oid4Vci.AspNetCore/README.md) | Issuer reference server (not published as NuGet) | Reference |

### Agent trust

| Package                                                                                     | Purpose                         | Status  |
| ------------------------------------------------------------------------------------------- | ------------------------------- | ------- |
| [`SdJwt.Net.AgentTrust.Core`](../src/SdJwt.Net.AgentTrust.Core/README.md)                   | Capability token mint/verify    | Preview |
| [`SdJwt.Net.AgentTrust.Policy`](../src/SdJwt.Net.AgentTrust.Policy/README.md)               | Rule-based policy engine        | Preview |
| [`SdJwt.Net.AgentTrust.AspNetCore`](../src/SdJwt.Net.AgentTrust.AspNetCore/README.md)       | Inbound verification middleware | Preview |
| [`SdJwt.Net.AgentTrust.Maf`](../src/SdJwt.Net.AgentTrust.Maf/README.md)                     | MAF/MCP outbound propagation    | Preview |
| [`SdJwt.Net.AgentTrust.OpenTelemetry`](../src/SdJwt.Net.AgentTrust.OpenTelemetry/README.md) | Metrics and telemetry receipts  | Preview |
| [`SdJwt.Net.AgentTrust.Policy.Opa`](../src/SdJwt.Net.AgentTrust.Policy.Opa/README.md)       | OPA external policy engine      | Preview |
| [`SdJwt.Net.AgentTrust.Mcp`](../src/SdJwt.Net.AgentTrust.Mcp/README.md)                     | MCP trust interceptor/guard     | Preview |
| [`SdJwt.Net.AgentTrust.A2A`](../src/SdJwt.Net.AgentTrust.A2A/README.md)                     | Agent-to-agent delegation       | Preview |

---

## Enterprise planning

- [Capability Matrix](project/capabilities.md) - Full feature assessment
- [Enterprise Roadmap](project/enterprise-roadmap.md) - Strategic phases and timeline
- [Proposals](project/proposals/) - Design proposals for planned features

---

## Source repository

This documentation is part of the [SD-JWT .NET](https://github.com/openwallet-foundation-labs/sd-jwt-dotnet) open source project, maintained under the [OpenWallet Foundation Labs](https://github.com/openwallet-foundation-labs) umbrella.

- **GitHub**: [openwallet-foundation-labs/sd-jwt-dotnet](https://github.com/openwallet-foundation-labs/sd-jwt-dotnet)
- **Issues**: [GitHub Issues](https://github.com/openwallet-foundation-labs/sd-jwt-dotnet/issues)
- **Discussions**: [GitHub Discussions](https://github.com/openwallet-foundation-labs/sd-jwt-dotnet/discussions)
- **NuGet**: [SdJwt.Net](https://www.nuget.org/packages/SdJwt.Net/)
