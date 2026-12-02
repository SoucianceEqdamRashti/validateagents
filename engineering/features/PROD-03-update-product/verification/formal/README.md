# Update Product formal verification

The bounded [Quint model](../../models/update-product/specification.md) passed exhaustive safety and temporal checks. TLC explored 11,796 generated and 5,099 distinct states, reached graph depth 7, and emptied its queue. A separate TLC run enabled deadlock detection against the deterministic translation and explored the same state space without reaching a deadlock. Terminal idle is intentional. The eventual-completion property assumes weak fairness of enabled work in the bounded model. [Safety](safety.log) · [Temporal](temporal.log) · [Deadlock](deadlock.log)

The model checks denied and invalid request isolation, eligible admission, stale-write protection, single use of each row version, and coherent durable snapshots. It also checks rejection status partitions before conditional writes. The exact race response and atomic database effects have direct integration obligations. HTTP parsing, ETag formatting and GET projection, the database migration and the PostgreSQL implementation are outside bounded model verification. The existing [AUTH specification](../../../AUTH-01-api-key-authentication/models/auth-01/Auth01.tla) owns detailed credential behavior. That model's separate regression retains its existing scope.

## Mutation dispositions

| Reviewed edit | Detecting property | Replay observation |
| --- | --- | --- |
| [Admit a denied request](mutations/admit-denied.log) | DeniedIsolation | A denied request reached admission. Observe 401 before binding and no protected SQL. |
| [Write during denial](mutations/write-after-denial.log) | AtomicSnapshot | The row changed without an associated successful commit. Compare before and after snapshots under denial. |
| [Admit an invalid body](mutations/admit-invalid.log) | InvalidIsolation | An invalid request reached admission. Observe 400 and no durable change. |
| [Accept missing If-Match](mutations/accept-missing.log) | EligibleAdmission | An unconditioned request reached admission. Observe 428 and compare row version. |
| [Drop conditional write check](mutations/omit-cas.log) | StaleProtection | Both allowed actors admitted at the same version. Both wrote, although the second observed a newer row at the write boundary. Replay the same barrier and expect one 204, one 412, and only the winner's durable values. |
| [Skip version increment](mutations/skip-increment.log) | AtomicSnapshot | A successful write retained a consumed version. Compare ETags after successful identical-value replacement. |
| [Apply a partial payload](mutations/partial-write.log) | AtomicSnapshot | Version advanced while price retained the old value. Read both fields and version after replacement. |
| [Change identity](mutations/alter-identity.log) | AtomicSnapshot | The row identity diverged from its key. Supply body identity fields and check the route identity and other row. |
| [Write another row](mutations/cross-request-target.log) | AtomicSnapshot | The wrong product changed. Observe target and unrelated row after the operation. |

The counterexamples represent independent model edits to the same passing extraction. They are regressions for deliberate defects and do not establish that the production application contains those defects. [Mutation plan](../../models/update-product/mutation-plan.json) · [Campaign output](mutations/run.json)

## Trace replay

The [seven-state positive ITF witness](race.itf.json) was found by a seeded Quint simulation. It is separate from exhaustive evidence. Actor 2 submits, actor 1 submits, both admit against version 1, actor 1 commits, and actor 2 conflicts. Row 1 changes to the first actor's snapshot and version 2. Row 2 stays unchanged. ITF includes state indices and input values. Transition names are reconstructed from state deltas because the TypeScript evaluator did not emit action labels. Use an HTTP concurrency barrier before the SQL conditional writes, allow the chosen winner to finish, then release the losing request. Treat submit actions as commutative until they reach the admission barriers.

## Governance status

The requirements and feature context dependencies validate against the current context contract. The installed literate validator, checker runner, mutation runner and formal aggregator require the governance policy v2 shape. The project's approved policy lacks the required requirementsQuality, formalModeling, modelBasedTesting, concurrencyTesting and evidence sections. Official formal evidence and the aggregate gate are blocked by schema incompatibility. Raw checker and mutation runs used the exact current inputs and did not revise policy. The first fallback attribution parser recognized named invariants but missed the generic q_inv emitted by Quint for one explicitly selected invariant. The second campaign used that invocation mapping and retained a verified counterexample for each mutant. [Literate preflight](literate-preflight.log) · [Checker preflight](checker-preflight.log) · [Mutation preflight](mutation-preflight.log) · [Aggregate preflight](aggregate-preflight.log)
