# Local verification

Start from the repository root. The [coverage policy](../../coverage-policy.yaml) sets the risk-based thresholds. Each [feature directory](../) has a living requirements and verification specification. The checkout contains the models, runner inputs, and test fixtures. Change decisions and review belong in the pull request, and execution evidence belongs in its GitHub Actions run.

## Run the standard checks

Use the SDK selected by [global.json](../../global.json) and a reachable Linux Docker engine for PostgreSQL. Run the full API suite from the repository root with this command.

```powershell
dotnet test Products.slnx --configuration Release --logger 'trx;LogFileName=api.trx' --results-directory TestResults
```

The [AUTH-01 specification](../AUTH-01-api-key-authentication/verification.md) shows how to verify the formal model, regenerate the fixture, and check the deterministic case design. [Main CI](../../.github/workflows/ci.yml) runs those checks and the API and infrastructure suites. The [infrastructure guide](../../infra/README.md#local-validation) gives the local Bicep commands.

## Qualify an affected scope

1. Select the affected behavior and inherited regressions using the feature requirements and coverage policy. Review the exact cases, affected files, thresholds, and critical outcomes in the PR. The [PROD-04 plan](../PROD-04-reliable-product-update-event-publication/verification.md#mutation-scope) supplies the reusable combined scope.
2. Use the feature's direct commands for standalone checks. For the combined PROD-04 scope or another reviewed five-column plan, freeze the source in a disposable checkout. Copy the feature's `requirements.md` to that checkout root and put the reviewed plan there as `pr-review.md`, the shared runner's current input filename. Run `verify_run.py` and then `verify_check.py` against the same frozen root and an output directory outside it. Use the ignored `TestResults/v/` directory for local reports, receipts, and checksums. Review formal properties, concurrency schedules, and external evidence separately where the checker cannot interpret them. [Verification governance tooling](https://github.com/SoucianceEqdamRashti/codex-local-config/tree/main/skills/verification-governance)
3. Record final scope, results, surviving mutations, and outstanding acceptance in the PR and link its run artifacts. Remove disposable inputs and processes. Release acceptance follows the [release runbook](../../infra/README.md#release-sequence).

Generated build output, test output, and previews can be recreated locally. The [repository layout](../../AGENTS.md#local-verification-and-review) gives their locations and the ownership of persistent files.
