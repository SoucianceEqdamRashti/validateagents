# Simplified verification migration review

**Activated locally. Hosted CI qualification and external acceptance remain pending.** The requester approved the replacement policy and cleanup. The scope is local execution, review and evidence retention. The existing CI and release workflows are unchanged.

## Active workflow

Each feature keeps [requirements and review documents](../../features), applicable formal model source and native configuration. The root [coverage policy](../../../coverage-policy.yaml) sets 70/80/90/95 mutation thresholds for low through critical risk and 100% executed coverage of applicable consumer obligations. The shared review records ownership, scope, applicability, exact cases, independent findings and distinct local, owner and system decisions. Advanced formal, model mutation, security, design, trace replay and deterministic concurrency checks retain their native evidence and specialist review.

The two installed public entry points are `skills/verification-governance/tools/verify_run.py` and `skills/verification-governance/tools/verify_check.py` in the shared Codex configuration repository. The native reader and its focused tests are supporting code. The scripts validate sealed TRX, Stryker and applicable TLC outputs. Separately review formal outcomes outside the native reader's supported format, test design, security and external evidence.

For a local run, stage the intended source, root policy and selected feature's `requirements.md` and `pr-review.md` at the root of a disposable input copy. Keep the output in a sibling short ignored `TestResults/v` directory. Review the policy threshold and expected obligations before freezing the plan. Run invokes the declared stock tools and retains native output, receipts and checksums. Check validates the same frozen inputs and output against the plan. Register cleanup when creating the disposable input directory so it is removed on success and failure. Preserve the sibling output and let the test fixtures dispose of their owned resources.

For example, from the Git root in Bash, create a fresh run directory and stage the reviewed files inside the input directory created by this block. Select the affected gate only when a new mutation campaign is required. Its command uses `STRYKER` to identify the pinned stock 5.2.0 executable.

```bash
(
  set -e
  mkdir -p "$PWD/TestResults/v"
  run=$(mktemp -d "$PWD/TestResults/v/run.XXXXXX")
  input="$run/src"
  output="$run/out"
  mkdir "$input"
  trap 'find "$input" -depth -delete' EXIT
  # Stage the reviewed source and plan in "$input" here.
  python3 -B "$tools/verify_run.py" "$input" "$output" regression --seconds 240
  python3 -B "$tools/verify_check.py" "$input" "$output" regression
)
```

The [PROD-04 execution plan](../../features/PROD-04-reliable-product-update-event-publication/pr-review.md#local-execution-plan) retains the full primary and inherited affected scope, exact critical CAS case, and the per-host EF cache opt-in on the affected command. Ordinary regressions use default caching. Each relevant test execution creates and disposes an independent host. Direct fresh-worker diagnostics remain available for other process-lifetime state and ambiguous observations. Incidental troubleshooting is limited to ten minutes or two supported attempts. Third-party internals require explicit approval.

## Validated outcomes and decisions

- The installed Check revalidated the sealed PROD-04 local qualification. Ordinary regression passed 67/67. The full affected run passed at **96.12%**, with 124 kills, five survivors and zero timeouts or uncovered candidates. The required named CAS case killed the exact critical transformation. Candidate 308 survived. The run took 21m 13.5s, with peak WSL memory of 2,433 MiB and zero swap. Evidence comes from the earlier qualified run.
- Installed Run and Check accepted a three-case native TRX smoke test during activation. All three native reader and incident-budget unit tests passed again on WSL.
- The rerun of the migrated PROD-04 plan passed 67/67 PostgreSQL tests with default caching. Run exited zero after 81.481 seconds, and Check confirmed all 67 required cases before the disposable source copy was removed. The active policy passed the policy validator during activation. PROD-03 and PROD-04 formal input validation passed against Markdown requirements, and deterministic Quint and TLA+ extraction matched the retained files. The AUTH design generator passed with 5,776 cases and 26,257/26,257 feasible tuples. Historical metadata inside the AUTH pinned inputs keeps its original references. The 42 application and test inputs are byte-identical to the pre-activation archive and frozen local qualification. [Regression console](../../../TestResults/v/cut/redo/out/regression/console.log) · [Regression TRX](../../../TestResults/v/cut/redo/out/regression/regression.trx)
- Historical AUTH, PROD-03 and PROD-04 decisions remain under their original policies. PROD-03 passed its official local gate at 95%. PROD-04 failed its historical official gate at 70.48% unified. That decision and the later simplified 96.12% qualification are separate records. AUTH live provisioning, hosted trace retention, and hosted qualification of the replacement are pending.

## Footprint and retirement

| Comparable measure | Before | After |
|---|---:|---:|
| Shared verification scripts, including retained advanced utilities and tests | 98 | 62 |
| Physical shared verification script lines | 14,921 | 6,147 |
| Native mutation implementation slice, including the general replacement readers and entry points | 5,305 lines | 431 lines including focused tests |
| Shared verification schemas | 35 | 29 |
| Tracked generated and historical evidence files in audited app areas | 1,221 | 1 |
| App engineering scripts, including archived run copies in the before count | 108 scripts / 19,425 lines | 2 scripts / 395 lines |
| Active app engineering tree | 130,299,817 bytes | Approximately 1.5 MB |
| Comparable indexed shared verification footprint | 1,197,792 bytes | 635,313 bytes |
| Application repository source footprint | 1,632 files / 21.49 MB | 138 files / 1.96 MB |
| Shared configuration repository source footprint | 735 files / 4.81 MB | 714 files / 4.52 MB |
| Public local verification entry points | Multiple | 2 |

The tracked artifact comparison counts generated and historical evidence formats in the audited official, verification, reports, reverification, resolved and handover areas. It excludes authored Markdown and required native model source outside generated copies. The sole retained matching artifact is an AUTH model result read by the existing deterministic design check. Reduction is 99.9% in that slice. The former native mutation implementation slice shrank by 91.9% including the replacement reader and focused test. Source footprint compares the tracked HEAD blobs with present tracked and unignored working-tree files. It excludes Git history, ignored output and external archives. Previously retired application files occupied 1,696,354,440 bytes across active evidence, copied inputs, build outputs and classified scratch roots. This rerun removed another 1,041 classified experiment files totaling 4,802,517 bytes. The remaining ignored material includes unclassified development output and local validation evidence.

Archived application paths include replicated feature handovers, resolved views, official and WP run trees, historical report trees, the pilot stage, archived tool investigation folders, the three `TestResults/hardening*` experiment roots and the retired short execution roots. The PROD-03 assembly identity target and AUTH CI/model/fixture inputs remain at their required paths. Shared retirement removed the custom native mutation invocations, scorer, recovery and inventory implementation, their legacy-only tests and six associated schemas. This rerun updated 27 shared guidance files, including eight agent prompts, to use feature Markdown and native evidence. Formal, design and test utilities with live standalone callers retain their input contracts.

## External archive and rollback

Archive location [migration-rollback.zip](<C:/playground/ffcg/verification-archives/validateagents-20261204/migration-rollback.zip>). Retain it outside both source trees with its adjacent SHA-256 file.

- Size 166,050,456 bytes. SHA-256 `3f91b234fc229ced3d480f15610f005da1ad692cf9181b4f49aa2e39aff77011`.
- The archive uses original relative paths under `application/` and `shared/` with 20,596 per-file SHA-256 values in `SHA256SUMS`. CRC, the exact member set and every member hash were checked. Representative policy, installed scorer, official result and current native evidence were extracted and rehashed in a clean external directory.
- For rollback, verify the outer and member hashes, extract into a clean directory, validate the desired original files, then restore the policy, tooling and guidance together to their corresponding roots. Keep original input and evidence paths when rechecking old receipts, which bind absolute command destinations.
- The independently checked prior rollback rehearsal is nested at `application/TestResults/v/q2/rollback.zip`. Its complete historical closure previously replayed the official PROD-04 scorer in 33.72 seconds without running further tests or mutations. The pre-cutover migration review with detailed qualification evidence is at `application/engineering/verification/verification-architecture-review/migration-review.md`.
- Sealed local qualification is under `application/TestResults/v/p5/out/` and its frozen input under `application/TestResults/v/p5/in/`. Historical official decisions are reachable at the archive member paths in each feature summary.
- The pre-edit formal validator is saved beside the archive at `restore-check/shared/skills/literate-specification/scripts/Test-LiterateModel.ps1`. Its SHA-256 is `960813392d0350517176b17188a29530be0e37bcd33a6daf62e19c6efdc35ef7`.
- The same archive directory contains `experiment-rollback.zip`, `guidance-recheck-rollback.zip` and `specialist-guidance-rollback.zip` with adjacent SHA-256 files. They use the same path and per-file checksum format. The experiment archive preserves the 1,041 retired scratch files. The two guidance archives preserve the 22 and 5 files immediately before their respective corrections.

## Independent review

Independent review verified all 20,596 primary archive member hashes, the archived acceptance records, all 42 sealed PROD-04 native output checksums, and the published mutation result with the named CAS kill. The final reviewer verified each supplemental archive member, parsed 67 distinct passing cases from the new TRX, and confirmed the classified experiment roots and disposable regression inputs were removed. The reference audit found no missing local links in 85 relevant Markdown files and no active shared Markdown or agent instructions requiring the retired metadata or mutation commands. Both repositories passed `git diff --check`. Hosted qualification and external decisions remain pending.
