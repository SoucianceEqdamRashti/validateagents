# PROD-09 — Idempotent product creation

Readiness: ready.

A catalogue client that loses the response to a create request needs to retry without creating a duplicate product. Today, each valid POST creates a new row. Add an optional `Idempotency-Key` header to `POST /api/products` so clients can identify retries of the same logical create. This feature adds one request option and an additive migration, giving the workflow a real concurrency and recovery problem with a small API surface.

## Contract decisions

- Accept one canonical lowercase UUID v4 in the header. Each client generates a fresh key for a new logical create and retains it for retries. Key equality applies across authorized callers of this endpoint, including during API-key rotation. The key scope is the immediate-create contract of the shared catalogue.
- Compare the trimmed name using case-sensitive ordinal equality and the price by decimal value. JSON property order and decimal scale do not affect equivalence. The submitted request must still pass existing validation before comparison.
- Retain the successful creation receipt for as long as the catalogue data is retained, independently of the product's lifecycle. Each successful keyed create adds one receipt. Expiry and receipt cleanup are outside this proposal.

## PROD-09-AUTH

If authentication fails on a create request, then the Products API shall reject it before any product or receipt access.

- **Risk** critical.
- **Acceptance** The inherited `401` challenge applies to fresh keys, existing keys and invalid headers. Products and receipts show no changes. The response reveals no key state. See [AUTH-01](../AUTH-01-api-key-authentication/requirements.md).
**Formal applicability** candidate.

- **PROD-09-AUTH-PI1** (safety) An unauthorized action cannot observe or change protected state.

## PROD-09-VALIDATE

If an authorized create request supplies an invalid body, an empty or malformed key, or more than one key value, then the Products API shall reject the request before claiming a key.

- **Risk** high.
- **Acceptance** Return `400`. Test noncanonical UUIDs and repeated or comma-separated values. For a valid key with an invalid body, a subsequent valid request using that key can still create. An invalid body with an already committed key also returns `400`.
**Formal applicability** candidate.

- **PROD-09-VALIDATE-PI1** (safety) Rejected input neither claims a key nor creates a product.

## PROD-09-COMMIT

When an authorized valid request uses a key with no committed receipt and wins the claim, the Products API shall atomically commit one new product and its creation receipt before returning success.

- **Risk** critical.
- **Acceptance** Return `201` with the product ID, normalized name, price and `Location` of the product. A receipt records the original result. Equal requests with different keys create independently. The normal create operation's side effects apply once.
**Formal applicability** candidate.

- **PROD-09-COMMIT-PI1** (safety) Each key produces at most one committed creation, and the receipt and creation become durable together.

## PROD-09-APPROVAL

If a validated keyed request has no committed receipt and requires approval under the current policy, then the Products API shall reject keyed creation.

- **Risk** critical.
- **Acceptance** Return `400` to a named caller eligible to submit for approval and preserve the inherited `403` for a caller without a named identity. Neither outcome creates a product, receipt or submission. Unkeyed approval requests retain the [existing approval contract](../PROD-08-product-approval-workflow/requirements.md).
**Formal applicability** candidate.

- **PROD-09-APPROVAL-PI1** (safety) Approval policy excludes a new keyed creation while preserving access to an existing immediate-creation receipt.

## PROD-09-REPLAY

When an authorized valid request matches the normalized input of a committed receipt, the Products API shall return the original creation result.

- **Risk** critical.
- **Acceptance** Return `201` with the original product representation and `Location`, including after process restart, update or deletion of that product. Evaluate the receipt before applying the current approval policy, so a change in policy does not alter replay. Replay creates no product, emits no product event and produces no additional creation-success diagnostic. Following the original `Location` always uses normal GET semantics, including `404` after deletion.
**Formal applicability** candidate.

- **PROD-09-REPLAY-PI1** (safety) Replay refers to the original creation without changing durable catalogue state.

## PROD-09-CONFLICT

If an authorized valid request uses a committed key with a different normalized name or price, then the Products API shall reject the request.

- **Risk** critical.
- **Acceptance** Return `409` with a problem response identifying the key conflict without including the key or original payload. Leave the product and receipt untouched. If two requests eligible for immediate creation race for a new key with different payloads, the committed winner receives `201` and the other receives `409`.
**Formal applicability** candidate.

- **PROD-09-CONFLICT-PI1** (safety) Conflicting input cannot replace a receipt or create another product for its key.

## PROD-09-RECOVERY

If an attempt fails before its transaction commits, then the Products API shall leave no durable product or receipt from that attempt.

- **Risk** critical.
- **Acceptance** An independent database connection sees no product or receipt after an injected pre-commit fault. A new valid attempt can use the key. If the commit succeeds and the HTTP response is lost, a retry returns the committed result according to PROD-09-REPLAY.
**Formal applicability** candidate.

- **PROD-09-RECOVERY-PI1** (safety) Abort makes neither write durable.
- **PROD-09-RECOVERY-PI2** (liveness) Under fair scheduling and eventual database availability, finite competing valid requests settle after the winning attempt commits or aborts.

## PROD-09-COMPATIBILITY

When an authorized client submits a valid create request without an idempotency key, the Products API shall apply the existing creation contract.

- **Risk** high.
- **Acceptance** Two identical unkeyed immediate-create requests return distinct product IDs with `201` and their respective `Location` values. Unkeyed approval behavior remains governed by PROD-08. Historical products remain accessible after applying the additive schema change. Existing create, GET, update, bulk update and delete behavior continues to pass its owning regression tests.
**Formal applicability** not-selected.

Verify HTTP and migration compatibility using the actual database engine.

## PROD-09-DIAGNOSTICS

When a keyed create commits, the Products API shall record the inherited structured product creation diagnostic.

- **Risk** high.
- **Acceptance** Only the committing request records the success diagnostic with its product ID and W3C trace context. Logs and diagnostic fields exclude idempotency keys, credentials and product payloads.
**Formal applicability** not-selected.

Verify structured output at the application boundary. [PROD-01](../PROD-01-create-product/requirements.md)

See the [verification specification](verification.md) for the draft PR checks and the post-merge Azure release verification.
