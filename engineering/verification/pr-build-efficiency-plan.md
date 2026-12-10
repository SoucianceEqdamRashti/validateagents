# PR build efficiency plan

Reduce the time to get useful feedback on a PR and the runner time spent on superseded commits. Preserve the affected-code mutation policy, the 95% PROD-07 threshold, named critical mutations, and real PostgreSQL regression coverage. Run the PR experiments before changing the release workflow.

## Baseline

| Measurement | PROD-07 reference |
| --- | ---: |
| PR CI wall time | 29m 15s |
| Mutation step | 26m 06s |
| Mutation execution after filtering | About 24m |
| Ordinary tests and API coverage | 55s |
| Post-merge Main CI | 4m 03s |
| Production stack reconciliation | 8m 38s |
| Production workbook telemetry verification | 8m 12s |

Use the [PR CI run](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/48640168376), [post-merge CI run](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/48654454304), and [production release](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/48655210301) as reference points. Start each experiment by recording the candidate and base revisions, Stryker version, runner size, worker count, test filter, and native report. Record wall time, queue time, runner minutes, and results separately.

## 1. Confirm and narrow Stryker's expansion of the affected scope

**Acceptance criterion.** Mutation testing normally runs against the affected scope of the current PR compared with its base. Include changed production code and the specific shared code or critical regressions that the PR affects. A broad PR can select more mutants when its impact warrants it.

1. Reproduce the broad campaign in a disposable standalone checkout. Use identical affected-source inputs for two runs and vary only whether an otherwise identical Stryker configuration file appears as a changed non-C# file inside the test project. The measured PR passed `--since`, but Stryker logged that non-C# test-project changes caused it to test all 203 eligible mutants. The configuration file is the leading explanation. [Native CI log](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/48640168376/job/149487244777)
2. Remove the confirmed cause and keep one affected-scope selection path. Include the effects of relevant test and configuration changes in the scope decision. Avoid any new condition, filter, check, or fallback that automatically substitutes a broader campaign. If reliable selection cannot be established, report the selection problem for diagnosis. Keep the standalone checkout and report guard because prior runs in a linked worktree selected zero mutants.
3. Exercise an application-only change, a test-only change, a configuration-only change, a change to shared behavior, and a change outside the affected inputs. Compare selected mutant locations with the expected impact and use a separate reference campaign to check the selection. Verify inclusion of affected and named critical mutants, exclusion of unrelated mutants, and a deliberate recorded skip when there is no affected scope. Check that selection failure is visible without triggering a broader run.

**Decision.** Adopt the change when the selected mutants track the current PR's impact and the comparison preserves the required mutation evidence. Review the current [CI wiring](../../.github/workflows/ci.yml) and [coverage policy](../../coverage-policy.yaml) together.

## 2. Benchmark worker count and runner size

1. After the scope decision, freeze one broad campaign and repeat it with two and four Stryker workers on the current runner. Use three runs per setting if the initial runs show meaningful variation. Record wall time, runner minutes, CPU and memory pressure, and test or database timeouts.
2. If CPU is consistently saturated at four workers, trial a larger runner with a higher worker count. Compare median and slowest observed runtime and cost per completed campaign. A faster runner is useful only if the wall-time saving justifies its cost. Capture matched reports so timing gains can be compared on the same mutant set.
3. Compare killed, survived, uncovered, and timed-out counts and the dispositions of named critical mutants. Investigate materially different results before promoting a setting. Preserve per-test coverage, database isolation, and the same affected scope for the comparison.

**Decision.** Prefer the setting with a repeatable wall-time improvement and stable results. Keep the current setting if gains are within run-to-run variation or the additional cost outweighs the time saved.

## 3. Cancel superseded work and publish fast checks early

1. Trial cancellation on a disposable draft PR. Scope cancellation to the PR number and workflow so a new commit stops that PR's older run. Push a second revision while the first mutation job is running. Confirm the old job stops, the new revision receives fresh results, and unrelated PRs and releases continue independently.
2. Give ordinary API tests an early job result and run the mutation campaign in a separate job. Keep existing protected check names and merge behavior. If a final required job needs to aggregate the results, test that it accepts a deliberate, verified scope skip and rejects failure or an unexpected skipped mutation job. Preserve the package and commit provenance used by the downstream preview and release workflows.
3. Test a passing current head, failed fast checks, failed mutation, canceled old head, and a revision that legitimately skips mutation. Confirm that GitHub and the local feedback watcher report the correct revision, that the latest mutation failure blocks merge, and that a valid pass still triggers the existing preview path. Compare time to the first actionable result, time to all required checks, and runner minutes saved by cancellation.

**Decision.** Merge the scheduling change when it preserves the release handoff and protection rules and publishes useful feedback earlier. Count cancellation savings separately from the wall time of a single successful run.

## Release follow-ups after the PR experiments

Record before-and-after timings and the adoption decision for the PR work before taking up these release changes.

### 4. Qualify an Azure stack no-op path

1. Measure the live what-if, stack apply, and reconciliation phases separately. PROD-07 spent 8m 38s here and reported 31 unchanged managed resources. Skipping a redundant apply can save work even when the preview still needs to run. [Release evidence](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/48655210301/job/149541148938)
2. Prototype in the isolated sandbox. Accept a no-op only with a definitive live plan, matching deployment inputs, and verified outputs from the correct existing deployment. Exercise unchanged inputs, drift, proposed drift repair, missing outputs, and an indeterminate plan. Preserve the existing plan gate for apply and the exact package, migration or bootstrap, readiness, and revision checks for both paths.
3. Compare equivalent sandbox releases and record the time saved and the evidence retained. Adopt the path only if unchanged state is detected reliably and each changed or unresolved case preserves the repository's existing safeguards.

### 5. Separate live readiness from workbook telemetry confirmation

1. Record when the exact revision and database-backed health are verified, when native PostgreSQL metrics are available, and when each workbook pane first returns fresh data. API telemetry arrived about 2m 43s after the probe in the reference run, while PostgreSQL workbook rows arrived at about eight minutes. [Telemetry evidence](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/48655210301/job/149548560369)
2. Trial publishing a distinct readiness result immediately after version and health pass. Keep workbook confirmation visible as a required result, with its own deadline and failure evidence. Query native PostgreSQL metrics alongside the workbook in the sandbox to measure whether they can give an earlier signal.
3. Exercise a ready deployment with delayed export, an unhealthy deployment, and missing workbook data. Check that the release summary conveys when the app is ready and when telemetry is complete. Compare time to each result before deciding whether the faster native signal justifies a separate check.
