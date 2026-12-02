# Final workflow hardening

## Findings and corrections

| Workstream | Reproduction and root cause | Disposition |
| --- | --- | --- |
| Supplemental mutation evidence | The native review schema rejected supplemental kills. Earlier PROD-03 literal runs also showed that some native compiler labels referred to executable candidates. | Corrected and regression-tested. The existing scorer preserves native results and admits separate reviewed literal dispositions. |
| Canonical artifact identity | The baseline hash utility accepted both slash and backslash spellings of the same Windows artifact. Its output map did not reject duplicate input identities. | Corrected and regression-tested on Windows. The common resolver validates lexical form, exact on-disk spelling and link status. |
| Feature impact | The regression classified the declared PROD-03 specification as dependency impact because the direct check omitted owned model paths. Reuse was already blocked. | Corrected and regression-tested. Ownership controls the direct classification, and immediate, transitive, shared and policy reasons remain visible. |
| Structured diagnostics | The current v1 admission message escaped the historical design supplement's text-based catch. The unmodified supplement failed before measuring the design. | Corrected and regression-tested in the shared tooling. A scratch migration consumed the code and measured 64/64 combinations while official admission stayed blocked. |

The ordinary artifact hash contract still uses SHA-256 over exact source bytes. Case-distinct paths are supported where the filesystem genuinely distinguishes them. Windows alternate-case and separator aliases, duplicate JSON members, hard links and junctions were rejected in the regression. Windows symbolic-link creation required a privilege unavailable to the test process. WSL had .NET and Python but no native PowerShell, so the shared PowerShell path tests ran only on Windows.

## Mutation evidence contract

The scoped campaign adapter accepts reviewed v2 dispositions linked to exact native candidate identity, source fragment, transformation, source and test snapshots, policy, environment versions, compile and execution logs, and the same selected xUnit methods before and after the edit. The reviewed assertion must match the test report. Current evidence checks distinguish unsupported or unresolved cases from compiler rejection, equivalence and detection. Native labels remain visible. Only a separate unified disposition affects policy scoring.

The literal executor uses a pristine control and a separate isolated mutant directory. It records compiler and test stages separately, applies the change at the exact UTF-16 span, and preserves the source tree. It requires trusted local commands and supports concurrent invocation with separate output and scratch directories. The supported supplemental pairing is a frozen VSTest campaign and one completed xUnit/VSTest TRX result per selected method. Native MTP scoring is preserved. MTP supplemental verification and multi-row method results are outside this compatibility boundary.

The approved synthetic fixture with 111 candidates produced 98/100 and passed the campaign aggregate. Its negatives reject incompatible hashes and configurations, changed transformations, duplicate or conflicting evidence, unmatched failures, missing pristine runs, stale records and incomplete scope. The 98% figure belongs to the fixture. The existing PROD-03 native score, literal runs and historical policy records are preserved.

## Baselines, integration and performance

Baseline governance passed its 154-field check and all 15 integration checks. Native mutation accounting and feature-context tests also passed before the corrections. The new Windows regression reproduced the alias defect, the impact fixture reproduced direct-as-dependency, and the old supplement failed on the actual PROD-03 v1 message. The targeted suite combines these corrections with scoped acceptance, evidence freshness and native and unified mutation gates. Separate regressions passed 35 requirements cases, 41 literate specification cases, test design, trace replay and policy migration checks.

The executed Counter fixture compiled pristine and literal snapshots separately. The same xUnit fact passed on pristine source and failed with the expected assertion on the literal mutant. Tool probes and both compile/test pairs took **24.55 seconds** in that observed run. Scoped validation fixtures also passed on Windows and WSL. The 111-candidate synthetic ingestion and scoring run took about **2.4 seconds** in the staged integrated suite. These timings describe their fixtures. The per-test selection and native campaign scope were left intact. No new PostgreSQL performance or application acceptance campaign was run.

## Policy and application closeout

The approved application v1 bytes and reviewed pending-v2 candidate bytes were verified. The exact v2 candidate loaded structurally and returned `POLICY_APPROVAL_REQUIRED` with a nonzero exit for official admission. No policy was approved or promoted. The approved synthetic fixture validates integration independently of that decision.

Historical evidence remains tied to v1 and its recorded scope. Supplemental results across incompatible test revisions remain separate. PROD-03 needs the policy and evidence work described in the [closeout guide](closeout-guide.md). The [diagnostic rehearsal](design-diagnostic-rehearsal.json) records the scratch-only application adapter check.

## Configuration installation

The active CODEX_HOME was the local configuration repository, separate from the application workspace. The installation preview contained 24 affected skill files. The staged-byte update installed 11 additions and 13 modifications, with zero removals. Each installed SHA-256 matched its validated staging bytes. Rollback bytes for overwritten files matched their original hashes. The local receipt and rollback command are under `TestResults/hardening3`. Credentials, sessions, local settings, and agent TOML files were outside the update.

The configuration check parsed the registered agent TOML and resolved all ten referenced role files. The affected skill metadata and updated JSON schemas were present in active CODEX_HOME. Verification of 29 exact application, test and policy pins confirmed preservation of the prior application snapshot. The current Codex session was left running. [Installation inventory and verification](installation-verification.json)

All six installed regression suites passed in 154.2 seconds combined. The installed synthetic scoring step took 2.745 seconds, and the installed policy migration regression passed separately. The configuration is ready for a new Codex session. The installed real-evidence smoke check accepted the observed Counter literal assertion against the synthetic native report. The application-specific closeout remains pending v2 policy approval and compatible mutation evidence. [Installed regression results](installed-regressions.json) · [Machine-readable evaluation](results.json)
