# Agent Trust Governance Alignment

> **Level:** Advanced preview extension

## Simple explanation

This page maps Agent Trust capabilities to industry security frameworks and AI governance regulations. These mappings show how the toolkit's controls align with recognized standards; they do not constitute certification or formal compliance.

|                      |                                                                                                                                               |
| -------------------- | --------------------------------------------------------------------------------------------------------------------------------------------- |
| **Audience**         | Security architects, compliance officers, and governance teams evaluating Agent Trust for regulated environments.                             |
| **Purpose**          | Document how Agent Trust controls map to OWASP risk lists, EU AI Act, and NIST AI RMF requirements.                                           |
| **Scope**            | Framework alignment tables and rationale. Out of scope: threat model (see [Agent Trust Profile](agent-trust-profile.md)), integration how-to. |
| **Success criteria** | Reader can reference specific Agent Trust controls when responding to compliance questionnaires or risk assessments.                          |

## OWASP

Only risks that the current packages help to reduce are listed.

| Risk                               | Agent Trust control                                                                                         |
| ---------------------------------- | ----------------------------------------------------------------------------------------------------------- |
| LLM01:2025 Prompt Injection        | Policy is evaluated before a token is minted, so an injected prompt cannot obtain a token for a denied tool |
| LLM06:2025 Excessive Agency        | Each token is limited to one tool, action, audience, and short lifetime                                     |
| ASI02 Tool Misuse and Exploitation | The tool server verifies the token and evaluates policy before the tool runs                                |
| ASI03 Identity and Privilege Abuse | Audience checks, replay prevention, and optional sender constraints limit reuse of a stolen token           |

The LLM entries refer to the [OWASP Top 10 for LLM Applications 2025](https://genai.owasp.org/llm-top-10/). The ASI entries refer to the OWASP Top 10 for Agentic Applications.

## EU AI Act (Regulation 2024/1689)

| Requirement               | Agent Trust Feature                                                                                  |
| ------------------------- | ---------------------------------------------------------------------------------------------------- |
| Art. 14 - Human oversight | Audit receipts with correlation IDs support human review                                             |
| Art. 12 - Record-keeping  | `IReceiptWriter` receives a record per decision. Durable, append-only storage is your responsibility |
| Art. 9 - Risk management  | Policy engine implements allow/deny rules with explicit constraints                                  |
| Art. 15 - Robustness      | Short token lifetimes + replay prevention + request binding reduce attack surface                    |
| Art. 13 - Transparency    | Token claims (`cap`, `ctx`, `delegation`) make agent authority machine-readable                      |

These mappings reflect current understanding of the regulation. The EU AI Act implementing rules are still being finalized; verify applicability with legal counsel for your deployment context.

## NIST AI Risk Management Framework (AI RMF 1.0)

| Function    | Agent Trust Mapping                                                                       |
| ----------- | ----------------------------------------------------------------------------------------- |
| **GOVERN**  | Policy rules are deterministic, testable, and can be kept in version control.             |
| **MAP**     | Capability claims make agent authorities explicit and reviewable.                         |
| **MEASURE** | `TelemetryReceiptWriter` records policy evaluations and denials as OpenTelemetry metrics. |
| **MANAGE**  | OPA policy updates change trust boundaries without code changes.                          |

## Related concepts

- [Agent Trust Profile](agent-trust-profile.md) - capability token model and threat model
- [Agent Trust Kits](agent-trust-kits.md) - package overview and architecture
- [Agent Trust Operations](agent-trust-ops.md) - deployment modes and operational guidance
