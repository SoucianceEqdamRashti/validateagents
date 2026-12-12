# PROD-02 — Verification

[Requirements](requirements.md)

## Formal models

The [AUTH-01 model](../AUTH-01-api-key-authentication/verification.md#formal-models) covers lookup admission. The [PROD-03 model](../PROD-03-update-product/verification.md#formal-models) covers the related version condition. The [PROD-08 model](../PROD-08-product-approval-workflow/verification.md#formal-models) covers activation and visibility. HEAD reads committed state and introduces no new transition.

## Invariants

- An authorized lookup returns the stored representation or `404` for a missing ID.
- A rejected credential prevents the protected read. Lookup leaves product state unchanged.
- A successful read supplies the strong ETag used to condition a subsequent update.

## Requirement traceability

| Requirement | Verification mechanism |
| --- | --- |
| [AUTH-01-LOOKUP](../AUTH-01-api-key-authentication/requirements.md#auth-01-lookup) | [Model-projected authentication cases](../../Products.Api.Tests/IntegrationTests/Shared/Authentication/ProductAuthenticationTests.cs) and [ProductLookupTests](../../Products.Api.Tests/IntegrationTests/Get/ProductLookupTests.cs) |
| [PROD-03-VERSION](../PROD-03-update-product/requirements.md#prod-03-version) | [Update integration tests](../../Products.Api.Tests/IntegrationTests/Update/ProductUpdateTests.cs) and [OpenAPI tests](../../Products.Api.Tests/IntegrationTests/Shared/ProductOpenApiTests.cs) |
| [PROD-02-HEAD-AVAILABLE](requirements.md#prod-02-head-available), [PROD-02-HEAD-NOTFOUND](requirements.md#prod-02-head-notfound), [PROD-02-HEAD-AUTH](requirements.md#prod-02-head-auth), [PROD-02-HEAD-EMPTY](requirements.md#prod-02-head-empty) | [ProductLookupTests](../../Products.Api.Tests/IntegrationTests/Get/ProductLookupTests.cs) and [approval integration cases](../../Products.Api.Tests/IntegrationTests/Approval/ProductApprovalTests.cs) |
| [PROD-02-HEAD-ETAG](requirements.md#prod-02-head-etag), [PROD-02-HEAD-READONLY](requirements.md#prod-02-head-readonly), [PROD-02-HEAD-NOEVENT](requirements.md#prod-02-head-noevent) | [Lookup tests](../../Products.Api.Tests/IntegrationTests/Get/ProductLookupTests.cs) and [approval workflow integration cases](../../Products.Api.Tests/IntegrationTests/Approval/ProductApprovalWorkflowTests.cs) against PostgreSQL |

## Verification commands

From the repository root with Linux Docker reachable, run `dotnet test Products.slnx --filter 'FullyQualifiedName~ProductLookupTests|FullyQualifiedName~ProductApprovalTests|FullyQualifiedName~ProductAuthenticationTests|FullyQualifiedName~ProductUpdateTests'`. The [combined affected-code plan](../PROD-04-reliable-product-update-event-publication/verification.md#verification-commands) covers the shared ETag implementation. Ready PR qualification uses the existing affected-code mutation scope and threshold. The [HEAD smoke case](acceptance.json) exercises status, empty responses, and ETag parity in GitHub Actions Docker verification.

## Known limitations

The bounded models abstract the HTTP stack. The PostgreSQL suite checks the real response and ETag, and the [release runbook](../../infra/README.md#release-sequence) covers hosted acceptance.
