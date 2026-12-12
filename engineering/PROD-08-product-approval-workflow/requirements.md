# PROD-08 — Product approval workflow

Readiness: ready.

Scope covers backend API decisions, product writes, catalogue visibility and durable publication.

## PROD-08-ELIGIBILITY

When the operator-managed policy covers a product change, the API shall require approval before making it active.

- **Risk** critical.
- **Acceptance** Operators configure existing product IDs and name prefixes. Compare normalized current and proposed names with prefixes using ordinal case-insensitive matching. Once a product enters the workflow, coverage persists through name and policy changes. Evaluate eligibility and guard against concurrent staging at the mutation boundary. Uncovered creates and writes retain immediate activation and existing response contracts.
**Formal applicability** candidate.

- **PROD-08-ELIGIBILITY-PI1** (safety) Covered changes cannot activate through ordinary writes.

## PROD-08-SUBMIT

When a named consumer submits a covered change, the API shall durably record its exact values and submitting identity as a pending revision.

- **Risk** high.
- **Acceptance** Return a reference to the pending revision. Verify its normalized values, identity and pending state after restart. A pending creation reserves an identity without exposing product information through catalogue GET.
**Formal applicability** candidate.

- **PROD-08-SUBMIT-PI1** (safety) A revision identifies immutable proposed values that survive restart.
- **PROD-08-SUBMIT-PI2** (liveness) A stopped service eventually restores access if recovery remains possible.

## PROD-08-STATUS

When a submitter or approver requests an accessible submission, the API shall return its revision, values and current approval state.

- **Risk** high.
- **Acceptance** Exercise pending, approved, rejected, superseded and deletion-invalidated submissions through the status API. Access is limited to the submitting identity and approvers. Status responses use no-store caching.
- **Verification** Direct HTTP and authorization evidence.

## PROD-08-REVISE

When an authorized consumer submits an admissible revision, the API shall require a new decision on the revised submission.

- **Risk** critical.
- **Acceptance** Each product has at most one pending revision. A subsequent covered update or a revision of the latest pending or rejected submission creates a separate review target. Preserve superseded payloads and all completed decisions. Reject attempts to decide a superseded revision.
**Formal applicability** candidate.

- **PROD-08-REVISE-PI1** (safety) Only the latest pending revision can receive a decision.

## PROD-08-AUTHORIZATION

If a caller lacks permission for an approval operation or attempts to approve their own submission, the API shall reject the operation.

- **Risk** critical.
- **Acceptance** Preserve the inherited API-key authentication boundary. A legacy key without a named identity remains usable for uncovered operations. Named identities can submit and only explicitly authorized approvers can decide. Key rotation preserves the submitting identity and self-approval denial. Denied actions leave proposal, product and event state unchanged.
**Formal applicability** candidate.

- **PROD-08-AUTHORIZATION-PI1** (safety) Only an authorized identity distinct from the submitter can approve a revision.

## PROD-08-VISIBILITY

While a covered change remains unapproved, the API shall serve only previously active information through catalogue GET.

- **Risk** critical.
- **Acceptance** Existing products retain their active values and strong ETag during submission, revision and rejection. Covered new products remain hidden until approval. Successful activation exposes the new active values and version.
**Formal applicability** candidate.

- **PROD-08-VISIBILITY-PI1** (safety) Active information reflects successful publication transitions.

## PROD-08-REJECT

When an authorized approver validly rejects a pending revision, the API shall record the rejection and its reason.

- **Risk** high.
- **Acceptance** A valid reason is required. Verify the persisted reason and decision, unchanged catalogue state and absence of an update event. The submitter can revise and resubmit the latest rejected revision.
**Formal applicability** candidate.

- **PROD-08-REJECT-PI1** (safety) Rejection affects only proposal and decision history.

## PROD-08-CONFLICT

If a decision references a stale revision, an invalid transition or a deleted product, the API shall reject it.

- **Risk** critical.
- **Acceptance** At most one concurrent decision succeeds for a given revision. Modification and approval races activate only reviewed values. Deletion of an active product remains immediate under the existing contract and invalidates outstanding pending submissions. If approval commits first, the new active version governs the competing delete precondition.
**Formal applicability** candidate.

- **PROD-08-CONFLICT-PI1** (safety) A revision receives at most one decision.
- **PROD-08-CONFLICT-PI2** (safety) Approval cannot recreate a deleted product.

## PROD-08-ATOMIC

When an approval succeeds, the API shall commit the decision, exact reviewed values and one corresponding durable update event atomically.

- **Risk** critical.
- **Acceptance** Compare the approved revision, active values and outbox payload after commit. Inject a pre-commit failure and verify the prior catalogue state, undecided submission and unchanged outbox. Replaying a completed decision cannot advance the active version or add an event.
**Formal applicability** candidate.

- **PROD-08-ATOMIC-PI1** (safety) Successful activation, decision and event commit together.
- **PROD-08-ATOMIC-PI2** (safety) Failed or repeated approvals commit no additional product or event effects.

## PROD-08-AUDIT

When a decision commits, the API shall durably record the deciding identity and decision timestamp and emit structured, correlated diagnostics.

- **Risk** high.
- **Acceptance** Decision records survive restart and revision. Diagnostics correlate request traces, submission and product identifiers, and the event identifier when present. Credentials, product payload and rejection reason stay out of diagnostics.
- **Verification** Direct persistence and log inspection.

## PROD-08-PUBLICATION

While an approval-origin event remains unconfirmed, it shall retain the existing durable update publication and recovery guarantees.

- **Risk** high.
- **Acceptance** Verify the committed event identity and payload survive failure, retry and restart, with confirmation required for completion. Inherit the [PROD-04 contract](../PROD-04-reliable-product-update-event-publication/requirements.md).
**Formal applicability** candidate.

- **PROD-08-PUBLICATION-PI1** (safety) A committed event remains recoverable until confirmed.

## PROD-08-BULK

If a bulk update includes a covered product, the API shall reject the entire batch.

- **Risk** critical.
- **Acceptance** No item in a rejected batch changes active values, versions, submissions or events. Legacy batches preserve the [PROD-07 contract](../PROD-07-bulk-product-update/requirements.md). A hidden product remains absent from ordinary catalogue operations.
**Formal applicability** candidate.

- **PROD-08-BULK-PI1** (safety) A covered bulk rejection commits no product, proposal or event side effects.

## Dependencies and scope

[AUTH-01](../AUTH-01-api-key-authentication/requirements.md) owns the inherited API-key challenge. [PROD-01](../PROD-01-create-product/requirements.md), [PROD-02](../PROD-02-get-product/requirements.md), [PROD-03](../PROD-03-update-product/requirements.md) and [PROD-05](../PROD-05-delete-product/requirements.md) own the existing write, lookup, versioning and deletion contracts.

Decisions use the backend API. Multi-stage reviews, delegation, automatic decisions and external approval platforms are outside scope. Approval history has no automatic purge in this release. The catalogue has no scheduled price-change operation. Any future scheduled writer must enforce the eligibility rule.
