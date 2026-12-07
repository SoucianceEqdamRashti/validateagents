# PROD-01 — Verification

[Requirements](requirements.md)

## Formal models

The [AUTH-01 model](../AUTH-01-api-key-authentication/verification.md#formal-models) covers admission and protected effects. Verify creation, PostgreSQL persistence, and diagnostics with the API suite.

## Invariants

- An accepted create returns the persisted product and a `Location` that resolves to it.
- Authentication or validation rejection leaves product storage unchanged.
- The success record correlates the committed product ID with a request trace and omits credentials and request content.

## Requirement traceability

| Requirement | Verification mechanism |
| --- | --- |
| [AUTH-01-CREATE](../AUTH-01-api-key-authentication/requirements.md#auth-01-create) | [Model-projected authentication cases](../../Products.Api.Tests/IntegrationTests/Shared/Authentication/ProductAuthenticationTests.cs) and [ProductPersistenceTests](../../Products.Api.Tests/IntegrationTests/Add/ProductPersistenceTests.cs) |
| Input validation | [ProductValidationTests](../../Products.Api.Tests/IntegrationTests/Add/ProductValidationTests.cs) |
| [PROD-01-CREATE-DIAGNOSTICS](requirements.md#prod-01-create-diagnostics) | [Creation diagnostics](../../Products.Api.Tests/IntegrationTests/Add/ProductPersistenceTests.cs) and [request fallback cases](../../Products.Api.Tests/IntegrationTests/Shared/Observability/ProductRequestCorrelationTests.cs) |

## Verification commands

From the repository root with Linux Docker reachable, run `dotnet test Products.slnx --filter 'FullyQualifiedName~ProductPersistenceTests|FullyQualifiedName~ProductValidationTests|FullyQualifiedName~ProductRequestCorrelationTests'`. Run the full API suite for inherited authentication. The [combined affected-code plan](../PROD-04-reliable-product-update-event-publication/verification.md#mutation-scope) covers Create mutations.

## Known limitations

Local tests observe the application and PostgreSQL. Hosted trace retention and live provisioning are verified by the [release process](../../infra/README.md#release-sequence).
