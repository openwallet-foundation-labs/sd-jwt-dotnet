# SdJwt.Net.AgentTrust.A2A

Delegated capability tokens for multi-agent workflows. This package does not implement the A2A protocol.

## Features

-   `A2ADelegationIssuer` mints delegated tokens after a policy check and a depth check
-   `AttenuationValidator` checks that a child capability does not exceed its parent
-   `DelegationChainValidator` verifies a single token and a maximum depth. It rejects chains of two or more tokens

## Usage

```csharp
using SdJwt.Net.AgentTrust.A2A;

var check = AttenuationValidator.Validate(parentOptions, childOptions);
if (!check.IsValid)
{
    throw new InvalidOperationException(string.Join(" ", check.Violations));
}

var delegated = await delegationIssuer.DelegateAsync(delegationOptions);
```
