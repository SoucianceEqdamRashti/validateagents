# PROD-04 — Reliable product update event publication

Readiness recorded at migration: ready.

The statements and acceptance criteria below are the authoritative feature requirements.

## PROD-04-ATOMIC

When an authenticated valid PUT wins the current-version comparison, Products API shall commit the product update and exactly one durable product-updated event atomically.

**EARS pattern** event-driven

**Risk** critical. A committed product version has zero or multiple events

- **System** Products API
- **Actors** Products API caller
- **Preconditions** an authenticated valid PUT wins the current-version comparison
- **Observable outcomes** HTTP 204 and one committed event with a stable ID, product ID, resulting version, normalized name and price
- **Prohibited outcomes** A committed product version has zero or multiple events
- **EARS trigger** an authenticated valid PUT wins the current-version comparison
- **EARS response** commit the product update and exactly one durable product-updated event atomically

### Acceptance criteria

- **PROD-04-AC-01** Given an authenticated valid PUT wins the current-version comparison. When the applicable operation executes. Then HTTP 204 and one committed event with a stable ID, product ID, resulting version, normalized name and price. Evidence: PostgreSQL integration test and review of durable state or diagnostic signals.

**Formal applicability** candidate. Verify the relevant durable state transitions.

- **PROD-04-ATOMIC-PI1** (safety) Each committed update has exactly one durable event with the resulting snapshot

## PROD-04-REJECT

If a PUT fails authentication, request validation, lookup or a version precondition, then Products API shall preserve the product and its event records.

**EARS pattern** unwanted-behavior

**Risk** critical. A rejected request writes a product or event

- **System** Products API
- **Actors** Products API caller
- **Preconditions** a PUT fails authentication, request validation, lookup or a version precondition
- **Observable outcomes** Existing rejection response and identical durable product and outbox state for that request
- **Prohibited outcomes** A rejected request writes a product or event
- **EARS unwantedCondition** a PUT fails authentication, request validation, lookup or a version precondition
- **EARS response** preserve the product and its event records

### Acceptance criteria

- **PROD-04-AC-02** Given a PUT fails authentication, request validation, lookup or a version precondition. When the applicable operation executes. Then Existing rejection response and identical durable product and outbox state for that request. Evidence: PostgreSQL integration test and review of durable state or diagnostic signals.

**Formal applicability** candidate. Verify the relevant durable state transitions.

- **PROD-04-REJECT-PI1** (safety) A rejected request cannot commit a product write or event

## PROD-04-OUTAGE

While the publisher is unavailable, Products API shall accept otherwise valid PUTs and retain their events for processing.

**EARS pattern** state-driven

**Risk** high. Messaging availability gates the PUT or destroys its event

- **System** Products API
- **Actors** Products API caller
- **Preconditions** the publisher is unavailable
- **Observable outcomes** HTTP 204 and an unpublished durable event
- **Prohibited outcomes** Messaging availability gates the PUT or destroys its event
- **EARS state** the publisher is unavailable
- **EARS response** accept otherwise valid PUTs and retain their events for processing

### Acceptance criteria

- **PROD-04-AC-03** Given the publisher is unavailable. When the applicable operation executes. Then HTTP 204 and an unpublished durable event. Evidence: PostgreSQL integration test and review of durable state or diagnostic signals.

**Formal applicability** candidate. Verify the relevant durable state transitions.

- **PROD-04-OUTAGE-PI1** (safety) A committed event remains recoverable during publisher outage

## PROD-04-RECOVERY

When publication remains available and processing can continue, Products API shall eventually publish every pending event.

**EARS pattern** event-driven

**Risk** high. Eligible events remain pending indefinitely under fair processing

- **System** Products API
- **Actors** Event processor
- **Preconditions** publication remains available and processing can continue
- **Observable outcomes** Positive publisher confirmation and durable completion of pending events
- **Prohibited outcomes** Eligible events remain pending indefinitely under fair processing
- **Temporal expectations** Eventual delivery under sustained availability and fair processing
- **EARS trigger** publication remains available and processing can continue
- **EARS response** eventually publish every pending event

### Acceptance criteria

- **PROD-04-AC-04** Given publication remains available and processing can continue. When the applicable operation executes. Then Positive publisher confirmation and durable completion of pending events. Evidence: PostgreSQL integration test and review of durable state or diagnostic signals.

**Formal applicability** candidate. Verify the relevant durable state transitions.

- **PROD-04-RECOVERY-PI1** (liveness) A pending event eventually completes under sustained availability and fair processing

## PROD-04-RETRY

When a failed or uncertain publication attempt is retried, Products API shall reuse the same logical event identity and payload.

**EARS pattern** event-driven

**Risk** high. Retry replaces or alters the logical event

- **System** Products API
- **Actors** Event processor
- **Preconditions** a failed or uncertain publication attempt is retried
- **Observable outcomes** Subsequent attempts carry the same event ID and snapshot
- **Prohibited outcomes** Retry replaces or alters the logical event
- **EARS trigger** a failed or uncertain publication attempt is retried
- **EARS response** reuse the same logical event identity and payload

### Acceptance criteria

- **PROD-04-AC-05** Given a failed or uncertain publication attempt is retried. When the applicable operation executes. Then Subsequent attempts carry the same event ID and snapshot. Evidence: PostgreSQL integration test and review of durable state or diagnostic signals.

**Formal applicability** candidate. Verify the relevant durable state transitions.

- **PROD-04-RETRY-PI1** (safety) Every publication attempt preserves the durable event identity

## PROD-04-RACE

When multiple PUTs compete with the same current product version, Products API shall commit an event only for the winning update.

**EARS pattern** event-driven

**Risk** critical. A losing concurrent update creates an event

- **System** Products API
- **Actors** Products API caller
- **Preconditions** multiple PUTs compete with the same current product version
- **Observable outcomes** One HTTP 204, competing stale requests fail and only the winning snapshot is recorded
- **Prohibited outcomes** A losing concurrent update creates an event
- **EARS trigger** multiple PUTs compete with the same current product version
- **EARS response** commit an event only for the winning update

### Acceptance criteria

- **PROD-04-AC-06** Given multiple PUTs compete with the same current product version. When the applicable operation executes. Then One HTTP 204, competing stale requests fail and only the winning snapshot is recorded. Evidence: PostgreSQL integration test and review of durable state or diagnostic signals.

**Formal applicability** candidate. Verify the relevant durable state transitions.

- **PROD-04-RACE-PI1** (safety) At most one competing update creates a durable event for a product version

## PROD-04-RESTART

When the application restarts with unpublished events, Products API shall make those events eligible for publication without reconstructing them.

**EARS pattern** event-driven

**Risk** high. Restart destroys or permanently strands unpublished events

- **System** Products API
- **Actors** Event processor
- **Preconditions** the application restarts with unpublished events
- **Observable outcomes** A fresh worker publishes the persisted event with its original identity
- **Prohibited outcomes** Restart destroys or permanently strands unpublished events
- **EARS trigger** the application restarts with unpublished events
- **EARS response** make those events eligible for publication without reconstructing them

### Acceptance criteria

- **PROD-04-AC-07** Given the application restarts with unpublished events. When the applicable operation executes. Then A fresh worker publishes the persisted event with its original identity. Evidence: PostgreSQL integration test and review of durable state or diagnostic signals.

**Formal applicability** candidate. Verify the relevant durable state transitions.

- **PROD-04-RESTART-PI1** (safety) Restart cannot erase durable pending events

## PROD-04-PROCESS

While event processors operate concurrently, Products API shall preserve consistent durable event state and complete only positively confirmed publications.

**EARS pattern** state-driven

**Risk** critical. A stale or unconfirmed attempt changes durable completion

- **System** Products API
- **Actors** Event processor
- **Preconditions** event processors operate concurrently
- **Observable outcomes** Concurrent claims, takeover and late results preserve recoverability and published state
- **Prohibited outcomes** A stale or unconfirmed attempt changes durable completion
- **EARS state** event processors operate concurrently
- **EARS response** preserve consistent durable event state and complete only positively confirmed publications

### Acceptance criteria

- **PROD-04-AC-08** Given event processors operate concurrently. When the applicable operation executes. Then Concurrent claims, takeover and late results preserve recoverability and published state. Evidence: PostgreSQL integration test and review of durable state or diagnostic signals.

**Formal applicability** candidate. Verify the relevant durable state transitions.

- **PROD-04-PROCESS-PI1** (safety) Published state requires confirmation and stale attempts cannot alter a current claim

## PROD-04-ROLLBACK

If a persistence failure prevents complete persistence of the product and its event, then Products API shall roll back both changes.

**EARS pattern** unwanted-behavior

**Risk** critical. Only part of the update remains durable

- **System** Products API
- **Actors** Products API caller
- **Preconditions** a persistence failure prevents complete persistence of the product and its event
- **Observable outcomes** A failed attempt leaves the original product and no new event
- **Prohibited outcomes** Only part of the update remains durable
- **EARS unwantedCondition** a persistence failure prevents complete persistence of the product and its event
- **EARS response** roll back both changes

### Acceptance criteria

- **PROD-04-AC-09** Given a persistence failure prevents complete persistence of the product and its event. When the applicable operation executes. Then A failed attempt leaves the original product and no new event. Evidence: PostgreSQL integration test and review of durable state or diagnostic signals.

**Formal applicability** candidate. Verify the relevant durable state transitions.

- **PROD-04-ROLLBACK-PI1** (safety) A failed atomic write leaves neither change committed

## PROD-04-DIAGNOSTICS

When publication is delayed, fails or recovers, Products API shall provide diagnostics that identify affected events and processing state without disclosing sensitive data.

**EARS pattern** event-driven

**Risk** high. Diagnostics disclose credentials or publication payloads

- **System** Products API
- **Actors** Operator
- **Preconditions** publication is delayed, fails or recovers
- **Observable outcomes** Safe structured processing logs and durable timestamps and retry state
- **Prohibited outcomes** Diagnostics disclose credentials or publication payloads
- **EARS trigger** publication is delayed, fails or recovers
- **EARS response** provide diagnostics that identify affected events and processing state without disclosing sensitive data

### Acceptance criteria

- **PROD-04-AC-10** Given publication is delayed, fails or recovers. When the applicable operation executes. Then Safe structured processing logs and durable timestamps and retry state. Evidence: PostgreSQL integration test and review of durable state or diagnostic signals.

**Formal applicability** not-selected. Verify diagnostic content at the application and storage boundaries.


## PROD-04-OPERATION-CORRELATION

When the conditional update commits, Products API shall record the actual persisted event identifier, product identifier, resulting version and request trace in a structured success record. When publication is attempted, retried or completed, Products API shall use that same event identifier to correlate the committed update, downstream payload and event-specific operational records, including after host restart. Each publication attempt has its own native span. Rejected or rolled-back updates produce no commit-success record.

The existing outbox schema and published event contract remain authoritative. Durable continuation of the inbound W3C parent across restart is pending a separately approved persistence decision. The event identifier is the durable join between request and worker traces.

**Formal applicability** not-selected for diagnostic propagation. Use the existing formal properties for rollback and durable event identity, and verify request and worker diagnostics through the PostgreSQL retry and restart tests.

## Original source references

- ../docs/PROD-04.txt (requester story, SHA-256 13861aee416b7bbdeb55a426b4b32a978cf4a96aa41905f94b9ff7f1e496c8e5)

## Dependencies

- [PROD-01](../PROD-01-create-product/requirements.md)
- [PROD-03](../PROD-03-update-product/requirements.md)

## Inherited obligations

- [AUTH-01-ACCESS](../AUTH-01-api-key-authentication/requirements.md#auth-01-access) · consumer. Verify the inherited application contract on the affected product workflow.
- [AUTH-01-CHALLENGE](../AUTH-01-api-key-authentication/requirements.md#auth-01-challenge) · consumer. Verify the inherited application contract on the affected product workflow.
- [AUTH-01-ISOLATION](../AUTH-01-api-key-authentication/requirements.md#auth-01-isolation) · consumer. Verify the inherited application contract on the affected product workflow.
- [AUTH-01-CREATE](../AUTH-01-api-key-authentication/requirements.md#auth-01-create) · consumer. Verify the inherited application contract on the affected product workflow.
- [AUTH-01-LOOKUP](../AUTH-01-api-key-authentication/requirements.md#auth-01-lookup) · consumer. Verify the inherited application contract on the affected product workflow.
- [AUTH-01-PUBLIC](../AUTH-01-api-key-authentication/requirements.md#auth-01-public) · consumer. Verify the inherited application contract on the affected product workflow.
- [AUTH-01-PROVISION](../AUTH-01-api-key-authentication/requirements.md#auth-01-provision) · owner. The authentication owner verifies hosted credential provisioning.
- [AUTH-01-ROTATION](../AUTH-01-api-key-authentication/requirements.md#auth-01-rotation) · consumer. Verify the inherited application contract on the affected product workflow.
- [AUTH-01-TRACE](../AUTH-01-api-key-authentication/requirements.md#auth-01-trace) · system. The release scope verifies hosted trace retention. Local trace checks run with the application regressions.
- [PROD-03-ISOLATION](../PROD-03-update-product/requirements.md#prod-03-isolation) · consumer. Verify the inherited application contract on the affected product workflow.
- [PROD-03-VALIDATION](../PROD-03-update-product/requirements.md#prod-03-validation) · consumer. Verify the inherited application contract on the affected product workflow.
- [PROD-03-NOTFOUND](../PROD-03-update-product/requirements.md#prod-03-notfound) · consumer. Verify the inherited application contract on the affected product workflow.
- [PROD-03-VERSION](../PROD-03-update-product/requirements.md#prod-03-version) · consumer. Verify the inherited application contract on the affected product workflow.
- [PROD-03-PRECONDITION](../PROD-03-update-product/requirements.md#prod-03-precondition) · consumer. Verify the inherited application contract on the affected product workflow.
- [PROD-03-CONFLICT](../PROD-03-update-product/requirements.md#prod-03-conflict) · consumer. Verify the inherited application contract on the affected product workflow.
- [PROD-03-COMMIT](../PROD-03-update-product/requirements.md#prod-03-commit) · consumer. Verify the inherited application contract on the affected product workflow.
