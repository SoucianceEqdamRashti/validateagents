# AUTH-01 verification and comparison

The requester approved the coverage policy at the existing thresholds. Hosted Main CI passed all 36 xUnit and 24 Pester cases and reproduced the 22,000-state TLC result. The latest instrumented Stryker run scored 96.875% under the policy against a 95% target. Deployment awaits requester approval. Full mutation acceptance remains scoped to the controls described below. [Quality gates](quality-gates.json) · [Acceptance review](acceptance.json) · [Hosted Main CI](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/46312175123)

| Measure | Original | Refactored |
| --- | ---: | ---: |
| Bounded request inputs | 16 labeled endpoint and credential pairs | 10,960 feasible parsed-header requests |
| Distinct reachable TLC states | 32 | 22,000 |
| TLC safety invariants | 3 | 7 |
| TLC temporal properties | 1 for decision | 1 for completion |
| TLC deadlock assessment | Disabled | Passed |
| Coverage against the current requirement and formal obligation IDs | Unmeasured against the current inventory | All 9 requirements and 9 formal obligations mapped |
| Controlled model mutations detected | No run | 13 of 13 |
| xUnit cases passed | 24, including 16 approved theory cases and 8 other tests | 36, including 16 approved projections, 4 deterministic batches, 1 property test and 15 other tests |
| Approved per-scenario xUnit results | 16 | 16 |
| Additional deterministic HTTP requests | 0 | 5,776 in four allowlist batches |
| Feasible four-way interactions on the refactored domain | 363 of 26,257 when the approved scenarios are projected onto the new factors | 26,257 of 26,257 |
| Successful property evaluations | 0 | 20,000 across 40,000 HTTP requests |
| Implementation candidates detected by independent literal recompilation | 28 of 35 (80.00%) | 34 of 35 (97.14%) |

The model covers two routes, four endpoint and target combinations, four allowlist snapshots, and 685 parsed header representations. Its invariants check admission against an independent accepted-singleton oracle, the denial envelope, progression, and protected reads, rows and identity sequence. The 16 approved scenario tuples regenerate the existing fixture byte for byte. The model starts after ordinary HTTP parsing. TLC establishes properties within those bounds under the modeled weak fairness assumption. [Model and bounds](../models/auth-01/manifest.json) · [TLC and model mutations](model-verification.json) · [HTTP field values](https://www.rfc-editor.org/rfc/rfc9110.html#section-5.5)

The design maps 9 of 9 requirements, 9 of 9 invariant, liveness and deadlock obligations, 8 of 8 transitions, 10 of 10 boundaries and 13 of 13 model counterexamples. All ten runtime obligations passed. AUTH-O11 through AUTH-O13 have local CI script, independent review, and formal evidence. FsCheck replay uses seed `1145655947` and gamma `296144285` with shrinking and zero discards. It recorded 2,080 admitted evaluations and 17,920 denied evaluations across both routes. The tests check the challenge, observe EF commands, and verify PostgreSQL row and sequence effects. [Test design](../test-design/test-plan.json) · [Coverage report](../test-design/design-coverage.json) · [Execution and traceability](test-implementation.json)

The same malformed create body returned 401 before binding when denied. An authenticated Development request returned 500 in the failing run. The explicit Minimal API binding option restores the approved 400 in Development and Production. The focused RED and GREEN runs used ordinary HTTP requests through the real application and PostgreSQL. [Implementation fix](implementation-fix.json) · [ASP.NET Core binding error handling](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/error-handling-api?view=aspnetcore-10.0#customize-bad-request-handling-with-routehandleroptionsthrowonbadrequest)

The Stryker.NET VSTest integration reported false survivors with xUnit v3. Independent recompilation checked every generated edit in the two authentication files against both suites. Eleven edits failed C# compilation and two were equivalent in this configured application, leaving 35 scored candidates. Two focused rechecks verified the repeated-digest and OpenAPI schema regressions. Separate challenge status and body-suppression controls were both detected. The sole scored survivor removes temporary plaintext-buffer clearing, a medium-priority defense-in-depth control that the reviewed handler retains. The score measures authentication source changes. Middleware ordering and database isolation have separate model fault and real HTTP/database evidence. [Implementation mutations](implementation-mutations.json) · [Independent security review](security-review.json) · [Stryker activation issue](https://github.com/stryker-mutator/stryker-net/issues/3920)

The final Release restore, build, test, C# formatting verification, generated-design check, CI workflow lint and Git whitespace check passed locally. The CI summary accepted the executed approved inventory and rejected missing, duplicate, skipped and failed scenario results. On this machine, Ubuntu WSL supplied the Linux Docker engine and .NET SDK 10.0.111. [Reproduction commands](../../verification/auth-01/README.md) · [Gate evidence and hashes](quality-gates.json)

Four additional fail-closed controls were detected in disposable builds. They move a response marker across the operating authorization gate, emit a synthetic command event during a denial, add an authorized read, and roll back an authorized create. The original and placement controls passed. The denied GET and POST cases also passed in the two builds that change admitted storage. Actual protected database operations after denial and real endpoint binding before authorization remain outside direct mutation coverage. The quantitative mutation score retains its original denominator. [Direct boundary checks](boundary-mutations.json)

The final suite contains 36 xUnit cases and 24 Pester cases. The work added nine named xUnit methods and replaced one, yielding eight net methods and 12 net cases. Before the MTP rerun, 128 distinct TRX reports and the hosted Pester log recorded 1,099 executable case runs. Separately, TLC ran 45 times, FsCheck recorded 240,003 original trials, and the deterministic matrix recorded 73,667 requests. Generated requests and property trials are nested in xUnit. [Test counts and run inventory](test-counts.json)

## Instrumented Stryker rerun

Stock Stryker.NET 5.2.0 used the xUnit v3.2.2 Microsoft Testing Platform host in the isolated mutation build. The focused trace confirmed activation and detection of mutants 43 and 44. The full run recorded all 36 hosted xUnit case names for each of 34 runnable mutants. The trace contains 1,224 completed case results with 799 passes, 330 assertion failures, 95 errors, and zero skips. Nine candidates failed instrumented compilation and five were filtered. Their per-mutant execution counts are zero. [Exact per-mutant counts](stryker-mtp-counts.json) · [Run and audit commands](../../verification/auth-01/README.md)

Stryker detected 31 of 34 runnable mutants for a raw score of 91.18%. The policy calculation excludes the two previously reviewed equivalent OpenAPI edits and retains the temporary plaintext-buffer clearing survivor, yielding 31 of 32 or 96.875%. The instrumented and literal-recompilation runs have different executable candidate sets. The full Stryker run and nine recorded focused mutant cases bring the audited ledger to 2,332 case executions. The prior VSTest attempts and unmutated Stryker validation sessions lack per-case traces and remain outside this ledger. [Test counts and run inventory](test-counts.json)
