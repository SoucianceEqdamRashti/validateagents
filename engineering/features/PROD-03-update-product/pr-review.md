# PROD-03 shared review

[Requirements](requirements.md) · [Decision](pr-summary.md) · [Archive and local activation](../../verification/verification-architecture-review/migration-review.md)

## Architecture

The Products endpoint group applies the existing API key policy before request binding. PUT targets the route ID and accepts only Name and Price as mutable fields. It validates the same bounds and trims names as POST. PUT also rejects NUL, which PostgreSQL text cannot store. Existing POST behavior is preserved.

GET reads the response fields and version in one query and emits an opaque strong ETag scoped to the product and representation. Its existing JSON body stays the same. Add a non-null bigint version with a database default of 1 so existing rows and new rows created by older writers have a valid initial version.

After binding and validation, PUT looks up the product. A missing row returns 404. For an existing row, an absent If-Match returns 428 and a malformed value or wildcard returns 400. A valid list must contain a case-sensitive strong match for the current ETag. Weak or foreign tags alone and stale tags return 412.

A single SQL UPDATE matches both the route ID and the version observed above. It replaces only Name and Price and increments the version, including for identical payloads. PostgreSQL rechecks the predicate after waiting for a competing writer. One affected row returns 204 and zero returns 412. A successful response carries no ETag because the submitted representation may be normalized. The client can retrieve the current ETag via GET. Database errors leave the row unchanged. A lost response after commit can be resolved with GET.

Test competing writers using a PostgreSQL test trigger and an advisory lock. Hold the first writer until the second waits on the row, then release the first writer and verify the outcome and durable state. Model credential admission abstractly and use the existing AUTH model for the detailed authentication contract. Model the precondition, concurrent writers, and atomic replacement explicitly. HTTP parsing, provider behavior and the migration require direct checks.

## Formal and test design

The [literate Update Product model](models/update-product/specification.md) maps admission, transitions and version races to requirement IDs. Use deterministic PostgreSQL locks and triggers to establish the competing write order and verify the resulting version and durable state. Retain the native Quint model and supplemental TLA+ configurations, plus the abstract mutation definitions. Review declared property and counterexample outcomes from native output.

## Acceptance boundaries

The preserved official local decision met the historical 95% unified threshold. See the summary and archive for covered consumer obligations and separately pending owner and hosted release evidence.

## Engineering refactor

The Update slice owns PUT registration, validation and If-Match parsing. The strong tag algorithm is reused with Get. The post-commit record identifies the product, version, durable event and request trace. The competing-write and rollback regressions continue to observe the real PostgreSQL boundary.

## Mutation verification

| Scope | Required threshold | Actual score | Killed | Survived | Uncovered | Timed out | Critical results | Acceptance |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |
| Historical unified Update Product gate | 95% | 95.00% | 95 | 1 | 0 | 0 credited | All five mandatory mutations detected | Historical local pass. Four unresolved candidates were included in the denominator. |
| Current Update and inherited verification in the [combined review](../PROD-04-reliable-product-update-event-publication/pr-review.md#mutation-verification) | 95% combined | 87.72% combined | 150 | 13 | 8 | 0 | Required CAS mutant 197 detected | Combined gate failed. All 31 scoreable Update endpoint and 42 parser candidates were killed. |

Archived survivor `ProductEndpoints.cs:33`, ID 87, changed response header initialization from conditional to unconditional. The best-supported explanation is potential equivalence for the generated GET 200 response when no previous transformer added headers. A later OpenAPI contributor could lose its metadata. Retain at low priority while this is the only contributor. Revisit when adding another response-header transformer. The four historical unresolved native dispositions remain in the archive and were scored under their original policy.
