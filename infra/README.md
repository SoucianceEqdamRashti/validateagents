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

1. Confirm the repository, intended commit, Azure resource group, and stack. Check that you can open workflow runs, read their logs and artifacts, and dispatch a run when needed. For live checks outside GitHub, confirm Azure CLI access to the target subscription and permission to read the deployed workbook and query its Log Analytics workspace.
2. Record the requested outcomes and their acceptance evidence before implementation. For substantial changes, have a requirements reviewer compare the original request and clarifications with the diff, test results, and live evidence before closing the release.
3. Check CI for the candidate commit. Obtain approval of the reviewed PR plan before merging persistent Azure infrastructure or database schema changes. After merge, wait for [Release Products to Azure](../.github/workflows/release.yml) to finish the automatic what-if for the exact `main` commit that would deploy. To refresh it, dispatch the workflow with the plan hash blank. Read the `products-stack` artifact and record the full preview commit, plan hash, and resource counts. A documentation-only change with no Azure changes needs no deployment.
4. When a deployment is needed, present the plan and obtain approval. Dispatch the workflow on `main` with the reviewed `approved_plan_hash` and `approved_commit`. Set `allow_unmanage` only when the user explicitly approves the identified removals. The release validates the commit and recomputes the plan before applying.
5. Verify the run for the approved commit. Check the stack deployment and reconciliation, PostgreSQL role bootstrap, API publish and database-backed `/health`, OIDC refresh, and the three fresh workbook queries. Record the run link, the last successful stage, and the evidence for each requested outcome. For a change to passwordless access, verify the deployed identity and PostgreSQL authentication configuration as well as live connectivity.

Download `products-release-test-results` from the approved run for the available API test TRX, tested checkout SHA, and live check outcomes.

### Recovery

| Signal | Next action | Stop when |
| --- | --- | --- |
| GitHub or Azure access is missing | Restore the required access for the target repository or scope. Record any independent validation already completed. | Access works, or the missing permission is reported before taking dependent actions. |
| The commit or plan hash changed, or what-if shows an unexpected delete, detach, or unresolved module | Inspect the full resource IDs and preview diagnostics. Correct unresolved inputs or dependencies and rerun what-if. | A definitive plan is available for the intended commit. Obtain fresh approval before applying it. |
| Stack output parsing or reconciliation fails | Inspect the existing Azure deployment by ID and check its provisioning state, operations, and managed resource IDs. Compare with a fresh what-if. | The existing apply is verified or a genuine discrepancy is identified. Apply again only if needed and covered by approval of a fresh plan. |
| The stack succeeded but bootstrap, publish, or readiness failed | Identify the last successful step and inspect the bootstrap container or App Service logs for the failing step. Verify live `/health` after recovery. | The step passes or the blocker is identified. The current GitHub workflow has no publish-only continuation. |
| OIDC refresh or a workbook query returns an error other than a timeout | Inspect the login, federated subject, role scope, or query error. Once corrected, run the read-only verifier against the deployed app and workbook. | Authentication and queries succeed, or the remaining error is reported. |
| A workbook query times out or returns zero fresh rows | Allow the verifier's 30 attempts with 30 seconds between attempts. Both conditions use the same retry budget. | All three queries return fresh rows, or the verifier reports which panes were empty or timed out on the final attempt. |

### Release a branch to dev preview

The [branch preview workflow](../.github/workflows/branch-preview.yml) starts from the workflow on `main` after Main CI succeeds for a same-repository draft PR. It builds and tests the exact PR head in a job outside the Azure environment. The separate deployment job verifies the package digest and publishes the ZIP with Azure Web Apps Deploy targeting the `preview` slot. It holds the shared Azure release concurrency group through the hosted checks and never swaps the slot.

Enable the slot through the reviewed dev stack deployment.

1. Create the `azure-products-preview` GitHub environment with deployment branches restricted to `main`. Generate a distinct probe key. Put it in that environment as the `PRODUCTS_PREVIEW_PROBE_API_KEY` secret and put its SHA-256 digest in the `azure-products` environment variable `PRODUCTS_PREVIEW_PROBE_KEY_HASH`. Preview settings are separate from the live key allowlist.
2. Review and apply the dev stack plan. Start with an empty preview slot, or stop a previously published slot before changing its database target. The `products_preview` database uses its own managed identity and shares the existing private server's compute, storage and connection limits. The bootstrap grants explicit database access to the workload identities and removes the public connection grants. It rolls back if another existing live Entra caller would lose access, either workload could connect to the other database, or the preview identity already has an open live session. The branch workflow checks that the preview bootstrap succeeded before publishing. Future live Entra callers need an explicit database grant. Restoring PostgreSQL permissions requires a separate reviewed rollback after stopping the preview slot and removing its database access.
3. Configure the preview environment with `AZURE_CLIENT_ID` from the `previewPublisherClientId` deployment output, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `AZURE_RESOURCE_GROUP`, and `PRODUCTS_APP_NAME` from `appName`. An Azure operator with role management rights uses the Azure Stack Tool to preview and apply [preview-access.bicep](github-oidc/preview-access.bicep) as the `products-preview-access` stack. Supply `appName` and `previewPublisherPrincipalId` from the dev stack outputs. The publisher has Website Contributor on the parent dev app as required by the tested deployment action. Keep its credentials in the trusted deployment job and the target fixed to `preview`.
4. Open or update a draft PR that includes the current `main` base. Wait for Main CI and **Release Products branch preview**. The standing approval covers application packages for this slot. The workflow runs the existing read-only Azure preflight and checks that the preview database bootstrap succeeded. It rechecks the draft head and base immediately before publishing. To retry a failed or superseded preview, rerun Main CI for the current draft revision.
5. Open the **Products branch preview** job summary for the slot URL, exact version, database-backed readiness, baseline authentication probes, and feature case results. Use the hashed ZIP and test artifacts for commit-bound evidence. Keep only synthetic data in the preview database.

Download `products-preview-test-results` for the available API test TRX and tested branch SHA. The `products-preview-checks` artifact contains the preview summary.

### Hosted feature acceptance

1. **Draft and qualify.** Open a same-repository draft PR to `main`. Finish local qualification and let normal PR CI trigger the preview. An independent project approval, where required, belongs to the subsequent PR review. The feature's requirements and verification specification identify the Azure acceptance cases before implementation.
2. **Verify the feature on Azure.** Add or update `engineering/<feature>/acceptance.json` in the same PR. Each bounded case links one requirement ID from the feature's `requirements.md` to an ordered array of exact expected HTTP statuses. Begin with an authenticated `create` and `read` so the runner proves ownership before touching the fixture. The remaining actions are `read`, `update`, or `delete`. Set `anonymous` to exercise unauthenticated calls and `precondition` to `current` or `stale` for conditional writes. The runner generates the fixture name and payload and pins requests to the preview slot. Reviewers assess whether the cases cover the changed behavior. Each run owns unique fixture names. Where the product contract provides deletion, include cleanup and verify the outcome. Without a supported cleanup operation, record that the run leaves synthetic fixtures in the preview database. [Update acceptance example](../engineering/PROD-03-update-product/acceptance.json)
3. **Attach current evidence before requesting review.** Run `python scripts/hosted-preview.py review <pr-number>` from the app checkout. It checks the current head and base against the trusted run behind `products/azure-preview` and prints Markdown for the PR description. Link that run and summarize the hosted outcomes in the PR. A new head or base needs fresh evidence. A historical result remains valid for the SHA and base it names after another run reuses the slot.
4. **Rehearse schema migrations in Actions.** After Main CI succeeds for the exact draft head and base, the trusted workflow on main builds the preview package and EF migration SQL outside the Azure environment. The Azure job checks those digests, captures the original preview package, and seals the temporary stack what-if. It applies the stack only when a fresh plan still creates exactly the run-owned database, migration identity and two private helpers. Mixed infrastructure and application changes retain the separate sandbox review path.

#### Automatic migration rehearsal

The run-owned database is a child resource of the existing private dev PostgreSQL server. The helper subnet provides private connectivity, and the scoped migration identity applies the baseline schema, seeds synthetic historical data, and applies the candidate SQL. The existing preview slot temporarily connects to that database. A PowerShell Actions step issues the committed HTTP requests, and a separate read-only PostgreSQL check verifies preserved history and any expected durable deletion events.

The workflow holds the existing release concurrency lock through teardown. It restores the original ZIP and proves the original revision is active before reattaching the default preview database. It verifies the original slot health and binding, removes the scoped PostgreSQL role, deletes the stack with the delete-resources policy, and checks that the database and helpers are gone. Readiness is green only after all of these checks succeed. The run summary and Actions artifact retain the exact head, base, plan and SQL digests, and HTTP results. Recovery packages and raw stack results are excluded from the review artifact.

#### Rehearsal access bootstrap

The subscription deployment stack products-github-rehearsal-access owns the GitHub identity, grants, rehearsal resource group, and recovery storage. Its [Bicep entrypoint](github-oidc/rehearsal-access.bicep) is used for this setup independently of the application deployment stack.

Review the subscription-scope what-if with the repository Azure Stack Tool. Supply the existing dev app name and resource group, and use detachAll for the access stack. Apply only the reviewed plan for the exact revision. The dedicated identity can manage per-run stacks and helpers in the separate rehearsal resource group. Its remaining grants cover nested deployments in the app group, database child operations on the one dev PostgreSQL server, joining the named helper subnet, attaching the existing dev bootstrap identity, deploying through the existing dev App Service, and blob access to the recovery container. Review the PostgreSQL child-resource grant and the ability to attach the dev database administrator explicitly. The temporary stack checks resource IDs and the allowed operations before application and deletion.

Configure the GitHub environment azure-products-rehearsal with deployment branches restricted to main. Map the stack outputs clientId, rehearsalResourceGroup, recoveryAccount, and recoveryContainer to AZURE_CLIENT_ID, AZURE_REHEARSAL_RESOURCE_GROUP, PRODUCTS_REHEARSAL_RECOVERY_ACCOUNT, and PRODUCTS_REHEARSAL_RECOVERY_CONTAINER. Set AZURE_SUBSCRIPTION_ID, AZURE_TENANT_ID, AZURE_RESOURCE_GROUP, and PRODUCTS_APP_NAME to the existing dev values. The workflow generates a masked probe key for each rehearsal and restores the original probe digest during teardown.

The recovery container requires Entra authentication and is reachable by the GitHub-hosted runner. The workflow removes its recovery files after successful teardown. If a timeout or cancellation interrupts teardown, dispatch Release Products branch preview from main as the repository owner with the interrupted rehearsal run ID. Recovery verifies the saved state and reuses the release lock. It preserves any newer preview build and does not issue readiness success for the interrupted run.

Standing draft authorization covers disposable evaluation resources. Obtain explicit approval of the exact reviewed plan before merging changes to persistent Azure infrastructure or database schema, publishing live, or promoting a slot.

Automatic preview packages verify the database migration history at startup. A new, reset, or behind preview database causes startup to fail until its schema has been prepared through the approved path. This includes pending migrations already merged to `main`. Azure bootstrap creates and isolates the preview database. Prepare its application schema through the approved migration path before using a fresh database for the first pilot.

Use the evidence verifier for the draft handoff. If making hosted verification a required merge check, require up-to-date branches and bind that check to a trusted workflow that verifies the run and its evidence.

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
