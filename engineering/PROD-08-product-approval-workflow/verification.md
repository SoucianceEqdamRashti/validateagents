# PROD-08 verification

The [requirements](requirements.md) and [repository coverage policy](../../coverage-policy.yaml) govern the feature. Use the critical profile for authorization, publication, versioning and atomicity.

## Concurrency and persistence

PostgreSQL owns the product row lock. Staging, decisions and bulk writes hold it through commit. The immediate PUT additionally checks the active version and absence of a submission at its SQL write boundary. A staged change keeps the active ETag. Delete acquires the product lock through its conditional write and invalidates the pending submission in the same transaction. The database enforces at most one pending submission per product. Historical submissions survive deletion.

Approval updates the active representation, decision audit and outbox in one transaction. Rejection changes the decision alone. The dispatcher owns confirmation and recovery as specified in [PROD-04](../PROD-04-reliable-product-update-event-publication/verification.md).

## Formal model

The [literate model](models/product-approval/specification.md), [native verification plan](models/product-approval/verification-plan.json) and [mutation plan](models/product-approval/mutation-plan.json) cover revision, decision, deletion, bulk admission, atomic publication and recoverability. The model abstracts PostgreSQL lock acquisition and the exact HTTP and credential contracts. Test those boundaries against the running API and PostgreSQL.

## Implementation obligations

| Requirements | Observable evidence |
| --- | --- |
| ELIGIBILITY, BULK | Configure coverage by ID, active and proposed names, and a prior submission. Check whole-batch rejection, no pending-product disclosure and uncovered CRUD. |
| SUBMIT, STATUS, REVISE, VISIBILITY | Exercise hidden creation, old active ETags, restart, exact proposal values, resubmission, supersession and later fulfilment. |
| AUTHORIZATION, AUDIT | Check anonymous and legacy admission, reviewer permission, submission ownership, key rotation, stable decisions and redacted correlated logs. |
| REJECT, CONFLICT | Exercise rejection and reason validation, stale decisions and mutually exclusive work in independently orchestrated PostgreSQL schedules. |
| ATOMIC, PUBLICATION | Compare the catalogue, decision and outbox with an independent connection. Exercise failure, replay, confirmation, and recovery of approval-origin events. |

Use the [standard solution verification](../verification/README.md#run-the-standard-checks) and focused PostgreSQL cases with the PROD-08 obligation traits. Use the stock affected-code mutation campaign with the per-host EF cache option when model mapping is in scope. Review killed and surviving mutants against the named critical behaviors.

## Migration and hosted acceptance

Upgrade from `20261210085028_AddProductUpdateRequestTrace` to `20261211132733_AddProductApprovalWorkflow`. The migration adds two product columns and an approval history table. Historical products default to active and preserve their version, and historical outbox rows retain their payload and delivery state. Verify clean startup, nonempty upgrade, and the trusted Azure baseline-to-candidate migration rehearsal.

Enable the approval policy after all serving instances have the compatible binary and consistent operator settings. A predecessor binary ignores approval markers, so after the first proposal is staged use forward repair or a rollback package that implements the workflow. The migration itself can precede application rollout while coverage is disabled.

The current trusted hosted runner verifies the exact candidate's [uncovered CRUD regression](acceptance.json), anonymous challenge, migration and readiness. Approval decisions, identity separation, concurrency and event delivery to a controlled publisher are verified in the candidate's PostgreSQL integration suite. Live delivery still requires a configured external publisher.
