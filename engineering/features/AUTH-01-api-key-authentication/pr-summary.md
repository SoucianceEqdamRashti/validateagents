# AUTH-01 — API-key authentication PR summary

[Requirements](requirements.md) · [Shared review](pr-review.md)

## Requirements

Protect product operations with an allowlisted API key. Denied requests receive the same empty 401 before binding or storage access. Keep health, version and development OpenAPI anonymous. Support key rotation and protect credentials in logs and provisioning.

## Implementation

The shared authentication handler validates key format, compares configured digests in fixed time, and clears the temporary plaintext buffer. The Products route group applies authorization before binding and describes the scheme in OpenAPI. Each host uses a digest snapshot that supports overlap and restart-based revocation.

## Verification results

| Verification technique | Executed scope/count | Result | Status |
| --- | --- | --- | --- |
| Formal verification | Bounded admission, isolation and response completion model, 22,000 distinct states | Model checks passed within the recorded bounds. [Formal result](../../verification/model-verification.json) | Reused — passed |
| Formal mutation | 13 seeded model faults | All detected. [Formal result](../../verification/model-verification.json) | Reused — passed |
| Security and integration tests | 16 scenario cases and 8 authentication contract cases | Challenge, protected effects, rotation and safe logging passed. [Regression TRX](../../../TestResults/v/trace/out/regression/regression.trx) | Passed |
| Property-based tests | Generated parsed headers across create and lookup | Application outcomes and isolation matched the oracle. [Regression TRX](../../../TestResults/v/trace/out/regression/regression.trx) | Passed |
| Combinatorial tests | Four allowlist groups covering 5,776 selected rows | Runtime matrix passed. [Case design](test-design/design-coverage.json) · [Regression TRX](../../../TestResults/v/trace/out/regression/regression.trx) | Passed |
| Implementation mutation | Paired authentication source campaign and combined route-group scope | Both gates passed in their respective scopes. [Authentication evidence](pr-review.md#mutation-verification) · [Native mutation report](../../../TestResults/v/trace/out/affected/native/reports/mutation-report.json) | Reused — passed |

## Mutation results

| Scope | Required threshold | Actual score | Killed | Survived | Uncovered | Timed out | Critical mutation detection |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| Paired authentication source campaign | 95% | 97.14% | 34 | 1 | 0 | 0 | Both controlled challenge regressions detected. [Details](pr-review.md#mutation-verification) |
| Route-group subset of the [Combined PROD-04 gate](../PROD-04-reliable-product-update-event-publication/pr-review.md#fallback-operation-identity-and-parser-follow-up) | 95% combined | 100% subset | 5 | 0 | 0 | 0 | Required CAS detected at combined scope. [Native mutation report](../../../TestResults/v/trace/out/affected/native/reports/mutation-report.json) |

## Surviving mutations

| File and line | Mutation ID | Original code | Mutated code | Likely reason for survival | Priority | Recommendation |
| --- | --- | --- | --- | --- | --- | --- |
| `ApiKeyAuthenticationHandler.cs:26` (measured source) | 40 | `CryptographicOperations.ZeroMemory(keyBytes);` | Statement omitted | The source review confirmed explicit clearing. The passing HTTP cases cannot observe whether the temporary plaintext buffer was cleared. | Medium | Retain and review the explicit clearing control when key handling changes. |

## Outstanding limitations and risks

Live digest provisioning, the operational probe and hosted trace retention still require external evidence.

## Acceptance decision

The local authentication score and recorded critical checks passed in the measured scope. Current route-group regression also passed. Full acceptance remains pending release approval and the live and hosted obligations.
