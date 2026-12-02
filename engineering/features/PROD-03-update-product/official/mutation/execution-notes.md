# PROD-03 implementation mutation execution

The campaign uses Stryker.NET 5.2.0 Standard mutation operators, native xUnit 3.2.2 MTP, .NET SDK 10.0.111, Release, per-test coverage and four workers. It retains the historical production scope and test filter. The full GREEN suite separately exercises the generated property test, deterministic PostgreSQL schedules, and local AUTH evidence. The mutation-specific smoke test verifies the assembled test identity after the campaign's MSBuild target copies the pinned xUnit sidecar. Production projects and code remain byte-identical to the source freeze. [Admitted plan](plan.json) · [Frozen campaign snapshot](campaign-snapshot.json) · [GREEN evidence](green.json)

## Native JSON completeness

Stryker's JSON reporter replaces whole-file exclusions with an empty file record. The archived full run printed 239 generated candidates and serialized 155 records, including the 111 scoped candidates. The installed native reader requires the complete generated count. The current native configuration adds positive ranges past the end of out-of-scope source files. Stryker retains their raw rows in JSON while its full-containment rule excludes each actual candidate in those files from execution. The software, source and raw reports remain exact. The pilot confirmed 239 generated and 239 serialized rows, with 14 test identities and only the three selected candidates executed and detected. [Pilot selection](pilot/selected.stryker.json) · [Raw pilot output](pilot/console.log) · [Pilot JSON](pilot/report.json)

Two targeted configurations select non-overlapping candidate sets. The outer-block run omits contained mutations that trigger Stryker's block heuristic. The inner-block run selects a distinct set of block spans. Both preserve the primary mutation and test settings. The authoritative denominator is the primary scoped inventory.

## Pre-execution rework

- The tool probe uses `dotnet tool list --tool-path` after the Stryker CLI interpreted `--version` as an option that takes a value. The Docker dependency probe captures cached image IDs and digests directly from the image listing after a tag lookup failed.
- The first pilot ran the focused application test successfully. Stryker rejected the combination of explicit test-project configuration and the solution-directory entry point before starting mutation. The retry used the existing test project entry point and the exact configuration copy recorded by the runner. [Retained first pilot](pilot-attempt-01-solution-context/console.log)
- PowerShell RemoteSigned rejected a nested installed script on the first plan-validation attempt. The retry used process-local execution policy with the same installed bytes and emitted a ready plan. [Plan validation](plan-validation.json)
- The first primary launch stopped before the Stryker process started because WSL had cleared its pilot scratch directory. The bootstrap recreated the original path and verified the frozen inputs before invoking the admitted command. [Bootstrap observation](primary-bootstrap.json)

## Official primary result

The official primary exited 0 after 694.118 seconds by the Stryker completion log and 694.477 seconds by the process timer. Stryker reported 98.82% over 85 runnable mutations, with 84 detected and one that passed its selected tests. The 111 scoped identities matched all 111 historical identities by exact source, span, operator and transformation. The 26 unresolved primary rows comprise 17 heuristic ignores and nine compiler labels. The installed policy measurement retained every scoped row and measured 84/111, or 75.676%, before recovery. All four native critical mutation obligations were detected. [Raw output](primary/console.log) · [Native report](primary/report.json) · [Installed measurement](primary/measurement.json) · [Candidate reconciliation](inventory-reconciliation.json)

The archived official-scope diagnostic took 770.955 seconds with the same four source files, runner and worker limit. The current native run finished 76.837 seconds sooner. These observations used different test snapshots and overlapping machine workloads. Both runs reported the same native counts and score. [Historical result](../../reverification/mutation-final.json)
