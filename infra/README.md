# Products API infrastructure

[main.bicep](main.bicep) targets an existing Azure resource group and uses pinned Azure Verified Modules from the public Bicep registry. It defines a Linux App Service for .NET 10, PostgreSQL 17 Flexible Server, the `products` database, and a virtual network with separate delegated subnets. App Service connects to PostgreSQL using private DNS and TLS with hostname verification. The API endpoint is public over HTTPS.

The template uses an App Service Basic B1 plan by default and Standard S1 in dev when branch previews are enabled. A single burstable PostgreSQL B1ms server uses 32 GiB of storage, one zone and local backup redundancy. Supply the workload owner and cost center at deployment time. The location defaults to the resource group's location.

## Database authentication

App Service uses its system-assigned managed identity to acquire Microsoft Entra access tokens for PostgreSQL. Npgsql renews these tokens for the connection pool. The application's PostgreSQL role needs rights on the application database because EF Core applies migrations during startup.

PostgreSQL accepts Microsoft Entra authentication only. A one-shot Azure Container Instance in a dedicated delegated subnet uses a separate user-assigned identity as the PostgreSQL Entra administrator. It registers the App Service principal by object ID, creates the `products` database if needed, and grants the app connection and schema-creation rights. The App Service is a regular database role and owns the tables it creates. The bootstrap subnet uses a NAT gateway for outbound connectivity.

For an existing password-based deployment, arrange a maintenance window and transfer table ownership before cutover. Enable the App Service system-assigned identity and add an Entra PostgreSQL administrator while keeping password access during the handover. From a client on the private network, register the app object ID under its App Service name as a regular PostgreSQL role. Have the existing database owner transfer `public."Products"` and `public."__EFMigrationsHistory"` to that role. PostgreSQL requires the operator to be able to assume the new owner role and the new owner to have `CREATE` on the schema. The bootstrap validates the existing table ownership when the release switches to Entra-only authentication.

## GitHub Actions release

Run the [GitHub OIDC bootstrap](github-oidc/README.md) once and apply the reviewed live infrastructure before the first release. Configure the `azure-products` environment for `main` with `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `AZURE_RESOURCE_GROUP`, and `AZURE_STACK_NAME`. Use the existing live stack and the bootstrap identity outputs.

Store the dedicated telemetry caller key as `PRODUCTS_TELEMETRY_API_KEY` in the environment. The workflow verifies its SHA-256 digest against the active App Service settings before publishing. Rotate a caller key by adding the new digest in a reviewed infrastructure update, switching the caller to the new key, and removing the old digest in a subsequent reviewed update. For the telemetry caller, update the GitHub secret after applying the new digest.

### Release sequence

1. Merge the reviewed PR to `main` to authorize publication of its live API build. [Main CI](../.github/workflows/ci.yml) verifies the merged revision and retains the tested ZIP, candidate migration SQL and their digests. The Docker job verifies that immutable ZIP and SQL before Main CI can succeed.
2. [Release Products to Azure](../.github/workflows/release.yml) admits only successful CI from the current merged commit. It verifies that Docker completed against the exact release ZIP from Main CI before authenticating to Azure. It then verifies the ZIP digest again, resolves the existing managed App Service and workbook, and checks the configured probe key. It checks `main` again immediately before publishing.
3. The workflow records the deployment start time and publishes the package to the live App Service. API startup applies EF Core migrations. The release checks PostgreSQL-backed health and the exact revision.
4. The post-deployment health job observes that release and fails if Azure reports App Service startup or host failures, application exceptions, error-level logs, or unexpected HTTP responses. The job verifies that Azure received fresh telemetry for its health probes before it can pass.

Pushes to `main` always produce a verified package. Azure publication requires a change to the API project, a shared build input, infrastructure source or the stack scripts. Documentation, HTTP examples, tests, and CI configuration can merge without publishing to Azure. The [release input classifier](Test-LiveReleaseInputChange.ps1) defines the paths.

When a merge has no qualifying changes of its own, the release compares against the revision served by the verified live App Service. This preserves application or infrastructure changes from an earlier merge whose release was superseded. The scope check reads the live target without creating a deployment record and records the live revision when no publication is needed. Infrastructure changes still use the separately reviewed stack apply. If the deployed revision cannot be confirmed, the scope check fails before publication.

For a publication run, download `products-release-test-results` for the tested commit, ZIP digest, source CI run, ZIP and Docker attestation artifact IDs, deployment start, live target verification, health and version results. The separate **Verify live Azure release health** job records the applicable observation and telemetry outcomes. A partial CI rerun can reuse a successful package from an earlier attempt of the same CI run.

### Update live infrastructure and configuration

For live Bicep, authentication, or application-setting changes, use the [Azure Deployment Stack workflow](../azure-stack-tool/README.md) in PowerShell with a reviewed plan for the exact live scope. Apply the required infrastructure changes before merging a package that depends on them. Validate the existing PostgreSQL bootstrap and app role when executing live database infrastructure changes.

### Recovery

| Signal | Next action |
| --- | --- |
| The exact CI package or Docker attestation is unavailable or fails verification | Check the artifacts and the Docker job in the triggering Main CI run. Retry the Docker job if it needs to recheck the same ZIP. Use a full CI rerun if the package needs regeneration. |
| Live target verification fails | Check the successful deployment stack, its managed App Service and workbook, and the active telemetry caller digest. Use the reviewed live infrastructure procedure for corrections. |
| Publish or readiness fails | Inspect the App Service startup logs, the application migration result and live `/health`. Rerun the release for the current merge after correcting the cause. |
| Live release health fails after a successful publish | Inspect the reported category counts and the workload workbook for the release window. Investigate failures or restore missing telemetry before treating the release as verified. Rerun the failed job only while the original commit still serves traffic. |

### Hosted feature acceptance

Main CI runs the [container verification workflow](../.github/workflows/container-preview.yml) for PRs and merged revisions on `main`. It verifies the CI package digest and runs that package with PostgreSQL on a private Docker network. On main this is the same ZIP selected for Azure publication. The API binds to runner loopback. GitHub Actions uses only run-owned credentials, data and containers for these checks.

1. Declare feature smoke cases in `engineering/<feature>/acceptance.json`. Each case links its requirement. CRUD cases create and read their own fixtures. The standing approval case creates a covered product, checks invisibility, approves through a second synthetic identity, and verifies the active product. Main CI runs the standing smoke manifests and changed feature manifests.
2. Main CI applies the exact candidate SQL, checks the API's migration history, health and revision, and exercises authorized and anonymous access. Migration changes also apply the candidate SQL to a separate database built from the exact base SQL. Feature-specific historical data checks remain in the PostgreSQL integration suite.
3. Link the exact Main CI run in the PR and review its container job summary and per-attempt container results artifact. The required API gate incorporates container verification.

Azure is reserved for the live release of a successful merge to `main`. Existing preview Azure resources remain under their current ownership. Retirement of those resources requires a separate reviewed removal plan.

### Verify the live release

The post-deployment gate queries the deployed App Service and Application Insights resource from the recorded deployment start through a bounded observation window. It checks for startup and host errors, application exceptions, error-level logs, and HTTP `5xx` responses. The gate also requires anonymous `/health` to return `200 Healthy` and `/version` to return `200` with the exact deployed commit. Product `4xx` responses can be ordinary client or domain outcomes. The health verification makes no product API calls.

The verifier observes for two minutes before probing health and version at the end of the window. It allows at least five minutes for ingestion after the window closes and requires fresh Azure Monitor records for its uniquely identified probes. Missing or partial telemetry fails the gate as unverified. The result covers events available in Azure Monitor within the bounded wait. The job reports aggregate log observations. A single HTTP failure may appear in both App Service and Application Insights. Inspect the workbook for individual events.

To recheck a live release without deployment, use PowerShell 7 with Azure read and Log Analytics query access. Download `live-checks.json` from the exact release and supply its recorded endpoint, resource IDs, deployment start and commit.

```powershell
$release = Get-Content -Raw ./live-checks.json | ConvertFrom-Json
./infra/Verify-ReleaseTelemetry.ps1 -AppUrl $release.endpoint -WorkbookResourceId $release.workbookResourceId `
    -AppResourceId $release.appResourceId -InsightsResourceId $release.insightsResourceId `
    -DeploymentStarted $release.releaseStarted -ExpectedCommit $release.expectedCommit
```

## Workload workbook

Open **Azure Monitor → Workbooks** and select **Products workload health** in the workload resource group. The workbook shows App Service health and HTTP 5xx responses, API traffic and latency, exceptions and startup logs, and PostgreSQL capacity, connections, and errors. App Service sends Application Insights telemetry using its managed identity. Workbook viewers need read access to the workbook and its monitoring data. Azure Monitor can take time to ingest logs and metrics after a new deployment.

## AVM-first

Main CI fails with `AVM-001` when a local module creates a resource type with a published Bicep Azure Verified Module. Use a pinned AVM directly or from a local wrapper. The check compares exact Azure resource types without regard to case. It allows `existing` references and types with no published match, including the current workload workbook. [Microsoft AVM resource catalog](https://azure.github.io/Azure-Verified-Modules/indexes/bicep/bicep-resource-modules/)

All Bicep files in the repository are checked as modules, apart from the reviewed [deployment entry points](../governance/avm-first.json) when run as entry points. A file used as a local module is checked even if it is also a deployment entry point. The check covers unreferenced Bicep files and the declared resources of local ARM JSON templates referenced as modules. It uses the official catalog's published **Available** and **Orphaned** records. A catalog download or Bicep inspection failure fails the check.

Run from the repository root with the Bicep CLI on the path. On Windows, pass `-Bicep` with the path to the executable if needed.

```powershell
./infra/Test-AvmFirst.ps1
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
