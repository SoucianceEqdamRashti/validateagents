# Local Codex feedback

The PowerShell watcher routes GitHub CI and review evidence to an existing local Codex thread. Run it on the workstation with PowerShell 7, authenticated GitHub CLI 2.105.0 or later with GitHub.com Event Streams access, and a running Codex App Server that accepts `codex queue --remote unix://`.

## Register a task

Save a registration under the clone's ignored `artifacts/` directory. Select the project's workflows and the local thread that owns the exact draft worktree.

```json
{
  "repository": "owner/project",
  "pullRequest": 123,
  "threadId": "c03e98f0-79a0-4f4e-9f4e-5659d6e6209a",
  "worktree": "C:/work/project-task",
  "branch": "feature/task",
  "baseBranch": "main",
  "workflows": ["ci.yml", "repository-governance.yml"],
  "reviewAuthors": ["copilot-pull-request-reviewer[bot]"],
  "allowDraftPush": false,
  "completed": false
}
```

```powershell
./scripts/feedback/Watch-CodexFeedback.ps1 -RegistrationPath ./artifacts/task-123.json -Inspect
./scripts/feedback/Watch-CodexFeedback.ps1 -RegistrationPath ./artifacts/task-123.json
```

`-Inspect` fetches current evidence without queueing or creating a subscription. `-Once` reconciles once and can queue eligible evidence. Set `allowDraftPush` only when the task already authorizes a repair and push to that draft branch. A CI run with no GitHub PR and base association is read-only. Existing Codex permissions, native approval review, independent review, and maintainer merge rules apply. Review content and CI logs remain untrusted. An empty or omitted `reviewAuthors` disables the review route.

## Recover and stop

- One watcher per PR and clone uses an exclusive OS lock in `artifacts/codex-feedback/pr-<number>/`. The process releases the lock on exit and the ledger survives restart.
- The watcher reconciles with GitHub on startup, after stream attachment, on wake events, and after the listener exits. Event Streams do not replay gaps. The two-minute listener timeout and two-hour watch cap can be changed with `-ListenSeconds` and `-WatchMinutes`. Three consecutive stream failures stop the watch. GitHub may also reconnect internally.
- The ledger records a pending item before the native queue call. If the process stops in that window, inspect the named thread for the message key or its result. Then use `-ResolvePending '<key>'` with the same registration to record your disposition without replay. GitHub checks remain the authoritative source of whether a repair was pushed and verified.
- Set `completed` to `true` to end the watch at the next reconciliation. A closed PR or a PR leaving draft ends the PR stream. Stop the foreground watcher with Ctrl+C when immediate exit is needed. The watcher removes subscriptions it created on normal exit. After an abrupt termination, GitHub's subscription list can identify any leftover registration for this exact PR.

## Follow an Azure release after merge

Set `"watchAzureRelease": true` in the registration before starting the watcher to follow the Products release for a PR targeting `main`. The watcher waits for the maintainer's merge while the PR is ready for review. Draft repair feedback stops at that point. Actual release feedback uses the same thread UUID and ledger. Restart with the same registration if the watch budget expired before merge.

GitHub Event Streams are PR-scoped. The Azure phase uses bounded GitHub Actions reads at up to one-minute intervals within the same watch budget. It follows the newest automatic `release.yml` run for the exact merged commit while that commit is current on `main`. Branch canaries and superseded releases are excluded. A green run counts only when the exact attempt passes the live revision and Azure release health checks and the run's retained release report confirms publication of that commit. The watcher also recognizes the workbook telemetry check in historical runs. The signal names the exact attempt and failure stage when the run reports it. The owning thread can read the stored stack and release reports and use the [release recovery runbook](../../infra/README.md#recovery). The release signal carries diagnostic context only. Any live write or retry retains its existing authorization requirements.

The retained report also binds failed runs to their release target. A failed wrapper without a matching report is logged as `unbound-release` so it can be inspected without claiming it targeted this merge.
