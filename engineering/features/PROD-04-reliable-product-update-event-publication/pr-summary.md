# PROD-04 — Reliable product update publication PR summary

[Requirements](requirements.md) · [Shared review](pr-review.md) · [Outbox model visualization](visualization/review.html)

## Requirements

A winning conditional update commits one durable event with the product change. Rejections and rollback preserve both. Pending events survive outages and restarts, retries reuse event identity and payload, and completion requires positive confirmation. Diagnostics correlate attempts without exposing sensitive data.

## Implementation

The update and event snapshot commit in one PostgreSQL transaction. The outbox worker claims eligible events under fenced leases and retries unconfirmed publication. The persisted EventId joins request and worker records. Producer spans identify product, event and attempt. In-process listeners can identify requests without a hosting Activity by the stable fallback operation name.

## Verification results

| Verification technique | Executed scope/count | Result | Status |
| --- | --- | --- | --- |
| Formal verification | Bounded outbox safety, recovery and liveness model | Verified within the retained bounds. [Formal review](pr-review.md#formal-verification-and-model-based-test-design) | Reused — passed |
| Formal mutation | 10 seeded model defects | All detected by the planned properties. [Formal review](pr-review.md#formal-verification-and-model-based-test-design) | Reused — passed |
| Unit and integration tests | 77 cases, including 17 outbox and 6 request fallback cases | All passed. [Regression TRX](../../../TestResults/v/trace/out/regression/regression.trx) | Passed |
| Property-based tests | Generated credentials and If-Match lists | Both executable oracles passed. Counts overlap the regression. [Regression TRX](../../../TestResults/v/trace/out/regression/regression.trx) | Passed |
| Combinatorial tests | Inherited authentication matrix and four-factor Update interactions | Executed combinations passed. Counts overlap the regression. [Regression TRX](../../../TestResults/v/trace/out/regression/regression.trx) | Passed |
| Concurrency tests | Update races, lease takeover, cancellation and database isolation | Durable state and worker fencing behaved as required. [Regression TRX](../../../TestResults/v/trace/out/regression/regression.trx) | Passed |
| Security tests | Inherited authorization, isolated effects and safe publication diagnostics | Denied requests produced no protected effects. Diagnostics excluded sensitive values. [Regression TRX](../../../TestResults/v/trace/out/regression/regression.trx) | Passed |
| Implementation mutation | 169 scoreable affected candidates with per-host EF cache isolation | 96.45% and required CAS detection. [Native mutation report](../../../TestResults/v/trace/out/affected/native/reports/mutation-report.json) | Passed |

## Mutation results

| Scope | Required threshold | Actual score | Killed | Survived | Uncovered | Timed out | Critical mutation detection |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| Combined affected scope, including inherited behavior | 95% | 96.45% | 163 | 6 | 0 | 0 | Required CAS mutant 200 killed. Fallback name mutant 302 also killed. [Native mutation report](../../../TestResults/v/trace/out/affected/native/reports/mutation-report.json) |

## Surviving mutations

| File and line | Mutation ID | Original code | Mutated code | Likely reason for survival | Priority | Recommendation |
| --- | --- | --- | --- | --- | --- | --- |
| `ProductUpdateDispatcher.cs:40` | 47 | `continue;` | `;` | Unspecified drain cadence. Eventual delivery still holds. | Low | Retain until a measured drain latency is required. |
| `ProductUpdateDispatcher.cs:45` | 51 | `stoppingToken.ThrowIfCancellationRequested();` | `;` | Potentially equivalent termination because the delay also observes cancellation. Shutdown diagnostics can differ. | Low | Retain. Revisit if shutdown diagnostics become a requirement. |
| `ProductUpdateDispatcher.cs:78` | 69 | `stoppingToken.ThrowIfCancellationRequested();` | `;` | Potentially equivalent durable state because settlement receives the canceled token. | Low | Retain while the durable cancellation contract is covered. |
| `Program.cs:17` | 215 | `builder.Services.AddSingleton(TimeProvider.System);` | `;` | Tested hosts and fixtures still resolve a clock. Other host configurations may differ. | Low | Retain explicit clock ownership. |
| `RequestTracing.cs:18` | 307 | `isRemote: true` | `isRemote: false` | Potential equivalence because the code copies trace ID, span ID and flags only. | Low | Retain. Reassess if full parent context starts influencing propagation. |
| `ProductsDbContext.cs:18` | 399 | `outbox.Property(entry => entry.EventId).ValueGeneratedNever();` | `;` | Potential equivalence because the writer supplies a nonempty EventId. | Low | Retain the mapping. Revisit for a writer that omits the ID. |

## Outstanding limitations and risks

The native request parent is not persisted across restarts. EventId still correlates durable work. Live transport acceptance, credential provisioning and hosted CI and trace retention remain pending.

## Acceptance decision

The local regression and affected mutation gates passed. The retained formal and consumer evidence applies within its reviewed bounds. Hosted and external acceptance remain pending.
