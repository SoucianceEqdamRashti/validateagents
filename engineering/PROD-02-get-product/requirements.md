# PROD-02 — Get Product

## Product outcome

As an API consumer, I want to check whether a product is available and get its current version identifier without downloading its details, so I can decide whether to fetch the product again.

HEAD applies to lookup by integer product ID. GET retains its existing contract. Conditional requests and bulk lookups are outside this scope.

## PROD-02-HEAD-AVAILABLE

When an authorized consumer sends HEAD for an active product, the API shall return HTTP 200.

## PROD-02-HEAD-ETAG

When HEAD returns HTTP 200, the API shall return the same strong ETag as GET for the same committed active version. A pending replacement leaves the active ETag in use. Once the approved replacement becomes active, HEAD returns the new active ETag.

## PROD-02-HEAD-NOTFOUND

When an authorized consumer sends HEAD for a missing, deleted, or pending-only product, the API shall return HTTP 404.

## PROD-02-HEAD-AUTH

When a consumer sends HEAD without valid credentials, the API shall return HTTP 401 regardless of product existence.

## PROD-02-HEAD-EMPTY

When HEAD returns HTTP 200, 401, or 404, the API shall send an empty response body.

## PROD-02-HEAD-READONLY

When a consumer sends HEAD, the API shall preserve the product and its approval state.

## PROD-02-HEAD-NOEVENT

When a consumer sends HEAD, the API shall create no product update event.

## Inherited requirements

- [Authentication and lookup](../AUTH-01-api-key-authentication/requirements.md#auth-01-lookup)
- [Strong version validators](../PROD-03-update-product/requirements.md#prod-03-version)
- [Approval visibility](../PROD-08-product-approval-workflow/requirements.md#prod-08-visibility)
- [Products API contract](../../README.md)
