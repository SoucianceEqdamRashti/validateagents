# Mutation evidence interoperability

## What changed

The mutation scorer now joins declared native recovery evidence to a single primary inventory by a digest of the canonical source path, exact source hash, UTF-16 span, original text, transformation and operator. It preserves each raw native ID and status. Recovery scoring compares the actual configuration settings and allows the pinned mutation selection to vary. Exact primary evidence, policy, source, test, environment and tool pins remain mandatory. Missing declared recoveries prevent an aggregate pass. Conflicting or duplicate claims and mismatched mutation identities fail closed.

The existing supplemental reader now admits upstream xUnit v3 MTP evidence. A native discovery UID selects each test case. The validator checks one completed TRX result per UID, exact pristine and mutant case sets, the planned project and build output, pinned transformed bytes and independent review of the exact assertion and source frame. Two theory rows can share a method and still be individually attributable. A theory with indistinguishable or unstable case identity stays ineligible. A pinned upstream `.uniqueid` sidecar is required when the paths to the test assembly differ. Existing VSTest execution and reporting remain supported.

The custom code compares and validates evidence at the existing governance boundary. Native Stryker still generates and runs native mutants. Upstream xUnit selects and runs MTP cases and emits raw TRX. The existing literal executor is preserved. The skills now spell out the native-first workflow and when independent literal evidence is needed. [Stryker selection and coverage configuration](https://stryker-mutator.io/docs/stryker-net/configuration/) · [xUnit MTP execution and reporting](https://xunit.net/docs/getting-started/v3/microsoft-testing-platform)

## Executable evidence

The earlier PROD-03 investigation reported nine native compiler errors and 17 heuristic ignores on 111 scoped candidates. Independent compilation contradicted three compiler labels. Candidate 86 was recovered natively with its ETag assertion. Those findings define the acceptance scenarios for the isolated fixtures. [Investigation and candidate ledger](../stryker-native-investigation/report.md)

| Requirement | Evidence |
| --- | --- |
| Primary plus targeted native recovery | Actual isolated Stryker 5.2.0 reports were reconciled using exact matching snapshots and authorized selection-only configuration. The recovery added one kill, while the six primary candidates stayed in the denominator. |
| MTP fact | Actual upstream xUnit 3.2.2 selected a single native UID. It passed on pristine source and failed on the exact literal arithmetic edit. `RealMtpFactAndTheoryRowsContributeOneReviewedKill` verified full scorer admission. |
| MTP theory | Both theory rows passed pristine. The positive-input row failed with the reviewed assertion. The zero-input row still passed. `ReviewCannotAttributeRealTheoryFailureToPassingRow` rejected a mismatched review. |
| VSTest and mixed scoring | The existing literal executor rebuilt the Counter fixture and captured real xUnit VSTest reports. `MixedEvidenceCountsPrimaryNativeRecoveryAndActualVSTestLiteralOnce` joined those outputs with synthetic native evidence and verified one credit from each evidence source. |

A regression renumbered the same targeted candidate from 4 to 990 and verified that canonical identity still joined it to primary candidate 4. The real MTP scorer fixture measured five detections in a six-candidate inventory, with its critical obligation detected and the remaining unresolved candidate still counted. Its fixture threshold stayed at 95%, so the fixture measurement retained a failed gate. The mixed fixture exercised the passing arithmetic at 3/3 with synthetic native reports and real VSTest evidence. Neither result represents PROD-03 acceptance.

## Compatibility and closeout

The approved project policy and the reviewed pending v2 candidate were preserved. Project readiness still reports the v1 incompatibility with official v2 gates. No full PROD-03 mutation campaign was run. See the [updated closeout guide](closeout-guide.md) for native-first candidate recovery, the three route cases, candidate 87 and the unresolved candidate 136.

## Validation and timing

The installed baseline passed its six existing regression suites before the update. Staged validation passed 12 suites, including the 154-field policy check, 15 existing governance checks, native accounting, the VSTest supplemental regressions and the new interoperability checks. Native recovery RED reproduced the missing input contract. MTP RED found the missing native reader. Green tests use the same fixture inputs. The baseline process initially hit Windows RemoteSigned on a previously downloaded governance script. Validation used a process-local PowerShell invocation and preserved the machine and user execution policies.

The isolated Stryker primary took 9.12 seconds, and its focused recovery took 8.00 seconds. The MTP helper evidence used builds of 5.39 and 5.34 seconds, with each selected-UID run taking 0.82 to 1.03 seconds. The VSTest fixture recorded 43.49 seconds for tool probes and both compile/test pairs. These are individual fixture measurements. Historical application performance was not remeasured.

Recovery admission is config-driven. Keep the candidate selection in the pinned Stryker JSON and leave build and test settings fixed. In the verified MTP path, xUnit produces one complete TRX for each selected UID and the compiled test project has the normal target-framework output layout. Process-level failures, blank row selections and generic timeouts leave a candidate unresolved. Absolute path-derived UIDs require a pinned xUnit assembly identity across separate roots. The original VSTest one-result-per-method interface remains available.

## Installation

The active CODEX_HOME is the local configuration repository. The preview contained 14 affected files. The staged-byte installer added six and updated eight with rollback copies. It verified all 14 installed hashes, 72 unaffected skill files, schema discovery and ten agent registrations. Twelve installed suites passed in 114.55 seconds combined. The current session stayed running, and the configuration is ready for a new session. [Installation inventory and rollback](installation-verification.json) · [Installed regressions](installed-regressions.json)

The preservation checks matched 36 archived application, executable test and fixture files, the historical native report and snapshot manifest hashes, and both policy hashes. [Machine-readable results and probe hashes](results.json) · [Staged regressions](staged-regressions.json) · [Baseline regressions](baseline.json)
