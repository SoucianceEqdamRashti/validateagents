# Engineering workflow hardening

## Baseline

The PROD-03 exercise supplied the baseline. Its 49m 43s elapsed time included a 24m 26s broad Stryker run. The two measured issues were the repeated test-host/database execution cost and Windows coverage instrumentation locks. The earlier Linux results are observations from that exercise. They do not establish an equivalent new speedup. [PROD-03 evaluation](../../features/PROD-03-update-product/evaluation.md)

The installed governance smoke test passed, while the actual project policy failed schema admission. Existing replay and mapping suites passed without covering the real wrapped TLC state or the plan/replay ID collision. Both failures were independently reproduced. A separate fixture confirmed that registering an unrelated feature invalidated a previously valid context solely through the index hash.

## Changes by workstream

| Workstream | Implemented and validated |
| --- | --- |
| A · Governance | Canonical v2 official version admission, phase preflight, strict v1 conversion into a pending v2 candidate, and separate structure-only handover validation. Scope-aware requirements acceptance consumes validated context and evidence. |
| B · Mutation and execution | Fixed-scope mutation plan, Stryker result intake and strict score accounting, pilot guidance and an exact-byte snapshot utility for isolated Linux or Windows runs. |
| C · Context and reuse | Context v2 resolves ownership and verification responsibilities while retaining the complete requirements view. Added canonical recomputation, impact analysis and explicit evidence reuse checks. |
| D · Adapters and reproducibility | Wrapped TLC states, identical plan/replay obligation reconciliation, canonical context output, HTTP lexical harness guidance, artifact lifecycle guidance and measured-span reporting. |
| Agent alignment | The shared instructions put preflight, scope and measurements with the primary. Specialist instructions point to their role-specific procedures. |

The migration leaves the approved PROD-03 source policy in place. The candidate carries the four original risk profiles and approval is pending. The semantic report identifies every added v2 setting for explicit review. No Product API source was changed in this hardening exercise. [Pending candidate](coverage-policy-v2.candidate.yaml) · [Semantic differences](coverage-policy-migration.json)

## Original findings and disposition

| Finding | Disposition |
| --- | --- |
| Official validators failed with a generic v1 schema error | Corrected and regression-tested. Preflight reports one unsupported policy finding. Official admission remains blocked for the production v1 file until its candidate is approved and promoted. |
| Whole-feature inheritance imported owner operational acceptance into local results | Corrected and regression-tested in explicit opt-in fixtures. Owner-approved scope declarations retain the complete authoritative inventory. Critical or explicitly security-sensitive requirements remain consumer-scoped. |
| Unrelated feature registration invalidated exact context evidence | Corrected and regression-tested for context v2. Legacy v1 retains its original index pin contract. |
| Rehashed edits to derived records could escape freshness checks | Corrected and regression-tested by canonical recomputation. |
| Wrapped TLC mutation counterexample was rejected | Corrected and regression-tested on the actual PROD-03 log. Seven states and six ordered actions were preserved. |
| Same replay ID caused a duplicate mapping failure | Corrected and regression-tested. Matching targets, risk and pinned representation are required. Conflicting semantics are rejected. |
| Compiler and filter dispositions could obscure the actual mutation denominator | Corrected in the new Stryker intake. Candidate inventory, critical obligations and reviewed exclusions are checked. Historical scores retain their original scope. |
| Windows DLL and diagnostic pipe contention | Corrected at the workflow boundary with explicit isolated snapshots and output guidance. Runtime performance depends on the environment. |
| HttpClient normalized explicit empty and weak-tag inputs | Corrected in reusable guidance and parsed-header example. The example distinguishes TestServer's parsed boundary from the real HTTP transport. |
| Property evaluation and repeated PostgreSQL startup dominated parts of mutation runs | Performance guidance selects the cheapest boundary that preserves the property and keeps real integration checks. Production fixture changes and performance claims remain deferred. |
| Incomplete phase timing, artifact inventory and handover efficiency data | Measured overlap utility and reporting guidance added and covered by deterministic tests. Automatic collection across all agent and tool runs remains deferred. |

## Validation and integration

Installed 51 files in the local Codex configuration checkout and verified each installed file against its tested staging bytes. The inventory records 27 additions, 24 modifications, and zero removals. The repository instructions were also updated. All 16 inputs pinned by the previous application verification retained their exact bytes. [Machine-readable results and inventory](results.json)

The approved-v2 integration fixture passed 15 checks. It exercised structure-only handovers, official policy admission, scope separation, and current evidence reuse. Independent suites passed 35 requirements cases, 41 literate specification cases, Quint typechecking, and actual native TLC verification and mutation fixtures. The exercised checks do not establish end-to-end application release acceptance.

## Performance benchmark

The Counter fixture ran five normal tests and one isolated Hedgehog property with 500 successful evaluations and zero discards. Normal tests took 36.531 seconds with build overhead. The warm property run took 2.532 seconds. All four mutation configurations produced the same six kills and one heuristic ignore, including the sentinel kill.

| Stryker 5.2.0 MTP configuration | Elapsed |
| --- | ---: |
| Coverage off, one worker | 40.156 s |
| Coverage off, two workers | 31.984 s |
| Per-test coverage, one worker | 20.610 s |
| Per-test coverage, two workers | 16.203 s |

These are equivalent Counter fixture results. Docker was unreachable for the PostgreSQL startup probe. The previous application benchmark remains separate. [Benchmark measurements](results.json)

## Migration and remaining limits

Review the [migration guide and compatibility matrix](migration-guide.md) before changing any application's approved policy. The installed v2 validators still require an explicit policy approval decision for PROD-03. Recompute the context and authoritative policy pins together after approval. Keep the prior v1 policy and verification evidence tied to their original bytes and scope.

Production-grade measurements of database startup, property boundaries and the broad mutation campaign under optimized runners require equivalent real PostgreSQL scopes. The targeted earlier 47/47 result remains scoped to its follow-up. Hosted CI and live provisioning are outside this workflow hardening run.

The generated v2 requirements view retains every inherited ID for existing single-document consumers. The scoped acceptance check uses the separate responsibility map. Existing test-design consumers can still ask for targets across the complete compatibility view. Cross-platform byte equality was checked for the canonical output contract on Windows. A second PowerShell runtime on Linux remains an open verification item.
