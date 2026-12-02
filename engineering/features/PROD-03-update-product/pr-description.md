# Add version-checked product updates

Adds authenticated PUT updates for an existing product. GET provides a strong ETag, and PUT uses the expected version to replace the name and price atomically. A competing write returns 412. The migration initializes product versions.

Feature-local verification passed, including 48 PostgreSQL test rows, 64 four-way cases, both 20,000-evaluation properties, formal verification and replay, independent security review, and the 95/100 mutation gate with all five critical obligations detected.

Review the conditional SQL update, ETag parser and migration. The [PR review](pr-review.md) includes the verification dashboard, historical corrections, and the pending live AUTH and hosted trace obligations. Candidate 136 remains unresolved. The official mutation result is 95/100.
