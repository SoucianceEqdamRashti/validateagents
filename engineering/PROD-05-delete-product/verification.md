# PROD-05 — Verification

## Formal models

- [Literate TLA+ specification](models/product-deletion/specification.md), [native verification plan](models/product-deletion/verification-plan.json), and [model mutation plan](models/product-deletion/mutation-plan.json).
- The model abstracts two versions, overlapping requests, rollback, claims, confirmation, and restart. PostgreSQL tests realize the update-first and delete-first schedules at actual row locks.

## Invariants

- A version can be consumed at most once. A delete and its durable event commit in one transaction.
- A successful delete records the exact removed version and leaves historical update snapshots intact. A rejected or rolled-back delete writes nothing.
- An eligible deletion event keeps its immutable identifier, product, version, and timestamp. Only the current confirmed claim can complete it.
- Under sustained publisher availability and fair processing, committed deletion events eventually complete.

## Requirement traceability

| Requirement | Verification mechanism |
| --- | --- |
| [PROD-05-ISOLATION](requirements.md#prod-05-isolation), [PROD-05-PRECONDITION](requirements.md#prod-05-precondition) | PostgreSQL request matrix and generated rejected requests against real HTTP authentication and storage. |
| [PROD-05-NOTFOUND](requirements.md#prod-05-notfound), [PROD-05-COMMIT](requirements.md#prod-05-commit) | GET and repeat DELETE after commit, durable event payload and timestamp, unrelated product isolation, and model atomicity. |
| [PROD-05-RACE](requirements.md#prod-05-race) | Both PUT/DELETE orders and DELETE/DELETE. Observe two waiting writes in PostgreSQL before releasing the designated winner, then compare responses and both outboxes. |
| [PROD-05-ROLLBACK](requirements.md#prod-05-rollback) | Inject product delete and deletion outbox insert failures. Read both stores through an independent connection. |
| [PROD-05-DELIVERY](requirements.md#prod-05-delivery), [PROD-05-RETRY](requirements.md#prod-05-retry) | Controlled publisher failures, confirmation, and fresh hosts on the same PostgreSQL database. Model checks for eventual delivery and stable retry. |
| [PROD-05-DIAGNOSTICS](requirements.md#prod-05-diagnostics) | Verify safe structured IDs, persisted trace context and fresh attempt spans across restart. |
| [PROD-05-COMPATIBILITY](requirements.md#prod-05-compatibility) | Apply the additive migration over products and pending and confirmed historical update events. Run existing API, dispatcher and architecture tests. |

### Persistence and publication decision

The existing update table requires an update payload, and its unique `(ProductId, ProductVersion)` key belongs to the event that created that version. A deletion records the same version it removes. A dedicated `ProductDeletionOutbox` preserves both records and keeps existing binaries able to read and publish the update table throughout a rolling upgrade. One dispatcher reuses the same PostgreSQL claim, lease, retry and confirmation protocol for both tables. PostgreSQL owns deletion occurrence and retry eligibility. Application cancellation and polling use `TimeProvider`.

The existing publisher interface has a deletion overload. An update-only adapter leaves deletion events pending. The request and publication span correlate through the persisted W3C parent and event identifier. Update event payloads and correlation retain the inherited [PROD-04 behavior](../PROD-04-reliable-product-update-event-publication/requirements.md).

### Coverage design

Assess the scope as critical. Request oracles cover credential shape, product lookup precedence, precondition syntax, and strong match. Generated rejection cases vary credentials and tag forms with a fixed seed and shrinkable parameters. The controlled races add the post-read stale condition that the sequential matrix cannot schedule. Fault injection targets the database write boundaries independently. Dispatch tests observe the durable state and adapter confirmation as separate events. The application suite covers inherited behavior from AUTH-01 and PROD-01 through PROD-04.

## Verification commands

Use the [local verification workflow](../verification/README.md) with the approved [coverage policy](../../coverage-policy.yaml). Execute all API and architecture tests against real PostgreSQL and record native results.

```powershell
python scripts/test-solution.py --results-directory TestResults/v/prod05
```

Use the model's native verification and mutation plans with the existing TLA+ tooling. Run the affected-code Stryker scope with the approved critical threshold, including the inherited dispatcher and update cases. The pull request records campaign scope, native counts, and named critical mutation results.

## Known limitations

- The model uses bounded actors, symbolic timestamps, and fair scheduling. Real HTTP, PostgreSQL, cancellation, and tracing are checked separately.
- Delivery is at least once. Consumers can deduplicate by event identifier and must handle update and deletion messages for the same version arriving in either order. If the HTTP connection ends around commit, the client can observe an unknown outcome.
- Application rollback can retain the additive outbox. The database down migration drops the deletion table and its pending events. Review event preservation before approving a schema rollback.
- External delivery is pending a configured adapter and destination. The combined migration change uses local PostgreSQL verification. Azure preview is deferred under the existing migration safeguards.
