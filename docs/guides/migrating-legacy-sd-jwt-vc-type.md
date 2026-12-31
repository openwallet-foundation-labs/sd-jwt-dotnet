# How to migrate from `vc+sd-jwt` to `dc+sd-jwt`

SD-JWT VC credentials carry a `typ` header. It was `vc+sd-jwt` until November 2024, when it became `dc+sd-jwt` to avoid a conflict with the W3C `vc` media type. Early drafts asked verifiers to accept both for a transition period. That text has been removed, and draft-28 requires `dc+sd-jwt`.

Verifiers in this library now **reject `vc+sd-jwt` by default**. Credentials issued by current versions of `SdJwt.Net.Vc` already use `dc+sd-jwt` and need no change.

## Keep accepting old credentials for now

Turn on the switch for the verifier you use:

| Verifier                                          | Switch                                                                |
| ------------------------------------------------- | --------------------------------------------------------------------- |
| `SdJwtVcVerifier`, compact and JSON               | `new SdJwtVcVerificationPolicy { AcceptLegacyTyp = true }`            |
| `VpTokenValidator`                                | `VpTokenValidationOptions.AcceptLegacySdJwtVcTyp = true`              |
| `SdJwtVcVpFormatValidator`                        | `VpFormatValidationContext.AcceptLegacySdJwtVcTyp = true`             |
| Presentation Exchange (`presentation_definition`) | Add `vc+sd-jwt` to `format`, or set `FormatConstraints.SdJwtVcLegacy` |

`SdJwtVcVerifier` logs a warning each time it accepts an old credential, which shows you which issuers have not migrated. Turn the switch off once the warnings stop.

## Other changes in the same release

| Change                                                                                  | What to do                                                                                              |
| --------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------- |
| JSON-serialized credentials now have their `typ` checked. It was ignored before.        | Make sure issuers set `typ` to `dc+sd-jwt`.                                                             |
| The wallet plugin reports `dc+sd-jwt` as its format ID and media type.                  | Nothing for `InMemoryCredentialStore`, which matches both names. Custom stores should match both names. |
| `PresentationExchangeConstants.Formats.SdJwtVc` and `VerifierMetadata` use `dc+sd-jwt`. | Update code that compares against the literal `vc+sd-jwt`.                                              |
| Metadata is no longer fetched from localhost or private addresses.                      | For local development, set `AllowPrivateHosts` on the resolver options.                                 |
| `X5cIssuerSigningKeyResolver` returns an `ECDsaSecurityKey` for EC certificates.        | Update code that casts the result to `X509SecurityKey`.                                                 |

Agent Trust capability tokens use their own profile and are not affected.
