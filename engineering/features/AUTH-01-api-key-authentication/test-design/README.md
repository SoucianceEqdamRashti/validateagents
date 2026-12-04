# AUTH-01 test design

The [test plan](test-plan.json) maps approved requirements, bounded model obligations, transitions, and detected model counterexamples to executable or review evidence. The [property specification](properties.json) and [sequences](sequences.json) cover wider input variation, binding order, health, and configuration rotation across hosts.

## Deterministic cases

The seven factors and their constraints come from the [verified model domain](../models/auth-01/domain.json). The generator takes all 592 feasible rows with zero or one parsed header value. For cardinality two, it takes each ordered pair under every target and allowlist, giving 5,184 rows. It alternates the field-name spelling by target, allowlist, and first representative so the selection covers both spellings in every feasible four-factor projection. The projection over the two header values, target, and allowlist requires at least 5,184 cardinality-two rows by itself.

The [coverage report](design-coverage.json) independently enumerates the declared Cartesian product and filters invalid rows using the model constraints. It projects the feasible and selected sets onto all 35 four-factor choices and compares distinct tuples within each projection. This measures design coverage. Passing HTTP execution remains separate.

The [case file](deterministic-cases.json) contains a column list and four groups, one per allowlist. Each group contains strongly typed rows in column order. A batch executes all 1,444 rows with one isolated host and database fixture. The group name and one-based row ordinal are safe diagnostics. Use the [original model projection](../../../../Products.Api.Tests/Shared/Authentication/Fixtures/AUTH-01.json) separately so each of the 16 approved IDs remains individually visible in the CI test report.

From the solution directory, Python 3.10 or newer regenerates or checks the cases and design coverage. The check validates recorded input checksums, allowing canonical LF content when Git changes line endings.

```text
python engineering/features/AUTH-01-api-key-authentication/test-design/generate-auth-cases.py
python engineering/features/AUTH-01-api-key-authentication/test-design/generate-auth-cases.py --check
```

## Runtime boundaries

Use the real ASP.NET Core pipeline and PostgreSQL for application obligations. Deliver values at the TestServer's parsed header boundary, which preserves empty values, repeated values and whitespace. Keep protected command observation scoped to the request and validate it with an authorized lookup. Persisted row and sequence snapshots detect storage changes independently of the command observer. Transport normalization, TLS, and live telemetry destinations are outside those observations.

AUTH-P01 shares 20,000 successful evaluations across the critical access and isolation obligations because each trial exercises both protected routes and checks their responses and effects. Report the seed, shrink behavior and observed counts from actual execution. Report mutation coverage from actual implementation runs and retain any unexplained survivor or unsupported mutation as unresolved.
