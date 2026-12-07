# PROD-03 — Conditional product update PR summary

[Requirements](requirements.md) · [Shared review](pr-review.md)

## Requirements

An authorized caller may replace a product's name and price using a matching strong ETag. Invalid data, a missing product, and absent or stale preconditions return their specified errors without changing storage. Competing writes at the same version yield one winner.

## Implementation

GET returns an opaque strong ETag for the stored version. PUT validates the request and parses If-Match, then atomically matches the ID and version before replacing the values and incrementing the version. PostgreSQL rechecks the predicate after competing writes.

## Verification results

| Verification technique | Executed scope/count | Result | Status |
| --- | --- | --- | --- |
| Formal verification | Six mapped invariants, deadlock and weak-fair temporal checks, 5,099 distinct states per invariant | Passed within the official model bounds. [Model and evidence](pr-review.md#formal-and-test-design) | Reused — passed |
| Formal mutation | 9 Update model faults | All detected in the official scope. [Model and evidence](pr-review.md#formal-and-test-design) | Reused — passed |
| Unit and integration tests | ETag parser and 12 Update cases | GET validator, PUT HTTP contract, historical schema upgrade and abort behavior passed. | Passed |
| Property-based tests | Generated If-Match lists | Parser and HTTP outcomes matched the semantic oracle. | Passed |
| Combinatorial tests | Four-factor Update interactions | Precedence and storage effects matched the expected outcomes. | Passed |
| Concurrency tests | Same-version competing writes and overlap across different products | Single winner or independent commits as required. | Passed |
| Security tests | Denied malformed PUT and inherited authorization regressions | Denial preceded protected effects. | Passed |
| Implementation mutation | Update endpoint and parser subset of the combined scope | All 73 subset candidates were killed. [Mutation review](pr-review.md#mutation-verification) | Reused — passed |

## Mutation results

| Scope | Required threshold | Actual score | Killed | Survived | Uncovered | Timed out | Critical mutation detection |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| Update endpoint and parser subset of the [Combined PROD-04 gate](../PROD-04-reliable-product-update-event-publication/pr-review.md#mutation-verification) | 95% combined | 100% subset | 73 | 0 | 0 | 0 | Required CAS mutant 200 killed. |

## Surviving mutations

The current Update endpoint and parser subset has no survivors. [Owning PROD-04 assessment](../PROD-04-reliable-product-update-event-publication/pr-summary.md#surviving-mutations)

## Outstanding limitations and risks

Live key provisioning and hosted reporting and trace retention remain owned by AUTH and release. The bounded model does not cover HTTP parsing or database behavior.

## Acceptance decision

The combined local gate passed at 96.45%. Dependency and release acceptance remain pending.
