# Local verification

Start from the repository root. The [coverage policy](../../coverage-policy.yaml) sets the risk-based thresholds. Each [feature directory](../) has a living requirements and verification specification. The checkout contains the models, runner inputs, and test fixtures. Change decisions and review belong in the pull request, and execution evidence belongs in its GitHub Actions run.

## Run the standard checks

Use the SDK selected by [global.json](../../global.json) and a reachable Linux Docker engine for PostgreSQL. Run the full API suite from the repository root with this command.

```powershell
./scripts/Test-Solution.ps1 -ResultsDirectory TestResults
```

The [AUTH-01 specification](../AUTH-01-api-key-authentication/verification.md) shows how to verify the formal model, regenerate the fixture, and check the deterministic case design. [Main CI](../../.github/workflows/ci.yml) runs those checks and the API and infrastructure suites. The [infrastructure guide](../../infra/README.md#local-validation) gives the local Bicep commands.

The [PR build efficiency plan](pr-build-efficiency-plan.md) sequences the mutation scope, runner sizing, and PR scheduling experiments and records the release improvements to revisit afterward.

## Qualify an affected scope

Draft pushes normally run build, tests, Docker acceptance and supporting checks. A PR that only modifies `Products.Api/Products.Api.http` qualifies through the whitespace and supporting checks without an application build or Docker run. The required API check records why those jobs were inapplicable. All other changes use the full scope.

The required API check blocks merge qualification while a PR is a draft. The ready event can reuse the same repository's completed draft build and Docker jobs when the tested merge SHA and base are identical and the original package, SQL and Docker evidence verify. Missing or mismatched evidence causes fresh verification. The ready run still checks infrastructure and applicable mutations.

Review the ready-event run for the current candidate and base. Updates to a ready branch rerun qualification, and strict branch protection requires an updated candidate after the base advances. Mutation configuration or build-input changes qualify the entire configured campaign. Ordinary source changes use Stryker's affected-code comparison. The API qualification job summary shows the tested revision, build, Docker, infrastructure and mutation results together. Infrastructure and script parsing run independently of the API build. The draft feedback repair watcher stops when the PR is marked ready. Track qualification in the PR checkpoint and Actions run.

1. Select the affected behavior and inherited regressions using the feature requirements and coverage policy. Review the exact cases, affected files, thresholds, and critical outcomes in the PR. The [PROD-04 plan](../PROD-04-reliable-product-update-event-publication/verification.md#mutation-scope) supplies the reusable combined scope.
2. Use the feature's direct commands for standalone checks. For the combined PROD-04 scope or another reviewed five-column plan, freeze the source in a disposable checkout. Copy the feature's `requirements.md` to that checkout root and put the reviewed plan there as `pr-review.md`, the shared runner's current input filename. Run the native commands in the frozen plan from that checkout and confirm every expected result, tested revision and required gate against the plan. Use PowerShell or .NET to inspect the native reports. Use the ignored `TestResults/v/` directory for local reports, receipts, and checksums. Review formal properties, concurrency schedules, and external evidence separately where the checker cannot interpret them.
3. Record final scope, results, surviving mutations, and outstanding acceptance in the PR and link its run artifacts. Remove disposable inputs and processes. Release acceptance follows the [release runbook](../../infra/README.md#release-sequence).

Main CI divides the [affected Stryker scope](../PROD-07-bulk-product-update/stryker.json) into five file groups, with authentication separated from the endpoints shard. Every worker uses the same merge commit, base, test filter and timeout settings. Edit the [shard configuration](../PROD-07-bulk-product-update/stryker-shards.json) to move source patterns between runners. The combined check requires every configured pattern to belong to one shard and applies the configured threshold once. The run summary reports per-shard counts and artifact attempts.

To compare a sharding change, use the helper from the tested revision. Download the attempt-scoped `prod07-mutation-*` artifacts into one directory with their names intact and supply the unsharded native report from the same source, test selection and timeout settings.

```powershell
dotnet run --file engineering/verification/StrykerShards.cs -- merge engineering/PROD-07-bulk-product-update/stryker.json artifacts/shards artifacts/mutation-summary.md --through-attempt 1 --baseline artifacts/unsharded/mutation-report.json
```

The comparison matches mutants by source path, location, operation and replacement. Inspect newly timed-out variants before admitting the result as evidence.

The mutation job publishes `prod07-attributed-mutation-diagnostics-attempt-<n>` alongside native reports. It resolves Stryker's test IDs to covering tests and tests that killed the mutation. A timeout lists covering candidates because Stryker does not identify which candidate was running at the deadline. The run summary shows items needing review and the score without timeout credit.

The [publication](../PROD-04-reliable-product-update-event-publication/critical-mutations.json), [bulk](../PROD-07-bulk-product-update/critical-mutations.json), and [approval](../PROD-08-product-approval-workflow/critical-mutations.json) manifests identify reviewed critical transformations by source and operator, with the required detecting test. Each affected critical variant must be killed by that test. A known variant omitted by Stryker's affected-code filter must still have designated coverage. A timeout, survivor, missing variant, or changed attribution fails the critical gate independently of the combined score. Other variants still contribute to the combined score. The bulk trace-format guard remains in the campaign and has no independent critical gate.

Every shard attempt records source patterns, test selection, phase timings and the available runner logs even when native JSON is missing. For a transient infrastructure failure, rerun the individual job from the same Actions run. Its dependent merge gate consumes the latest report for each shard from that same workflow run. Reports for unaffected jobs can come from an earlier attempt. Native reports and runner diagnostics remain available for both attempts.

For an unexplained timeout, keep the original artifact, reproduce once with stock Stryker using the same revision and base, narrow `mutate` to the affected file and the test filter to the named covering methods, and collect verbose logs with `--log-to-file`. A narrowed run helps diagnose the wait. The full affected-code campaign remains the release evidence. Keep any source suppression specific to a reviewed equivalent or out-of-scope transformation and record its rationale.

Generated build output, test output, and previews can be recreated locally. The [repository layout](../../AGENTS.md#local-verification-and-review) gives their locations and the ownership of persistent files.

## Qualify PostgreSQL migrations

Keep the migration with its application change. In the feature verification specification, name the baseline migration, candidate migration, affected data, and the recovery action if the new version fails after the schema advances. Record the compatibility decision and evidence in the PR.

| Migration impact | Verification before the PR is ready |
| --- | --- |
| Compatible with the running version | Prove a fresh install and upgrade from the previous release schema with PostgreSQL Testcontainers. Show that existing reads, writes, and data still work after the upgrade, including behavior used by the running version. |
| Backfill or lock-sensitive change | In addition, exercise a representative nonempty baseline. Record the expected lock and transaction behavior, how progress is observed, and how an interrupted backfill is retried or completed. |
| Incompatible or destructive change | Stage the rollout. Add the new shape while the old version can still run, move or backfill data, verify the transition, then remove the old shape in a separately reviewed change. Record the recovery boundary and authorization for destructive operations. |

Use the [Azure rehearsal](../../infra/README.md#hosted-feature-acceptance) to apply the baseline and candidate SQL in the dedicated verification database, then check the candidate and the persisted results. Local Testcontainers and Azure rehearsal provide separate evidence. For an outbox feature, state separately whether durable recording, controlled retries, and actual delivery to a consumer were verified.

Prefer a forward repair when the schema has advanced. Redeploy a previous application version only when its compatibility with the deployed schema has been verified. Rehearse any recovery that would restore data or reverse schema changes in an isolated database before proposing it for live use.
