# Update Product workflow evaluation

## Executive summary

PROD-03 adds authenticated `PUT /api/products/{id}` with an atomic PostgreSQL version check. GET exposes a strong ETag and sends `Cache-Control: no-store`. POST retains its existing contract. The API returns 428 for a missing condition and 412 for a stale version, including a version lost to a competing write. A successful request returns 204 and advances the version even when the submitted values are unchanged. [API contract](../../../README.md) · [Architecture](architecture.md)

The bounded Update Product model passed exhaustive safety, temporal and deadlock checks. All nine isolated model mutations were detected. All 48 final PostgreSQL tests passed. The broad implementation mutation campaign scored 69.41% against the 95% target. The strengthened assertions killed 47/47 runnable mutants in a narrower follow-up. The workflow remains incomplete at its governance gates. The installed validators require policy v2, and the repository has an approved v1 policy. Its contents and thresholds were preserved. [Formal evidence](verification/formal/README.md) · [Application evidence](verification/application-runs.json)

## Baseline versus final implementation

| Measure | Baseline at `d9dfe0c` | Final |
| --- | --- | --- |
| Product operations | Authenticated POST and GET | POST retained, GET adds version and cache headers, authenticated conditional PUT added |
| Unit and PostgreSQL integration cases | 36 passed | 48 passed, 0 failed, 0 skipped |
| Coverlet API line coverage | 457/728, 62.77% | 637/914, 69.69% |
| Coverlet API branch coverage | 109/262, 41.60% | 165/320, 51.56% |
| Requirements | 9 AUTH-owned records | Same 9 AUTH IDs in v2 form and 7 new PROD-03 requirements |
| Formal verification | AUTH TLA+, 22,000 distinct states on rerun | AUTH regression plus PROD-03 Quint, 5,099 distinct states |
| Controlled model mutations | AUTH 13/13 detected on rerun | AUTH 13/13 retained and PROD-03 9/9 detected |
| Implementation mutations | Historical AUTH scoped score 96.875% | Broad 59/85 runnable, 69.41%. Final targeted follow-up 47/47 runnable |

Windows baseline build passed with zero warnings and errors. The 36-case Windows test run passed, while Coverlet could not restore an instrumented DLL held open by concurrent test processes. An isolated Linux copy of the exact baseline commit repeated all 36 tests and produced the coverage denominators above. Coverlet counts are whole-API measurements and include generated migration code. The historical AUTH mutation score applies to its earlier authentication-source campaign. [Application runs](verification/application-runs.json) · [Historical AUTH report](../../verification/README.md)

## Feature organization and shared dependencies

The feature index now registers AUTH-01, PROD-01 Create Product, PROD-02 Get Product and PROD-03 Update Product. The direct dependency from Update Product is PROD-02, which inherits AUTH-01. PROD-01 independently references AUTH-01. All nine inherited IDs resolve to the one AUTH requirements file, including the legacy CREATE and LOOKUP IDs. Adding separate product owners for those IDs would duplicate authority. The installed resolver imports whole feature contracts, so provisioning, rotation, public endpoints and original trace requirements appear in the Update Product view. They continue to use owner-scoped evidence. [Feature index](../../feature-index.json) · [AUTH requirements](../AUTH-01-api-key-authentication/requirements.json) · [Resolved context](resolved/feature-context.json) · [Generated requirements view](resolved/requirements.json)

```mermaid
graph LR
    PROD03["PROD-03 Update Product"] --> PROD02["PROD-02 Get Product"]
    PROD02 --> AUTH01["AUTH-01 API key authentication"]
    PROD01["PROD-01 Create Product"] --> AUTH01
```

The migration moved the AUTH architecture record, model, manifest, and test-design sources and fixtures under AUTH-01. The unversioned requirements record was explicitly migrated into the installed v2 requirements form. The model operators, nine AUTH IDs, existing test obligation IDs, fixture and historical verification records were retained. Active runner, CI, fixture-copy and documentation references now use the feature paths. The current AUTH design source digests were recalculated and the generator reproduced its existing output. Historical verification JSON keeps its original input paths and hashes. The moved architecture record retains historical inputs and is included in the resolved context as provenance. No additional shared authority was needed. [AUTH feature manifest](../AUTH-01-api-key-authentication/feature.json) · [AUTH test design](../AUTH-01-api-key-authentication/test-design/README.md) · [Historical records](../../verification/README.md)

## Agent orchestration

| Specialist | Work and skills or tooling used | Result |
| --- | --- | --- |
| Requirements | EARS contract, AUTH v2 migration guidance, acceptance review. Requirements-engineering validator | Ready before implementation. Closeout verified all seven locally and withheld release acceptance. |
| Architect | Read-only contract and architecture. Feature-context validation, PostgreSQL and EF write boundary review | Ready. Defined the numeric row version, scoped ETag, CAS, and database barrier |
| Formal modeler | Quint and literate extraction, TLC, model mutations, trace export, formal governance preflights | Bounded checks passed. Policy-aware checker and aggregate records blocked |
| Test design | Model-based test design, installed combination engine, trace replay and coverage validators | 88 obligations, schema and exact hashes checked. Policy-aware design and replay gates blocked |
| .NET tester | Code-testing and test-running guidance, PostgreSQL barriers, FsCheck and obligation mapping | Executable RED/GREEN and test mapping. Fixed HttpClient header canonicalization in the raw-header fixture |
| .NET coder | Minimal API and EF implementation, migration scaffold, focused validation | Implemented PUT and additive GET changes. Applied the independent cache finding |
| .NET security tester | Independent defensive review, inherited auth and CAS checks, context and evidence schema validation | Found conditional shared-cache exposure. Correction verified in source and covered by tests |
| CI/CD | Read-only governance compatibility investigation, actionlint, migrated fixture generator and Stryker command validation | No supported v1 policy compatibility switch. Existing CI test workflow path validated locally |

The primary migrated and registered the features, persisted read-only requirements and architecture outputs, resolved the context, validated hashes, ran AUTH and application regressions, ran Stryker, and compiled this evaluation. Governance is independent of readiness decisions from individual specialists.

## Handover efficiency

| Producer → consumer | Artifacts | Validation and result |
| --- | --- | --- |
| Requirements → architect | Authoritative PROD-03 requirements and resolved context | v2 requirements and context passed. Handover validator blocked by policy schema |
| Architect → formal modeler | Architecture and context | Context and interface decisions reviewed. Handover validator blocked |
| Formal modeler → test design | Checker and mutant records, model inventory and race trace | Direct TLC and mutation evidence passed. Installed formal policy and aggregate checks blocked |
| Test design → .NET tester | Plan, design coverage and replay | Schema, hashes, feasible combinations and trace reviewed. Split a duplicate replay ID across the two adapter inputs. Official gate blocked |
| .NET tester → .NET coder | Focused failing test and mapped implementation obligations | Behavioral RED reproduced. Installed mapping validator blocked |
| .NET coder → security tester | Production source, migration and focused GREEN | Reviewed and corrected caching. Handover validator blocked |
| Test and security verification → requirements | Final runtime, mutations, independent security and policy dispositions | Reviewer confirmed seven locally verified requirements, failed broad mutation gate, and blocked official governance |

No policy-aware handover was accepted on first pass or at closeout. The strict acceptance rate is 0 of 7 tracked transitions. Each policy-aware handover is blocked. The repository records usable engineering results where their source or tool output can be checked independently. Rework included AUTH runner path correction, migration of legacy requirements to v2, replay-ID correction, empty/lowercase header fixture corrections, a cache-control correction and a fallback model mutation diagnostic correction. These are distinct from policy-gate retries. [Handover records](handovers/)

## Requirements traceability

`ProductUpdateTests` is the executable class for all PROD-03 rows. The obligation map gives exact method names, linked inherited obligations and row-level matrix IDs. Property intents use each requirement ID followed by `-PI1`. The table reports direct functional evidence separately from policy acceptance. [Executable mappings](verification/obligation-map.json) · [Application evidence](verification/application-runs.json)

| Owner and requirement | Formal property or direct check | Obligation and executable observation | Functional status |
| --- | --- | --- | --- |
| PROD-03 ISOLATION | DeniedIsolation | UPD-AUTH observes uniform challenge before malformed input and no product SQL or durable change | Verified locally |
| PROD-03 VALIDATION | InvalidIsolation | UPD-VALID checks missing, invalid and accepted field boundaries against rows | Verified locally |
| PROD-03 NOTFOUND | Direct HTTP and durable-state check | UPD-MISSING checks 404 with valid authorized body and unchanged row count and sequence | Verified locally |
| PROD-03 VERSION | SingleConsumption | UPD-COMMIT and UPD-MIGRATION check existing and migrated ETags and version consumption | Verified locally |
| PROD-03 PRECONDITION | EligibleAdmission and StatusContract | UPD-TOKEN, UPD-MATRIX, UPD-PROPERTIES check precedence, full field parsing and exact strong matching | Verified locally |
| PROD-03 CONFLICT | StaleProtection and SingleConsumption | UPD-RACE and UPD-REPLAY-CAS check one commit and one conflict after both conditional commands are observed waiting | Verified locally |
| PROD-03 COMMIT | AtomicSnapshot | UPD-COMMIT, UPD-FAILURE and UPD-INDEPENDENT check identity, exact payload, atomic failure, and independent rows | Verified locally |
| AUTH-01 ACCESS and CHALLENGE, inherited | AUTH-I01/I02 and AUTH-I04 | UPD-AUTH plus original AUTH contract, property and matrix tests | Verified locally in the applicable original and PUT scopes |
| AUTH-01 ISOLATION, CREATE, LOOKUP, inherited | AUTH-I03/I05/I06/I07 and AUTH-L01/D01 as applicable | Original AUTH scenarios, POST/GET application checks, and new PUT isolation | Verified locally in the applicable original and PUT scopes |
| AUTH-01 PUBLIC and ROTATION, inherited | Direct HTTP checks, with AUTH-I02 covering allowlist snapshots | Original anonymous operations and restart rotation tests | Verified locally in the applicable original and PUT scopes |
| AUTH-01 PROVISION and TRACE, inherited | Owner-scoped configuration, fixture and hosted evidence | Static configuration and CI inspection, local TLC fixture and scenario checks | Local portions checked. Current hosted execution and operational acceptance are pending |

## Formal verification and model mutations

The literate Quint model explores two bounded actors, two existing rows, one missing route ID, version values 1–3, credential and validity partitions, and classified preconditions. The checksum-backed extraction passed type checking. Exhaustive TLC checks generated 11,796 states with 5,099 distinct, depth 7 and an empty queue. A separate TLC run enabled deadlock detection. Temporal completion assumes weak fairness of continuously enabled work and permits terminal quiescence. It gives no real-time latency bound.

The nine detected mutations cover denied admission, unauthorized durable mutation, invalid data admission, missing precondition acceptance, absent CAS, unchanged version, partial payload, identity corruption and wrong-row mutation. The ordered seven-state replay witness comes from a seeded simulation, separate from exhaustive verification. The model checks the effect of an abstract credential verdict and leaves concrete middleware, header parsing, GET snapshot serialization and Npgsql behavior to integration verification. [Literate model](models/update-product/specification.md) · [Formal dispositions and counterexamples](verification/formal/README.md)

## Test design

The plan contains 79 deterministic obligations, 3 concurrency obligations, 1 property obligation and 5 implementation mutation groups. It maps 16/16 requirements and acceptance criteria, 11/11 safety intents, 10/10 concrete boundaries, 5/5 installed model actions and 9/9 exported counterexamples. The installed combinations engine independently reproduced all 64/64 feasible four-way decision combinations. The exhaustive matrix is small enough to run over real HTTP. Boundary, database failure and version tests supplement that matrix. The policy sets 20,000 successful property iterations for the critical path. The race replay adds an ordered interleaving, and distinct rows add an independence check. These denominators justify the selection within the model and declared API partitions. [Test design](test-design/README.md) · [Coverage measurements](test-design/design-coverage.json) · [Replay mapping](test-design/race-replay.json)

## Implementation verification

The first focused run of the missing-target test received 405 where the new contract requires 404. The first focused GREEN run passed that test and the original OpenAPI check. Raw parsed-header tests were needed because HttpClient dropped an explicit empty field and normalized a lowercase weak-tag prefix. The corrected test passed independently. All 48 tests passed in the final exact Linux run, including the 12 Update Product tests. The tests executed 64/64 decision combinations and 20,000 successful FsCheck 3.6.0 evaluations with seed 48551/17221, shrinking enabled and zero discards. Both same-row writers reached PostgreSQL before release. The ordered replay returned 204 and 412, and only the winner persisted. The independent-row schedule returned 204 twice. The migration and failed-write rollback tests preserved existing row data and identity. The scoped formatter and Git whitespace checks passed. [Application runs](verification/application-runs.json) · [Independent security review](verification/security-review.md)

Stryker.NET 5.2.0 MTP killed 59/85 runnable mutants and reported 26 survivors across the four selected source files (69.41%). Within those files it also marked nine candidates as compiler errors and filtered 17 nested-block candidates without independent dispositions. Keeping them unresolved gives a conservative 59/111 (53.15%). CAS predicate, version increment, and response-outcome mutants were killed. The first focused run killed 39/47 runnable mutants. Tests added from the survivors cover empty and truncated opaque tags, comma/list syntax, duplicate strong matches, legal octet boundaries, and the OpenAPI condition metadata. The final focused run killed 47/47 runnable mutants, including 15 broad survivors. Eleven previously surviving broad candidates were outside that successful focused retest, including descriptions, OpenAPI object initialization and problem details. The broad campaign used the earlier passing tests. The final targeted score measures only its two tests and selected spans. The expensive FsCheck test ran in the final suite and was omitted per mutant. [Implementation mutation evidence](verification/implementation-mutation.json)

## Cross-feature verification

The shared authentication middleware and handler are preserved. AUTH uses native TLA+ as before and supplies the detailed credential decision to the new model as an abstract input. Local AUTH verification regenerated the sixteen approved scenarios byte for byte, detected 13/13 AUTH model mutations, and reproduced 5,776 design cases covering 26,257/26,257 feasible four-way tuples. The integration suite exercises AUTH, existing GET, POST, version and public behavior with real PostgreSQL. The additive EF migration keeps existing rows readable and supplies a default for older writers.

An isolated copy of the repository verified deterministic same-platform resolution, transitive ownership, rejection of duplicate IDs, missing dependencies and cycles, and stale context rejection after modifying an inherited requirement. Installed governance smoke tests separately validate stale evidence under their supported v2 fixture. The current project's official evidence invalidation cannot pass policy admission. Generated files can differ across platforms when PowerShell writes native newlines. Git preserves exact newly generated artifact bytes. Legacy dependencies hashed from platform-specific checkout bytes can still require regeneration. [Application runs](verification/application-runs.json) · [Workflow probes](verification/workflow-probes.json)

## Policy compliance

| Gate | Policy target | Actual |
| --- | --- | --- |
| Project policy validation | Approved project policy and compatible schema | Blocked. Repository v1 approved, installed governance expects v2 sections |
| Formal safety, temporal and deadlock | All applicable properties and deadlock assessment | Direct checks passed. Official aggregation blocked |
| Critical model mutation detection | All critical modeled defects detected | 9/9 detected. Official aggregation blocked |
| Design coverage | 100% requirement, invariant, combination, boundary and transition coverage | Measured targets met. Official design and trace gates blocked |
| Required implementation tests | All pass with real production engine and RED/GREEN where applicable | Passed locally. 48/48 on PostgreSQL 17.12. Behavioral RED and focused GREEN recorded |
| Executed obligations | 100% of applicable obligations with passing evidence | 82/84 mapped obligations have passing execution or local review evidence. Live provisioning and current hosted trace evidence remain pending |
| Critical property evaluation | 20,000 successful and reproducible trials with shrinking | Passed locally. 20,000 successful evaluations, seed 48551/17221, zero discards |
| Implementation mutation | At least 95% for critical scope and detect critical mutants | Failed. Broad 69.41% over runnable candidates and 53.15% with unresolved candidates retained. Focused 47/47 covers a narrower scope |
| Independent security | Required for critical changes | Review completed and cache correction validated against sources. Final PostgreSQL regression checks passed. |
| Hosted or Azure evidence | Scope of original AUTH operational obligations | Pending where current hosted evidence is required |

## Workflow cost and efficiency

The isolated Linux baseline took 1 min 47 s and the final full-suite run took 2 min 57 s. The broad Stryker campaign took 24 min 26 s. The two targeted campaigns took 5 min 4 s and 4 min 25 s. Some runs overlapped. The trace and model computations finished in seconds per checker invocation. The largest elapsed costs were iterative tool compatibility checks, container execution and Stryker. Migration overhead included source/runners relocation, exact hash refresh and AUTH verification. Feature work included requirement and architecture review, bounded model and test design, implementation, local verification and the security correction. Eight specialist roles participated. Requirements was invoked for readiness and closeout. No business decision or deployment approval was requested. Environment escalations were needed for child processes, diagnostic pipes and local Linux tooling. Per-agent token use and exact per-phase start and end times were unavailable.

## Artifact inventory

| Purpose | References |
| --- | --- |
| Feature registration and normative inputs | [Manifest](feature.json) · [Requirements](requirements.json) · [Architecture](architecture.md) |
| Resolver outputs for downstream phases | [Context](resolved/feature-context.json) · [Requirements view](resolved/requirements.json) |
| Formal sources, metadata and reproducible evidence | [Model index](models/model-index.json) · [Model manifest](models/update-product/manifest.json) · [Checker and mutant reports](verification/formal/README.md) |
| Test selection, mapping and verification | [Test plan](test-design/test-plan.json) · [Replay](test-design/race-replay.json) · [Tests](../../../Products.Api.Tests/ProductUpdateTests.cs) · [Run evidence](verification/application-runs.json) |
| Application | [Endpoints](../../../Products.Api/Products/ProductEndpoints.cs) · [Tag parser](../../../Products.Api/Products/ProductPreconditions.cs) · [Migration](../../../Products.Api/Products/Migrations/20261201093601_AddProductVersion.cs) |
| Workflow comparison and handovers | [Machine-readable evaluation](evaluation.json) · [Probes](verification/workflow-probes.json) · [Handovers](handovers/) |
| Migrated or reused AUTH artifacts | [AUTH feature](../AUTH-01-api-key-authentication/feature.json) · [Historic evidence](../../verification/README.md) · [AUTH verification runner](../../../verification/auth-01/README.md) |

The two resolved files serve different consumers. The compatibility view feeds single-document validators, and the context owns provenance. Raw model outputs remain separate from blocked policy-aware records so consumers can distinguish observed behavior from aggregate acceptance.

## Workflow improvement recommendations

| Priority and type | Evidence and effect | Proposed correction |
| --- | --- | --- |
| High, governance | Approved v1 policy loads in requirements checks but blocks formal, design, test mapping and handover gates in installed governance | Provide a reviewed version migration with explicit requester approval and preflight all workflow consumers before starting formal work |
| Medium, dependency tooling | Whole-feature imports carry owner-scoped operational requirements into PUT | Add selective references with explicit owner-scoped acceptance semantics |
| Medium, artifact reproducibility | Native newline changes can invalidate exact hashes, including inherited regression sources | Pin bytes in the resolver and define a portable policy for hashing checked-out dependencies |
| Medium, trace adapter | Multiline TLC mutation states rejected and duplicated replay IDs collide across two valid inputs | Accept multiline TLC records and reconcile identical replay references without dropping obligation identity |
| Medium, test harness | HttpClient changed empty and weak-tag inputs, producing false failures and snapshot reruns | Use raw parsed-header fixtures for lexical tests and standard HTTP messages for ordinary consumer tests |
| Medium, application | An authenticated representation using a custom key header gained an ETag without a cache directive | The implemented GET response sends `no-store`; integration checks include success and missing responses |

## Final assessment

1. **Update Product correctness.** Verified locally for all seven approved requirements, including the controlled same-row race and former-schema migration.
2. **All applicable gates.** Incomplete. Official governance records are blocked and owner-scoped operational evidence is pending.
3. **Specialist delegation.** Completed across eight roles, with requirements readiness and closeout as separate invocations.
4. **Handover validation and efficiency.** Structure and hashes were independently checked. The installed policy-aware validator could not accept any transition.
5. **Discoverability.** Improved. Feature ownership, architecture and dependent artifacts are indexed from one location.
6. **Shared reuse.** AUTH requirements and model were reused by reference. Existing paths remain visible in historical evidence.
7. **Dependency resolution and evidence invalidation.** Same-platform context and isolated negative controls passed. Project aggregate evidence validation remains blocked at policy loading.
8. **Formal defect detection.** All nine planned model faults were detected. They demonstrate the checks against deliberate defects.
9. **Test selection.** Supported by 64/64 feasible four-way tuples, mapped boundaries and independent expected outcomes.
10. **Autonomy.** Completed implementation steps and recoverable retries without a business clarification or external change.
11. **Overhead.** Policy-shape mismatch, legacy path migration, adapter incompatibilities and repeated platform/harness retries.
12. **Readiness for a more complex exercise.** The same toolchain needs policy and evidence compatibility resolved before it can support mandatory acceptance for a larger exercise.
