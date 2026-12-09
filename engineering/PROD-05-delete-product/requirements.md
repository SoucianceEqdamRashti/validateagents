# PROD-05 — Delete a product

Readiness: ready.

Authorized API consumers can remove discontinued products from the catalogue. A durable deletion event lets a configured publisher notify downstream systems.

## PROD-05-ISOLATION

If credentials fail the inherited authentication check on `DELETE /api/products/{id}`, then the Products API shall reject the request before protected product access.

- **Risk** critical
- **Acceptance** Return the inherited `401` API-key challenge. Product and outbox state remain unchanged across target and precondition outcomes.
- **Verification** PostgreSQL integration and independent security review.

## PROD-05-NOTFOUND

If an authorized DELETE initially observes that the target product is absent, then the Products API shall return `404`.

- **Risk** medium
- **Acceptance** Unknown products and repeat DELETE requests return `404` and record no new event. Authorized GET after successful deletion also returns `404`.
- **Verification** HTTP and durable-state integration assertions.

## PROD-05-PRECONDITION

If an authorized DELETE targets an existing product without a valid matching strong `If-Match` precondition, then the Products API shall reject the request without changing durable state.

- **Risk** high
- **Acceptance** An omitted header returns `428`. Malformed conditions and wildcards return `400`. Well-formed weak, stale, or foreign tags without a strong current match return `412`. A valid list containing the exact case-sensitive strong current tag is admissible.
- **Verification** Generated header combinations, PostgreSQL integration and formal version admission.

## PROD-05-RACE

When an admissible DELETE overlaps another DELETE or an update for the same product version, the Products API shall allow at most one operation to consume that version.

- **Risk** critical
- **Acceptance** Exercise both update-first and delete-first schedules. The losing request returns `412` if it observed a matching version before losing at the write. A request whose initial lookup observes absence follows PROD-05-NOTFOUND. Only the successful operation and its event persist.
- **Verification** Deterministic concurrent PostgreSQL schedules and formal mutual exclusion.

**Formal applicability** candidate.

- **PROD-05-RACE-PI1** (safety) A product version is consumed by at most one competing request.

## PROD-05-COMMIT

When an authorized DELETE matches the current product version at the write boundary, the Products API shall atomically remove the product and record exactly one immutable deletion event before returning `204`.

- **Risk** critical
- **Acceptance** The event contains a unique event identifier, product identifier, actual removed version, and UTC deletion timestamp. An existing update event for that product and version remains intact. Other products and their events remain unchanged.
- **Verification** HTTP, committed state observed through an independent connection, and the formal product and event transition.

**Formal applicability** candidate.

- **PROD-05-COMMIT-PI1** (safety) A committed delete removes the product and creates one durable event for the consumed version without changing historical update events.

## PROD-05-ROLLBACK

If a DELETE is rejected or either part of its atomic write fails before commit, then the Products API shall commit neither product removal nor a deletion event for that attempt.

- **Risk** critical
- **Acceptance** Inject a product delete fault and an event insert fault. In each case the original product and version remain visible, the attempt produces no deletion event, and no commit-success diagnostic is written.
- **Verification** PostgreSQL fault injection and formal rollback properties.

**Formal applicability** candidate.

- **PROD-05-ROLLBACK-PI1** (safety) A rejected or rolled-back attempt changes neither the product nor its durable events.

## PROD-05-DELIVERY

While a committed deletion event is unconfirmed, the system shall keep it recoverable. When a configured publisher is available and processing can continue, the system shall publish the event and mark it complete only after positive confirmation.

- **Risk** critical
- **Acceptance** Temporary publisher failure and application restart leave the event available for recovery. A controlled publisher confirms recovery using the same PostgreSQL database across hosts.
- **Verification** PostgreSQL retry and restart tests with a controlled adapter and formal liveness under fair processing and restored availability. Delivery to an external system remains pending.

**Formal applicability** candidate.

- **PROD-05-DELIVERY-PI1** (liveness) A pending event eventually completes under sustained publisher availability and fair processing.
- **PROD-05-DELIVERY-PI2** (safety) A pending event remains recoverable and only a current, positively confirmed attempt may complete it.

## PROD-05-RETRY

When publication of a deletion event is retried, the system shall use its original event identifier and payload.

- **Risk** high
- **Acceptance** Compare attempts before and after transient or uncertain failure and restart. Event identifier, product identifier, deleted version, and timestamp remain unchanged. The inherited delivery contract permits repeat delivery of the same event identity.
- **Verification** Capture adapter attempts and durable state. Formally verify identity across retry and restart transitions.

**Formal applicability** candidate.

- **PROD-05-RETRY-PI1** (safety) Retried publication attempts use the original durable identity and payload.

## PROD-05-DIAGNOSTICS

When a deletion commits or its event is processed, the system shall provide structured diagnostics that correlate the operation and its publication attempts without exposing sensitive data.

- **Risk** high
- **Acceptance** The commit record includes the persisted event identifier, product identifier, deleted version and request trace. The worker starts a fresh span for every attempt and uses the persisted request context and event identifier across restarts. Logs omit credentials, product payloads, and sensitive failure details.
- **Verification** Correlate request logs, worker logs, and attempt spans with the durable record across failure and restart.

## PROD-05-COMPATIBILITY

The Products API shall preserve the existing creation, retrieval, update, authentication and update-event publication contracts when deletion is introduced.

- **Risk** high
- **Acceptance** Upgrade a PostgreSQL database from the previous schema with existing products and both pending and completed update events. Preserve the existing products, versions, event IDs, payloads, and publication state. Verify existing application contracts and publication following the upgrade.
- **Verification** Historical-data migration test, inherited integration regressions, and architecture and governance checks.

## Dependencies

- [AUTH-01](../AUTH-01-api-key-authentication/requirements.md) owns authentication admission, challenge and isolation.
- [PROD-01](../PROD-01-create-product/requirements.md) and [PROD-02](../PROD-02-get-product/requirements.md) own creation and retrieval.
- [PROD-03](../PROD-03-update-product/requirements.md) owns the versioning and precondition contract.
- [PROD-04](../PROD-04-reliable-product-update-event-publication/requirements.md) owns the inherited publication, confirmation, retry and operational correlation contracts.
