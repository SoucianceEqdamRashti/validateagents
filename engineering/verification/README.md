# Local verification

Start from the repository root. The [coverage policy](../../coverage-policy.yaml) sets the risk-based thresholds. Each [feature directory](../features/) owns its requirements, verification plan, and final review and summary. The model sources, configurations, runner inputs, and test fixtures used to rerun verification are part of the checkout.

## Run the standard checks

Use the SDK selected by [global.json](../../global.json) and a reachable Linux Docker engine for PostgreSQL. Run the full API suite from the repository root with this command.

```powershell
dotnet test Products.slnx --configuration Release --logger 'trx;LogFileName=api.trx' --results-directory TestResults
```

The [AUTH-01 guide](../features/AUTH-01-api-key-authentication/verification/README.md) shows how to verify the formal model, regenerate the fixture, and check the deterministic case design. [Main CI](../../.github/workflows/ci.yml) runs those checks and the API and infrastructure suites. The [infrastructure guide](../../infra/README.md#local-validation) gives the local Bicep commands.

## Qualify an affected scope

1. Select the affected behavior and inherited regressions using the feature requirements and coverage policy. Record the exact cases, affected files, thresholds, and required critical outcomes in the feature review. The [PROD-04 execution plan](../features/PROD-04-reliable-product-update-event-publication/pr-review.md#local-execution-plan) shows the combined mutation scope.
2. Run the native tools from a disposable checkout of the reviewed source. For governed qualification, use `verify_run.py` and `verify_check.py` from the shared tooling with the frozen plan. Keep temporary native reports, receipts, and checksums under the ignored `TestResults/v/` directory while reviewing the run. Review any formal properties, concurrency schedules, or external evidence the native checker does not interpret. [Verification governance tooling](https://github.com/SoucianceEqdamRashti/codex-local-config/tree/main/skills/verification-governance)
3. Record the final executed scope, tool versions where relevant, results, surviving mutations, and outstanding acceptance in the feature review and summary. Preserve final evidence required as a workflow input. Delete superseded results and remove disposable inputs and processes. Keep project-relative links to files in the checkout. Release acceptance follows the [release runbook](../../infra/README.md#release-sequence).

Generated build output, test output, and previews can be recreated locally. The [repository layout](../../AGENTS.md#local-verification-and-review) gives their locations and the ownership of persistent files.
