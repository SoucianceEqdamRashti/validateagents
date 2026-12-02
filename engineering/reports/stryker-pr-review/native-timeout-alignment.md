# Native Stryker timeout detection alignment

The local scorer and policy schema are installed, and the revised policy is active. Historical PROD-03 acceptance stays at **95/100** under its original policy and inputs. The authorized retry detected candidate 136 in a separate native campaign. The historical ledger and acceptance decision retain their original scope.

## Policy and scoring

The requester approved candidate SHA-256 `a092aba31a1407bf263d50f292ea449af9a824f04720bcec00dce0858cfb789d`. The activated policy SHA-256 is `4e0c3077c2198e0002d529de120bacee6870cf985ec86455a9f36a4ca689d7dd`. The candidate file retains the approved draft bytes, and the previous active policy is archived at its original hash. The only normative additions are `implementationVerification.allowNativeTimeoutDetectionCredit: true` and `implementationVerification.allowReviewedExecutionDetections: true`. [Activation and authorization](native-detection-activation.json) · [Approved draft bytes](coverage-policy-v2-native-detection.candidate.yaml) · [Previous policy](coverage-policy-v2-pre-native-detection.approved.yaml)

An approved native timeout opt-in applies to primary and targeted recovery campaigns. Native evidence still has to pass the campaign's source, test, provenance, freshness and compatibility checks. A concrete host failure, execution blockers, nonzero exit, over-budget run or contradictory test attribution prevents credit. The native path requires no supplemental runtime observations. An absent or false setting preserves legacy timeout accounting. Supplemental timeout and nontermination continue to use their existing independent review and attribution requirements.

The report preserves the primary and targeted native statuses and native campaign scores. It adds a per-candidate project acceptance disposition and reason for withholding credit. An admitted native timeout is reported as `native-timeout`. Existing unified `status` and `killed` fields retain their accounting meaning. The named critical obligation check still requires a planned detecting test. Stryker 5.2.0's JSON timeout row does not name one, so a native timeout can contribute to the score while the named obligation remains unresolved. Coverage does not satisfy the attribution check.

## Regression results

| Verification | Result | Duration |
| --- | --- | --- |
| Primary fixture RED | Expected failure in the new timeout reporting assertion with the pre-change scorer | Not recorded |
| Primary fixture GREEN | Passed opt-in, absent and false cases, named critical attribution, invalid attribution, host crash, structured blocker, failed run, and stale evidence checks | 17.585 s |
| Targeted recovery fixture | Passed legacy and opted-in timeouts, preservation of native reports, single credit, named critical attribution, duplicate recovery rejection, host crash and stale or incompatible evidence rejection | 31.238 s |
| Supplemental regression suite | Passed existing integration and negative cases | 49.427 s |
| Archived supplemental replay | Admitted reviewed attributed timeout and nontermination. Rejected missing opt-in, a single deadline, and a duplicate native/supplemental claim. | Per case in the [machine report](native-timeout-alignment.json) |
| Historical PROD-03 replay | Reproduced 111 of 111 canonical dispositions and 95/100 | Staged and installed timings in the [machine report](native-timeout-alignment.json) |

## Installation and rollback

The established installer previewed the six exact paths, verified the source bytes and target preimages, backed up the originals, and verified the installed bytes and backups. It also checked the original Windows trust markers. Seventeen unrelated configuration and project pins matched, including both policy candidates, the active policy, the candidate 136 ledger and the official aggregate. [Preview](../../../TestResults/native-timeout-alignment/installation-preview.json) · [Receipt](../../../TestResults/native-timeout-alignment/installation.json)

From the project root, run the established installer against the recorded receipt to roll back. The rollback verifies current installed and backup hashes before restoring the six originals. Retain the receipt and backup directory together.

```powershell
python -B TestResults/native-timeout-alignment/Install-Staged.py rollback
```

## Candidate 136 readiness

The authorized retry started the existing Ubuntu environment and confirmed the dedicated Stryker.NET 5.2.0 installation. Stryker selected one of 49 discovered tests, completed the pristine session, and executed only candidate 136. It reported **Timeout** and a native **100%** score in **84.521 s**. The installed scorer admitted **one detection** for the exact canonical identity in **5.794 s**, with no supplemental evidence. The scorer's file-wide measurement retained 54 unexecuted candidates in its denominator and therefore did not pass the broader gate. The revised test and policy isolate this evidence from historical PROD-03 acceptance. [Retry and admission record](candidate-136-native-retry.json) · [Raw native report](../../../TestResults/prod03-candidate136-native-retry/native-results/reports/mutation-report.json)

The preceding bounded attempt stopped at preflight because the runner was unavailable and the historical recovery configuration excluded candidate 136. Its results are preserved separately. [Prior preflight record](candidate-136-final-native-verification.json)

The native span selection and isolated xUnit fact are technically suitable for a separately planned campaign. The final readiness check found no available `dotnet-stryker` executable in this session. The archived pinned 5.2.0 launcher is under WSL, where a prior inventory check was denied. That access and the earlier restricted supplemental operation were not retried. Execution stopped at preflight. There is no new raw status, native score or project detection credit. Mutation execution time was **0 s**. [Final readiness check](native-detection-readiness.json) · [Candidate progress](../../features/PROD-03-update-product/official/candidate-136-progress.md)

The new component test changes the test source set, selection and case identities. Its output cannot join the historical recovery set. The current-policy plan check also rejected the archived plan at the old `coverage-policy.yaml` hash. For a fresh decision, resolve the feature context and applicable requirement pins under the active policy, refresh affected GREEN evidence, and freeze a separate plan with the test, configuration, executable and case identity pinned. Reuse earlier raw results only where the existing validators can establish compatibility for the same scope and inputs. Obtain missing results for the required acceptance scope through compatible primary and recovery records. These checks do not authorize a full rerun. [Historical aggregate](../../features/PROD-03-update-product/official/mutation/campaign-acceptance.json)

## Frozen workflow baseline

The approved policy validator passed. The verification command checked all six installed files against the installation receipt and verified the backups. Synthetic suites and archived replay validated the scorer. The subsequent native retry independently exercised candidate 136 selection, xUnit MTP filtering, and timeout admission using that installed scorer. Activation took **0.989 s**, the earlier readiness check took **1.737 s**, and the installation integrity check took **0.301 s**. [Frozen baseline](native-detection-closeout.json) · [Native retry](candidate-136-native-retry.json)
