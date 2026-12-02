# PROD-03 reverification with the hardened workflow

The existing Update Product feature was reverified without production code changes. Two existing tests were strengthened for consumer-visible problem details and OpenAPI metadata. The previous evaluation and verification records remain historical. [Historical evaluation](../evaluation.md)

## Readiness and policy decision

All 51 installed hardening file hashes matched the installation inventory. Installed readiness, feature context, impact, evidence reuse, worktree snapshot, TLC and replay tooling were used against project artifacts. Five specialist roles were invoked for architecture and dependencies, formal verification, mutation and CI, independent security, and requirements closeout. A separate worker reviewed literal mutants. Configuration discovery was recorded separately from invocation.

All 16 exact input pins matched before test changes or policy migration. The existing v2 candidate and approved v1 policy matched the prior migration report. The candidate retains 51 settings and adds 100. The approval request covers the exact reviewed candidate. [Policy comparison and every added setting](policy-review.md) · [Verified initial pins](baseline-inputs.json) · [Installed preflight](preflight.json)

## Application verification

| Measure | Previous exercise | Current exact Linux run |
| --- | ---: | ---: |
| Full PostgreSQL suite | 48 passed | 48 passed |
| Full wall time from TRX | 176.99 s | 74.61 s |
| Focused problem-details and OpenAPI checks | Existing assertions | 2 passed in 8.64 s |
| HTTP property duration | 110.22 s | 33.04 s |
| Successful generated evaluations | 20,000 | 20,000 |
| Four-way matrix | 64/64 | 64/64 |

The isolated snapshot included the intended uncommitted changes and ran both the focused tests and the full suite against the same compiled source. The same-row race produced 204 and 412 after both writes were observed at the PostgreSQL boundary. Different rows both returned 204. The property test retained seed 48551/17221, shrinking, zero discards, and the original HTTP and durable-state guarantees. An intermediate run took 162.72 seconds, with 119.14 seconds in the same property. The timing differences are measured wall times under differing concurrent workloads. They establish no isolated application test speedup. [Final runtime and exact source evidence](runtime-final.json) · [Intermediate run](runtime.json)

Independent security review reconciled all 12 PROD-03 tests against the 48-case TRX and verified the snapshot hashes. Authorization preceded protected SQL, denied requests preserved storage, successful GET retained no-store, and the same-row write race preserved optimistic concurrency. The new assertions check field-specific error guidance, published ETag metadata and the required route and If-Match parameters. The security reviewer also reconciled the final snapshot independently. The additional missing-comma regression was the sole source change across its 28 Product API and test paths. No new authorization or write-integrity defect was found. [Independent security runtime review](security-runtime.json)

## Formal verification and replay

Fresh extraction matched the original generated Quint bytes. Fresh TLC runs repeated 11,796 generated states and 5,099 distinct states, with safety, eventual completion and deadlock checks passing. All nine model mutations were detected. The installed multiline parser processed all nine fresh counterexamples and the original seven-state omitted-CAS counterexample. Native AUTH regression repeated 22,000 distinct states and detected all 13 planned mutations.

The installed replay validator normalized the actual seven-state positive CAS trace in a separate pending-v2 structural rehearsal. The live replay gate refused the v1 project policy. Scratch formatting of the six requirement and six property-intent IDs satisfied the literate validator and preserved the generated Quint source. [Fresh formal runs](formal-runtime.json) · [Parser results](counterexample-parses.json) · [Replay](replay-rehearsal.json) · [Formal migration rehearsal](formal-migration-rehearsal.json)

## Dependency, evidence, and handovers

The v2 scope rehearsal retained all 16 requirement IDs across 14 consumer requirements, one AUTH owner requirement for live provisioning and one system requirement for hosted trace retention. Actual impact checks blocked reuse for changed policy, inherited requirements and undeclared production source. The official reuse check refused v1 admission and the rehearsed v2 candidate invalidated the historical security record's policy pin. Source artifacts remain reusable as inputs and prior outputs retain their original scope.

Of seven historical handovers, five passed structure and freshness checks and two reported the strengthened test source as stale. The new runtime handover passed structure and freshness on its first submission; the official call refused v1. Consumer usability was observed for reviewed runtime and formal artifacts. A workflow-wide first-pass usability rate was not measured. [Scope and reuse checks](scoped-acceptance.md) · [New handover](runtime-handover.json)

## Implementation mutation

The equivalent production benchmark retained the original four-file scope, the original test bytes from the native report, 14 selected tests, four workers, and Stryker.NET 5.2.0 MTP on Linux. Per-test coverage reduced elapsed time from 1,465.778 seconds to 758.096 seconds, an observed reduction of 707.682 seconds or 48.28%. All 111 scoped identities matched and all 59 prior kills remained kills. Candidate 166 changed from survived to no coverage, keeping the denominator contribution and the 69.41% native score. The pilot killed both version-write sentinels through real PostgreSQL concurrency facts. It selected eight of the 14 tests for each sentinel. [Pilot](mutation-pilot.json) · [Equivalent benchmark](mutation-benchmark.json)

Of the 26 previously unresolved candidates, 11 were rejected by independent literal compilation. Fifteen compiled, including three route registration removals that Stryker labeled compiler errors. Four independently executable candidates were initially detected by the PostgreSQL-backed OpenAPI regression. Ten more guards were detected by focused literal runs, including adjacent well-formed tags without the required comma. Candidate 136 timed out without a completed assertion and remains unresolved. These reviews keep native campaign outcomes separate from supplemental execution. [Compiler and first literal execution results](independent-dispositions.json) · [Complete supplemental disposition summary](independent-dispositions-final.json)

The complete strengthened campaign ran in 770.955 seconds. It retained the same 111 candidate identities and scheduled all 85 runnable candidates. Stryker killed 84 and reported one survivor, candidate 87. The native score was 98.82%. An isolated literal comparison of candidate 87 returned a byte-identical complete OpenAPI document in the pristine and mutant PostgreSQL fixtures. The observation is limited to the currently configured pipeline and remains pending independent equivalence disposition. [OpenAPI comparison](openapi-mutant-87.json) Critical CAS comparison and increment variants were again killed through the PostgreSQL race tests.

The policy-formula denominator gives 84/111 or 75.68% with all native unresolved candidates retained. The diagnostic calculation after the 11 independently literal-rejected candidates is 84/100 or 84.00%. Supplemental literal kills remain separate because the installed review contract cannot classify them as native kills, and the historical evidence spans two test revisions. The timeout remains unresolved. [Complete native results](mutation-final.json) · [Installed tooling findings](tooling-findings.md)

## Acceptance and closeout

| Scope | Result |
| --- | --- |
| Feature-local functional | Seven of seven requirements independently verified. All 48 tests passed. All 84 mapped methods ran, with 82 complete local obligations. [Obligation evidence](obligation-execution.json) |
| Feature official | Blocked by v1 policy admission. The runnable-only native percentage does not establish the 95% policy threshold. |
| Cross-feature dependency | Blocked by policy. Live AUTH credential provisioning evidence remains pending in the proposed owner scope. |
| System release | Blocked by policy and pending hosted trace evidence. |

The final runtime handover passed structure and freshness, then the official check refused v1 admission. No explicit v2 approval was received during the run, so the existing policy, feature manifests and authoritative context were preserved. Previous baseline reports were kept. The final regression executions used only local PostgreSQL. [Final runtime handover](runtime-final-handover.json) · [Final independent security review](security-final.json) · [Hardened scope rehearsal](scoped-acceptance.md) · [Current design recheck](design-recheck.json)

## Workflow measurements

The observed window was about 42 minutes from the initial exact input pin record, after document review, to closeout. The previous exercise measured 49m 43s end to end and also included feature delivery. This run included both an equivalent-scope benchmark and a separate strengthened campaign, so the overall workflows have different scope. The comparable measurement is the 48.28% reduction in the exact-input mutation benchmark. Full-suite and property timing varied across repeated runs with the same guarantees.

Seven specialist invocations covered architecture, formal verification, CI/mutation, security and requirements closeout. Two worker invocations handled the separate literal audits. The runtime snapshot tool rejected one concurrent report edit, and the retry froze the correct sources. The report distinguishes first-pass structure and freshness from official approval. A complete first-pass consumer usability rate and exact full-turn elapsed time were unavailable. [Recorded execution spans](measured-spans.json) · [Machine-readable evaluation](evaluation.json)
