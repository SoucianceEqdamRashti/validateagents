# PROD-03 official v2 evaluation

## Final mutation reconciliation

The installed aggregate admitted all eleven independently reviewed compiler exclusions and passed at **95/100 (95.00%)**, meeting the approved **95%** threshold. All five mandatory mutation obligations are detected. The unified ledger retains candidate 87 as a survivor and candidates 74, 80, 91 and 136 as unresolved. [Official aggregate](mutation/campaign-acceptance.json) · [Final mutation ledger](mutation/unified-measurement.json) · [Compiler evidence and review](mutation/compiler-reconciliation/README.md)

The approved policy, frozen production and test inputs, plan, primary and targeted recovery evidence, and successful formal, design, replay, implementation and security evidence passed freshness checks. Six handovers passed the installed readiness validator. This closeout used existing execution evidence and took **68.94 seconds** for the rehash, aggregate and handover validation. The earlier compiler evidence batch took **85.030 seconds**. [Authorization, hashes and timing](mutation/compiler-reconciliation/aggregate-validation.json)

| Acceptance scope | Decision |
| --- | --- |
| Feature-local | **Passed.** All 14 consumer requirements, all five critical mutation obligations and the approved 95% unified threshold are verified. |
| Dependency | **Pending.** AUTH owns live key provisioning, deployment configuration and the operational probe under `AUTH-01-PROVISION`. |
| System release | **Pending.** Release owns hosted checkout reporting and trace retention under `AUTH-01-TRACE`. The outstanding AUTH dependency also remains a release gate. |

The independent requirements reviewer confirmed all three decisions against the installed aggregate and the evidence under each owner. [Reconciliation record](mutation/compiler-reconciliation/result.json) · [Scoped requirements](scoped-requirements-acceptance.json)

The following sections preserve the previous official run and its recorded results.

## Policy and frozen inputs

The requester approved candidate `f693c91c9062316f7f5034dcc41da0f1f526c9bf65911683bee878eda5e3f599`. The installed converter reproduced the expected candidate from the archived v1 bytes and confirmed 51 retained settings and 100 added settings. Activation changed only the two approval fields. The installed policy validator accepted active SHA-256 `12dcf373c854a345802fcb134394a2fd9d8c2d7b273688a50d891e8e6250fe11`. The critical thresholds remain four-way combinations, 20,000 successful property cases, and 95% unified mutation detection. [Approval and activation](policy-activation.json) · [Migration validation](policy-migration-validation.json) · [Exact approved v1 bytes](coverage-policy-v1.approved.yaml)

The starting tree recorded 223 paths against base revision `d9dfe0c8bdcfd3eb86a82d1f21348743a5e1fdb1`. The final application snapshot pins 32 source, test, fixture, solution and SDK files. Production bytes are unchanged. Only `ProductUpdateTests.cs` changed. Its OpenAPI check now explicitly asserts that the expected paths and operation metadata exist. The campaign pins xUnit identity and its isolated build configuration separately. All 14 installed mutation-interoperability files matched their installation receipt. [Starting snapshot](starting-snapshot.json) · [Final application snapshot](final-source-snapshot.json) · [Source delta](source-snapshot-delta.json) · [Installed tools](installed-tools.json)

## Scope and evidence

The regenerated context preserves all 16 authoritative requirements under PROD-03 and AUTH. PROD-03 verifies its seven requirements and seven inherited consumer requirements, including authorization and storage isolation. AUTH retains `AUTH-01-PROVISION` for live credential provisioning and the operational probe. Release retains `AUTH-01-TRACE` for hosted checkout and trace retention. The local AUTH trace fixture remains executable and passed all 16 scenario rows. [Resolved context](../resolved/feature-context.json) · [Feature impact](feature-impact.json) · [Scoped requirement decisions](scoped-requirements-acceptance.json)

The previous requirements, model semantics, test design, mappings and execution configurations supplied authoritative inputs. The installed reuse check rejected the historical formal, model mutation and security records against the active policy hash. The current formal and runtime gates use fresh executions. The current design recalculates coverage from the retained obligations and new formal records, and the fresh CAS trace reproduces the seven historical states. All 88 historical report and verification files checked matched their starting bytes. [Evidence reuse](evidence-reuse.json) · [Previous reverification](../reverification/evaluation.md) · [Original evaluation](../evaluation.md)

## Verified application gates

| Check | Observed result |
| --- | --- |
| Requirements and architecture | The three source and resolved requirements validations passed. Both handovers passed structure and freshness and were accepted as ready. |
| Formal verification | TLC exhausted 11,796 generated and 5,099 distinct states for each of six mapped invariants. Native deadlock, aggregate safety and weak-fair temporal checks passed. The Quint extraction stayed byte-identical. |
| Model mutation | PROD-03 detected 9/9. Local AUTH exhausted 22,000 distinct states, reproduced the checked-in fixture byte for byte and detected 13/13. |
| Test design | 16/16 requirements, 16/16 acceptance criteria, 11/11 invariant intents, 10/10 boundaries, 5/5 transitions, 9/9 counterexample mappings, and 64/64 critical four-way combinations. |
| Build and runtime | Linux .NET SDK 10.0.111 and xUnit v3 3.2.2 MTP. Release build passed with zero warnings and errors. The focused OpenAPI assertion passed. Full PostgreSQL run passed 48/48 in 115.618 seconds by TRX. |
| Properties | The ETag and AUTH HTTP properties each completed 20,000 successful evaluations with zero discards, using seeds 48551/17221 and 1145655947/296144285. |
| Obligations and replay | 84 executable obligations verified locally, including 82 consumer obligations. The MTP row check verified both isolation environments and all 16 AUTH fixture rows. The installed CAS replay execution validator passed. |
| Concurrency and durable state | Same-row writes returned ordered 204 and 412 after both PostgreSQL lock checkpoints. Different rows returned 204 and 204. The tests verified the durable winning payload, row and version predicates, unaffected rows and identity sequence. PostgreSQL rollback and retry assertions passed. |
| Independent security | No new in-scope security defect. Verified authorization before binding and storage, uniform challenges, no denied effects, GET no-store, and atomic PostgreSQL write integrity. The separate `UPD-MUT-AUTH` control failed at the expected authorization assertion and passed the independent evidence check. |

[Formal verification and model mutations](formal/README.md) · [Design validation](design/design-validation-run.json) · [Runtime reconciliation](design/obligation-execution-validation.json) · [Replay execution](design/replay-execution-validation.json) · [Security review](security-review.json) · [Controlled AUTH measurement](controlled-auth/obligation-measurement.json)

## Official mutation result

| Measure | Observed result |
| --- | ---: |
| Scoped candidate parity | 111/111 matched historical source, span, operator and transformation |
| Primary native score | 84/85 runnable, 98.82% |
| Targeted native recoveries | 11 additional detections across two compatible campaigns |
| Supplemental detections | 0 admitted |
| Reviewed compiler-invalid exclusions | 0 admitted |
| Reviewed equivalent exclusions | 0 admitted |
| Executable survivors | 1, candidate 87 |
| Unresolved | 15, including candidate 136 |
| Unified policy-adjusted score | **95/111, 85.59%** |
| Approved critical threshold | **95%** |
| Critical obligations | 5/5 detected, including the separately measured AUTH control |

Stryker emitted all 239 generated rows and the official scorer applied the original four-file scope. Beyond-end-of-file spans retained out-of-scope rows in the JSON report without selecting mutations there. The targeted campaigns credited each recovery once by canonical identity. The 15 unresolved candidates are three historical instrumentation limitations, eleven historical compiler rejections and the parser-loop timeout. An independent reviewer supported candidate 87 equivalence within the frozen OpenAPI pipeline, including the order of operation transformers and the initial response-header state. The official scorer still requires a compatible passing execution pair. The candidate 136 review identified a strict input-consumption bound in the pristine loop and found no deterministic executable observation of that bound at the existing boundary. Its historical watchdog result supplied no completed assertion. [Raw primary and full candidate ledger](mutation/targeted-measurement.json) · [Inventory reconciliation](mutation/inventory-reconciliation.json) · [Native configuration and results](mutation/execution-notes.md) · [Candidate 136](candidate-136-progress.md)

Automatic review interrupted supplemental literal verification and flagged possible cybersecurity risk. The eleven historical compiler rejections were independently cross-checked against the archived exact transformations and Roslyn logs. No current literal assertions or compiler and equivalence exclusions entered the official score. The smallest threshold-closing evidence path is to reconfirm those eleven compiler rejections on the frozen inputs, obtain independent review, and rerun the installed aggregate. The primary evidence remains available under its exact pins. The three exceptional route cases and the equivalence record for 87 still need compatible execution evidence for complete candidate closeout. [Official aggregate](mutation/campaign-acceptance-native-only.json) · [Mutation evaluation](mutation/evaluation.md)

## Acceptance decisions

| Scope | Decision | Open obligation |
| --- | --- | --- |
| Feature-local | **Failed** | The official unified mutation score is 85.59% against 95%. All 14 consumer requirements have passing runtime evidence. |
| Cross-feature and dependency | **Pending** | AUTH owns current live key provisioning, configuration and operational probe evidence. |
| System release | **Pending** | System release requires feature-local acceptance, AUTH provisioning evidence, and hosted checkout and trace retention evidence. |

The requirements, architecture, formal, test design, implementation and independent security handovers passed structure and freshness checks and official readiness. The closeout handover records the failed aggregate gate. [Closeout validation](closeout-handover-validation.json) · [Scoped requirement decisions](scoped-requirements-acceptance.json)

## Observed time and comparison

| Phase | Observed elapsed time |
| --- | ---: |
| Local AUTH model and fixture regeneration | 31.337 s |
| Local AUTH model mutation | 17.809 s |
| PROD-03 corrected formal mutation campaign | 594.255 s |
| Formal aggregate and handover | 216.077 s |
| Design measurement and validation | 79.177 s |
| Fresh CAS witness simulation and replay bundle validation | 52.416 s and 1.549 s |
| Full PostgreSQL runtime | 115.618 s |
| Runtime obligation reconciliation | 1.322 s |
| Native pilot and official primary | 98.987 s and 694.477 s by process timer |
| Native targeted recoveries | 168.796 s combined by Stryker |
| Supplemental literal execution | Interrupted before admissible results |

The prior reverification measured 74.61 seconds for the full PostgreSQL run and 770.955 seconds for the primary native campaign. This run took 115.618 seconds and 694.118 seconds, respectively, using the current test snapshot and different concurrent workloads. Both runs recorded 48 tests, the critical property budget, all 64 matrix cases, 111 scoped mutations and the same 98.82% native score. The earlier workflow lacked the v2 admission and candidate-level recovery path. The current workflow admitted 11 additional native recoveries and produced an actual failed unified gate. [Prior evaluation](../reverification/evaluation.md) · [Current phase timing records](evaluation.json)

Specialists covered requirements, architecture, formal modelling, test design, application tests, independent security and CI/CD mutation execution. The attempted supplemental worker did not produce evidence. Rework included the unsupported MTP reporting flag and a lost WSL snapshot, an installed formal staging dependency omission, PowerShell script signing at process startup and the Stryker pilot's project entry point. The corrected runs preserved the original failures and their scope. The observed window from the initial snapshot through closeout was 3 hours 9 minutes 31 seconds, including waiting and overlapping phases.
