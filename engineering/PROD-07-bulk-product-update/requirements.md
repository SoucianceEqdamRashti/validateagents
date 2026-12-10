# PROD-07 — Bulk product update

Readiness: ready.

Authorized catalogue consumers can replace the name and price of several existing products as one atomic operation. Partial success is outside scope.

## PROD-07-ISOLATION

If credentials fail the inherited authentication check on `PUT /api/products/bulk`, the Products API shall reject the request before protected product access.

- **Risk** critical
- **Acceptance** Return the inherited API-key `401` challenge. Leave all products and events unchanged, including when a request would otherwise fail validation.
**Formal applicability** candidate.

- **PROD-07-ISOLATION-PI1** (safety) A denied request makes no protected product or event changes.

## PROD-07-SHAPE

If a bulk request is malformed, empty, contains duplicate product identifiers, or exceeds the configured limit, the Products API shall reject it before acquiring product locks.

- **Risk** high
- **Acceptance** Return `400`. Accept 1 through `Products:BulkUpdate:MaxProducts` items. The default is 50 and the valid startup configuration range is 1 through 100. For parsed input, report an actionable field or zero-based item index.
- **Request bounds** Product identifiers must be positive. The endpoint returns `413` for bodies over 256 KiB.

## PROD-07-VALIDATION

If a replacement violates the single-product name or price rules, or the expected version is missing or is not one strong entity tag, the Products API shall reject the request.

- **Risk** high
- **Acceptance** Return `400` with the first actionable field or item error for a parsed request. Capture the version from the product GET ETag. Preserve existing replacement and name normalization semantics.
**Formal applicability** candidate.

- **PROD-07-VALIDATION-PI1** (safety) A semantically invalid request changes no durable product or event state.

## PROD-07-NOTFOUND

If any requested product is absent when the bulk transaction observes its locked targets, the Products API shall reject the entire batch.

- **Risk** high
- **Acceptance** Return `404` with the failing item index and product identifier. Concurrent deletion can produce this outcome. The bulk operation never inserts a missing product.
- **Failure selection** After request validation, report the first missing or stale product in request order. Its cause selects `404` or `412`.
**Formal applicability** candidate.

- **PROD-07-NOTFOUND-PI1** (safety) Missing products remain absent following rejection, with no side effects on other targets.

## PROD-07-CONFLICT

If any strong expected version does not match the corresponding locked product, the Products API shall reject the entire batch.

- **Risk** critical
- **Acceptance** Return `412` with the failing item index and product identifier. An overlapping single update, bulk update, or deletion shall not consume the same version twice. Resending a successful request with its original versions shall commit no additional products or events.
**Formal applicability** candidate.

- **PROD-07-CONFLICT-PI1** (safety) Competing successful writes cannot consume the same version. A failed admission changes no durable product or event state.
- **PROD-07-CONFLICT-PI2** (liveness) Under fair processing, competing requests eventually settle.

## PROD-07-COMMIT

When every requested replacement and expected version is admissible, the Products API shall atomically commit the complete set of replacements and one durable update event per updated product before returning success.

- **Risk** critical
- **Acceptance** Return `200` with each product identifier and resulting strong ETag in request order. Increment each version once, including for unchanged replacement values. Products outside the request and historical events stay unchanged.
**Formal applicability** candidate.

- **PROD-07-COMMIT-PI1** (safety) The only new durable effects of a successful bulk operation are the requested version advances and their matching update events.

## PROD-07-ROLLBACK

If a batch is rejected or fails before commit, the Products API shall commit none of that attempt's product changes or events.

- **Risk** critical
- **Acceptance** An independent database connection observes the original values and versions and no events from the failed attempt. No commit-success diagnostic is written. If the commit succeeds but the HTTP response is lost, the original expected versions remain stale on replay.
**Formal applicability** candidate.

- **PROD-07-ROLLBACK-PI1** (safety) Injected pre-commit failures and rejected operations leave no partial product or event effects.

## PROD-07-RECOVERY

While a bulk-origin update event is unconfirmed, it shall retain the existing durable update publication and recovery guarantees.

- **Risk** high
- **Acceptance** A configured test publisher observes the same event identities and payloads across failure, retry and host restart. The dispatcher marks an event published only upon positive confirmation. See the [owning PROD-04 contract](../PROD-04-reliable-product-update-event-publication/requirements.md).

## PROD-07-DIAGNOSTICS

When a bulk update commits or its events are processed, the system shall provide structured diagnostics that correlate the operation and publication attempts.

- **Risk** high
- **Acceptance** The committing request and per-item records carry trace context, product IDs, resulting versions and durable event IDs. Each publication attempt uses its own span and recovers the originating W3C trace context after restart. Diagnostic fields exclude credentials, product payload and sensitive transport errors.

## PROD-07-PERFORMANCE

When measured under comparable conditions, the bulk update shall use less elapsed time than the equivalent sequential individual updates.

- **Risk** medium
- **Acceptance** Across 15 warmed paired measurements of 20 distinct products using the same API and PostgreSQL setup, bulk median elapsed time is at most 80% of the sequential median. Compare equivalent replacements and report the 95th percentile for each path.

## PROD-07-RESPONSIVENESS

While a bulk transaction holds locks on its selected products, the API shall continue serving individual operations on disjoint products.

- **Risk** high
- **Acceptance** A non-overlapping GET and PUT complete while a bulk transaction deliberately remains open. Use a synchronization barrier and independent real-time deadline.

## PROD-07-COMPATIBILITY

The Products API shall preserve the existing creation, retrieval, update, deletion and event-publication contracts.

- **Risk** high
- **Acceptance** Existing CRUD and dispatcher suites pass. Existing product and outbox records survive the additive migration. Trusted hosted preview verifies the existing CRUD path on the exact candidate.

## Dependencies

[AUTH-01](../AUTH-01-api-key-authentication/requirements.md) owns authorization. [PROD-03](../PROD-03-update-product/requirements.md) owns versioning and replacement semantics. [PROD-04](../PROD-04-reliable-product-update-event-publication/requirements.md) owns update publication, retry and recovery. [PROD-05](../PROD-05-delete-product/requirements.md) owns deletion semantics.
