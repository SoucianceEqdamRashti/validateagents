# AUTH-01 — Verification

[Requirements](requirements.md)

## Formal models

- [Authentication TLA+ model](models/auth-01/Auth01.tla), [TLC configuration](models/auth-01/Auth01.cfg), and [manifest](models/auth-01/manifest.json).
- [Model mutation definitions](models/auth-01/mutation-plan.json) bind intentional faults to expected TLC diagnostics.

## Invariants

- Only one valid lowercase hexadecimal credential whose digest is allowlisted can authenticate.
- Denied requests receive the same bare API-key challenge before binding or any protected storage access.
- Removing a digest and restarting the host revokes the old key. Key overlap allows rotation between host configurations.

## Requirement traceability

| Requirement | Verification mechanism |
| --- | --- |
| [AUTH-01-ACCESS](requirements.md#auth-01-access), [AUTH-01-CHALLENGE](requirements.md#auth-01-challenge), [AUTH-01-ISOLATION](requirements.md#auth-01-isolation) | TLC admission, challenge, and isolation properties, [generated credentials](../../Products.Api.Tests/PropertyTests/Shared/Authentication/ProductAuthenticationPropertyTests.cs), and [HTTP and PostgreSQL cases](../../Products.Api.Tests/IntegrationTests/Shared/Authentication/ProductAuthenticationContractTests.cs) |
| [AUTH-01-CREATE](requirements.md#auth-01-create), [AUTH-01-LOOKUP](requirements.md#auth-01-lookup) | Model-projected fixtures and the deterministic matrix in [ProductAuthenticationTests](../../Products.Api.Tests/IntegrationTests/Shared/Authentication/ProductAuthenticationTests.cs) |
| [AUTH-01-PUBLIC](requirements.md#auth-01-public), [AUTH-01-ROTATION](requirements.md#auth-01-rotation) | Host and restart scenarios in [ProductAuthenticationContractTests](../../Products.Api.Tests/IntegrationTests/Shared/Authentication/ProductAuthenticationContractTests.cs) |
| [AUTH-01-PROVISION](requirements.md#auth-01-provision) | Source and configuration review plus the [release probe](../../infra/README.md#release-sequence) |
| [AUTH-01-TRACE](requirements.md#auth-01-trace) | TLC fixture comparison, one passing TRX result per approved scenario, and reporting from [Main CI](../../.github/workflows/ci.yml) |

The [test design](models/auth-01/test-plan.json) carries the exact obligation mappings. The generator verifies the approved scenario projection, required four-way interactions, and traceability. The [deterministic cases](../../Products.Api.Tests/Support/Authentication/Fixtures/deterministic-cases.json) and [property configuration](../../Products.Api.Tests/Support/Authentication/Fixtures/properties.json) are execution inputs to the .NET suite.

## Verification commands

From the repository root, use PowerShell 7, .NET, Java 17 or later for TLC, and Linux Docker for the PostgreSQL tests. The first command downloads and verifies the pinned TLC JAR. Use `-UpdateFixture` only for an intentional change to the approved projection.

```powershell
./engineering/AUTH-01-api-key-authentication/models/auth-01/Invoke-Model.ps1
dotnet run --file engineering/AUTH-01-api-key-authentication/models/auth-01/GenerateAuthCases.cs -- --check
./engineering/AUTH-01-api-key-authentication/models/auth-01/Test-ModelMutations.ps1 -TlcJar TestResults/auth-01/tla2tools.jar
dotnet test Products.slnx --filter 'FullyQualifiedName~ProductAuthentication'
```

## Known limitations

The model abstracts digest membership, HTTP transport, and deployment. Keys have no automatic expiry. The test host exercises rotation through restart. Live credential provisioning and retained hosted diagnostics require release evidence.
