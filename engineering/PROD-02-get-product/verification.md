# PROD-02 — Verification

[Requirements](requirements.md)

## Formal models

The [AUTH-01 model](../AUTH-01-api-key-authentication/verification.md#formal-models) covers lookup admission. The [PROD-03 model](../PROD-03-update-product/verification.md#formal-models) covers the related version condition.

## Invariants

- An authorized lookup returns the stored representation or `404` for a missing ID.
- A rejected credential prevents the protected read. Lookup leaves product state unchanged.
- A successful read supplies the strong ETag used to condition a subsequent update.

## Requirement traceability

| Requirement | Verification mechanism |
| --- | --- |
| [AUTH-01-LOOKUP](../AUTH-01-api-key-authentication/requirements.md#auth-01-lookup) | [Model-projected authentication cases](../../Products.Api.Tests/IntegrationTests/Shared/Authentication/ProductAuthenticationTests.cs) and [ProductLookupTests](../../Products.Api.Tests/IntegrationTests/Get/ProductLookupTests.cs) |
| [PROD-03-VERSION](../PROD-03-update-product/requirements.md#prod-03-version) | [Update integration tests](../../Products.Api.Tests/IntegrationTests/Update/ProductUpdateTests.cs) and [OpenAPI tests](../../Products.Api.Tests/IntegrationTests/Shared/ProductOpenApiTests.cs) |

## Verification commands

From the repository root with Linux Docker reachable, run `dotnet test Products.slnx --filter 'FullyQualifiedName~ProductLookupTests|FullyQualifiedName~ProductAuthenticationTests|FullyQualifiedName~ProductUpdateTests'`. The [combined affected-code plan](../PROD-04-reliable-product-update-event-publication/verification.md#mutation-scope) covers the shared ETag implementation.

## Known limitations

The bounded models abstract the HTTP stack. The PostgreSQL suite checks the real response and ETag, and the [release runbook](../../infra/README.md#release-sequence) covers hosted acceptance.
