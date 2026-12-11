# PROD-07 verification

The [requirements](requirements.md) and [repository coverage policy](../../coverage-policy.yaml) govern this change. Transaction admission and rollback are critical. PostgreSQL owns row locks and commit, and the inherited dispatcher owns retry and confirmation.

## Boundaries

The authorized bulk endpoint validates request shape before reading catalogue state. It acquires only requested row locks in ascending immutable product-ID order at PostgreSQL read committed. The transaction checks expected ETags against locked rows, then saves tracked product replacements and their outbox records and commits. An overlapping single operation's version check runs at its write boundary. A competing delete that wins before the bulk locks a row makes the target absent. A bulk request never inserts products.

The nullable, bounded W3C trace context follows a committed row into publication. The release retains existing delivery, lease, and confirmation behavior. Changes to live delivery or a new external publisher are outside scope.

## Formal models

Use the [literate transaction model](models/bulk-update/specification.md) for admission, version consumption, rejected operations, atomic writes, and non-resurrection. The [native verification plan](models/bulk-update/verification-plan.json) and [mutation plan](models/bulk-update/mutation-plan.json) define its bounds and execution. [PROD-04](../PROD-04-reliable-product-update-event-publication/verification.md) owns publisher retry and restart properties.

## Invariants

- Authorization and request validation precede protected state changes.
- A transaction consumes each original product version at most once and never recreates a deleted product.
- A successful transaction changes exactly its targeted products and adds one durable event per resulting version.
- A rejected transaction has no durable effects. Competing finite operations eventually settle under the model's fairness assumption.

## Requirement traceability

| Requirement | Required observation |
| --- | --- |
| ISOLATION, SHAPE, VALIDATION | Unauthorized requests challenge before access. Empty, duplicate, malformed and above-limit requests report the cause without effects. Validate strong ETags and existing name and price rules. |
| NOTFOUND, CONFLICT | Absent or stale targets reject the entire batch. Exercise overlapping bulk, single-update and deletion schedules with deterministic database barriers. Replay original expected versions. |
| COMMIT, ROLLBACK | Products and immutable event versions match the committed result. Disjoint products stay unchanged. An injected outbox insertion failure exposes neither partial product changes nor events. |
| RECOVERY, DIAGNOSTICS | A controlled publisher recovers batch events after a transient fault and restart using the original event identity and request trace. |
| RESPONSIVENESS | A disjoint GET and PUT complete while held locks deliberately prevent the bulk transaction from completing. |
| PERFORMANCE | Run the explicit paired benchmark in isolation. Compare warmed medians and p95 on the same host and database, with 15 pairs of 20 equivalent replacements. |
| COMPATIBILITY | Run the inherited CRUD and publication tests and verify migration preserves historical data. Trusted Azure preview uses the existing declarative CRUD regression case. Main CI provides bulk-specific PostgreSQL evidence. |

Use the coverage-policy critical threshold for the affected-code mutation campaign. The PR records exact checks, survivors, critical outcomes and evidence limitations.

## Verification commands

- Use the model's native verification and mutation manifests with the shared TLA+ tooling and pinned checker specified in the plans.
- Run the repository's [standard solution verification](../verification/README.md#run-the-standard-checks) with .NET and PostgreSQL. The `Obligation` trait identifies PROD-07 cases, and the pull request records the frozen native test names and results.
- Set `PRODUCTS_RUN_BULK_BENCHMARK=1` and select `ProductBulkUpdatePerformanceTests` in a dedicated test run.
- Run stock Stryker 5.2.0 with the [affected scope](stryker.json) and the existing per-host EF model cache option. Retain the native report and check the frozen plan with the shared verification governance tools.
- PR CI compares the tested merge commit to the PR base and runs Stryker with `--since` on affected inputs. It records an explicit skip for unrelated changes. If a changed non-C# test-project input would cause Stryker to expand the scope, CI reports the input for diagnosis. The aggregate API check requires fast checks plus a successful mutation campaign or a recorded out-of-scope result.

## Known limitations

The trusted preview runner on main executes the [CRUD compatibility case](acceptance.json) against the exact candidate. Bulk request, rollback and concurrency verification run in Main CI against PostgreSQL. The trusted preview language currently supports one product fixture per case and verifies no bulk request. Publication to an external system requires a configured destination.
