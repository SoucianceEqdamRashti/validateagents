# Products API infrastructure

[main.bicep](main.bicep) targets an existing Azure resource group and uses pinned Azure Verified Modules from the public Bicep registry. It defines a Linux App Service for .NET 10, PostgreSQL 17 Flexible Server, the `products` database, and a virtual network with separate delegated subnets. App Service connects to PostgreSQL using private DNS and TLS with hostname verification. The API endpoint is public over HTTPS.

The template uses an App Service Basic B1 plan by default and Standard S1 in dev when branch previews are enabled. A single burstable PostgreSQL B1ms server uses 32 GiB of storage, one zone and local backup redundancy. Supply the workload owner and cost center at deployment time. The location defaults to the resource group's location.

## Database authentication

App Service uses its system-assigned managed identity to acquire Microsoft Entra access tokens for PostgreSQL. Npgsql renews these tokens for the connection pool. The application's PostgreSQL role needs rights on the application database because EF Core applies migrations during startup.

PostgreSQL accepts Microsoft Entra authentication only. A one-shot Azure Container Instance in a dedicated delegated subnet uses a separate user-assigned identity as the PostgreSQL Entra administrator. It registers the App Service principal by object ID, creates the `products` database if needed, and grants the app connection and schema-creation rights. The App Service is a regular database role and owns the tables it creates. The bootstrap subnet uses a NAT gateway for outbound connectivity.

For an existing password-based deployment, arrange a maintenance window and transfer table ownership before cutover. Enable the App Service system-assigned identity and add an Entra PostgreSQL administrator while keeping password access during the handover. From a client on the private network, register the app object ID under its App Service name as a regular PostgreSQL role. Have the existing database owner transfer `public."Products"` and `public."__EFMigrationsHistory"` to that role. PostgreSQL requires the operator to be able to assume the new owner role and the new owner to have `CREATE` on the schema. The bootstrap validates the existing table ownership when the release switches to Entra-only authentication.

Azure applies PostgreSQL authentication and App Service settings before publishing the new API package. If publishing fails after the stack succeeds, finish publishing the managed-identity build and confirm `/health`. The stack's default detach policy leaves previously managed resources intact for review and cleanup.

## GitHub Actions release

Run the [GitHub OIDC bootstrap](github-oidc/README.md) once before the first release to create the deployment identity and its Azure access.

Configure the `azure-products` GitHub environment with access restricted to `main`. Use the bootstrap deployment outputs for the Azure login variables.

Set these variables in the GitHub environment.

| Variable | Value |
| --- | --- |
| `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` | Bootstrap outputs `clientId`, `tenantId`, and `subscriptionId`. |
| `AZURE_RESOURCE_GROUP` | Existing workload resource group. |
| `AZURE_STACK_NAME` | Name of the Products deployment stack. Reuse the existing stack name for an upgrade. |
| `PRODUCTS_ENVIRONMENT` | `dev`, `test`, or `prod`. Reuse the existing value for an upgrade. |
| `PRODUCTS_OWNER`, `PRODUCTS_COST_CENTER` | Values for the workload tags. |
| `PRODUCTS_API_KEY_HASHES` | JSON array of lowercase SHA-256 hex digests of active [AUTH-01](../engineering/AUTH-01-api-key-authentication/requirements.md) caller keys, including the dedicated release telemetry key. |

Generate a separate key per caller from 32 cryptographically random bytes and encode it as lowercase hex. Deliver the resulting 64 characters to each caller through a secret store. Compute SHA-256 over the ASCII text of each key and store its lowercase hex digest in `PRODUCTS_API_KEY_HASHES`. Store the plaintext release key as the `PRODUCTS_TELEMETRY_API_KEY` secret in the `azure-products` GitHub environment. The workflow checks that its digest is in the allowlist before an approved deployment can mutate Azure. The stack owns the indexed App Service digest settings and applies them as part of the reviewed plan.

For rotation, include both digests in a reviewed release, move the caller to its new key, then remove the old digest in another reviewed release. For the telemetry caller, update the environment secret after the new digest is deployed and before removing the old digest. Removing the old digest and restarting the app revokes the old key.

### Release sequence

1. Confirm the repository, intended commit, Azure resource group, and stack. Check that you can open workflow runs and read their logs and artifacts. For live checks outside GitHub, confirm Azure CLI access to the target subscription and permission to read the deployed workbook and query Log Analytics.
2. Record the requested outcomes and their acceptance evidence before implementation. For substantial changes, have a requirements reviewer compare the original request and clarifications with the diff, test results, and live evidence before closing the release.
3. Merge the reviewed PR to `main` to authorize its live application release. [Main CI](../.github/workflows/ci.yml) tests the commit-stamped Release build and checks that the ZIP contains the same API assembly. When Main CI succeeds on the resulting push, [Release Products to Azure](../.github/workflows/release.yml) verifies the exact merged commit and downloads the ZIP by immutable artifact ID from that CI run. It verifies the manifest and ZIP digest before Azure login, then seals the application stack what-if. A newer revision of `main` can supersede an earlier release. Release and rehearsal share the Azure concurrency lock.
4. The workflow recomputes the what-if before deployment and requires its hash to match. It stops before applying a plan with deletions, detachments, or uncertain entries. The application stack deploys and reconciles before the workflow publishes the API. Application startup applies the EF Core migrations before serving traffic.
5. Verify the run for the merged commit. Check the stack reconciliation, PostgreSQL role bootstrap, API publish, database-backed `/health`, exact version, and fresh workbook queries. Record the run link and last successful stage. For a passwordless access change, also verify the deployed identity and PostgreSQL authentication configuration.

Download `products-stack` for the plan and reconciliation and `products-release-test-results` for the release checks, tested commit, ZIP digest, and source CI run and artifact IDs. The source Main CI run retains the `api-verification` test reports and the immutable `products-live-package-<attempt>` artifact. After a partial CI rerun, the successful application job's package can come from an earlier attempt of the same run. The separate **Verify live workbook telemetry** job records the verified commit and telemetry status in its summary.

### Recovery

| Signal | Next action | Stop when |
| --- | --- | --- |
| GitHub or Azure access is missing | Restore the required access for the target repository or scope. Record any independent validation already completed. | Access works, or the missing permission is reported before taking dependent actions. |
| The exact Main CI package is missing, expired, ambiguous, or fails verification | Check the package artifact and manifest in the triggering Main CI run. Use a full rerun of that CI run for the current merge when it needs to regenerate the package. | Successful Main CI produces a verified package for the eligible current commit. |
| The commit or plan hash changed, or what-if shows an unexpected delete, detach, or unresolved module | Inspect resource IDs and preview diagnostics. Correct the inputs or dependencies. Use a separately approved plan for intentional removals. | The current merged commit produces a definitive plan without removals. Rerun its release if the cause is resolved. |
| Stack output parsing or reconciliation fails | Inspect the Azure deployment status, operations, and managed resource IDs. Compare with a fresh what-if. | The existing apply is verified or the discrepancy is resolved. Rerun the release for the current merged commit if needed. |
| The stack succeeded but bootstrap, publish, or readiness failed | Identify the last successful step and inspect the bootstrap container or App Service logs for the failing step. Verify live `/health` after recovery. | The step passes or the blocker is identified. The current GitHub workflow has no publish-only continuation. |
| OIDC refresh or a workbook query returns an error other than a timeout | Inspect the login, federated subject, role scope, or query error. Once corrected, run the read-only verifier against the deployed app and workbook. | Authentication and queries succeed, or the remaining error is reported. |
| A workbook query times out or returns zero fresh rows | The verifier polls up to 60 times with 30 seconds between polls. It sends a fresh authenticated probe after every fifth poll with an empty API pane while another poll remains. The hosted step has a 40-minute limit. | All three queries return fresh rows, or the run records the last query results and the failure. |

If deployment passed and only the telemetry job failed, rerun failed jobs for that release in GitHub Actions. The telemetry job checks that the original commit is still live before it probes the API and reads Log Analytics. If a newer release is live, use that release's evidence. [GitHub Actions reruns](https://docs.github.com/en/actions/how-tos/manage-workflow-runs/re-run-workflows-and-jobs)

### Hosted feature acceptance

Main CI runs the [container verification workflow](../.github/workflows/container-preview.yml) for PRs and merged revisions on `main`. It publishes the tested revision on the runner and runs the API and PostgreSQL on a private Docker network. The API binds to runner loopback. GitHub Actions uses only run-owned credentials, data and containers for these checks.

1. Declare feature smoke cases in `engineering/<feature>/acceptance.json`. Each case links its requirement and starts by creating and reading its own fixture. Main CI runs the baseline smoke case and changed feature manifests.
2. Main CI applies the exact candidate SQL, checks the API's migration history, health and revision, and exercises authorized and anonymous access. Migration changes also apply the candidate SQL to a separate database built from the exact base SQL. Feature-specific historical data checks remain in the PostgreSQL integration suite.
3. Link the exact Main CI run in the PR and review its container job summary and `container-preview-results` artifact. The required API gate incorporates container verification.

Azure is reserved for the live release of a successful merge to `main`. Existing preview Azure resources remain under their current ownership. Retirement of those resources requires a separate reviewed removal plan.

### Verify the live release

For a live verification without deployment, run the following from the solution directory in PowerShell 7. Use the App Service HTTPS URL and workbook resource ID from the successful release outputs. Supply an authorized caller key from the secret store in the process environment as `PRODUCTS_TELEMETRY_API_KEY`.

```powershell
Invoke-WebRequest -Uri "$($appUrl.TrimEnd('/'))/health" -TimeoutSec 30
./infra/Verify-ReleaseTelemetry.ps1 -AppUrl $appUrl -WorkbookResourceId $workbookResourceId
```

Expect HTTP 200 with `Healthy`, followed by fresh API requests, PostgreSQL capacity, and PostgreSQL connection results.

## Workload workbook

Open **Azure Monitor → Workbooks** and select **Products workload health** in the workload resource group. The workbook shows App Service health and HTTP 5xx responses, API traffic and latency, exceptions and startup logs, and PostgreSQL capacity, connections, and errors. App Service sends Application Insights telemetry using its managed identity. Workbook viewers need read access to the workbook and its monitoring data. Azure Monitor can take time to ingest logs and metrics after a new deployment.

## AVM-first

Main CI fails with `AVM-001` when a local module creates a resource type with a published Bicep Azure Verified Module. Use a pinned AVM directly or from a local wrapper. The check compares exact Azure resource types without regard to case. It allows `existing` references and types with no published match, including the current workload workbook. [Microsoft AVM resource catalog](https://azure.github.io/Azure-Verified-Modules/indexes/bicep/bicep-resource-modules/)

All Bicep files in the repository are checked as modules, apart from the reviewed [deployment entry points](../governance/avm-first.json) when run as entry points. A file used as a local module is checked even if it is also a deployment entry point. The check covers unreferenced Bicep files and the declared resources of local ARM JSON templates referenced as modules. It uses the official catalog's published **Available** and **Orphaned** records. A catalog download or Bicep inspection failure fails the check.

Run from the repository root with the Bicep CLI on the path. On Windows, pass `--bicep` with the path to the executable if needed.

```sh
python infra/check-avm-first.py
```

## Local validation

Regenerate [Markdown](bicep_readme.md) and [HTML](bicep_report.html) after changing a deployment entrypoint, a Bicep dependency, or documentation inputs. From the solution directory in PowerShell 7 with Bicep CLI 0.49.2 on PATH, run:

```powershell
./infra/Update-BicepDocs.ps1
```

Use `-Check` to detect missing or stale reports without writing to the repository.

Open a PowerShell session at the solution directory with the Bicep CLI on PATH. The first command fetches published modules into the local registry cache. The other two checks run against the cache.

```powershell
bicep restore infra/main.bicep
bicep lint infra/main.bicep --no-restore
bicep build infra/main.bicep --no-restore --stdout | Out-Null
```
