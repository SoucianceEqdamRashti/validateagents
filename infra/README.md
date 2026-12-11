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
4. The workflow reuses the prior successful ARM deployment only when the live what-if shows a definitive unchanged stack, the managed resource set and stack version match, and the compiled template, effective parameters, and application outputs match the prior deployment. Otherwise it recomputes the what-if before apply and requires its hash to match. It stops before applying a plan with deletions, detachments, or uncertain entries. Application startup applies the EF Core migrations before serving traffic on either path.
5. Verify the run for the merged commit. Check the stack reconciliation, PostgreSQL role bootstrap, API publish, database-backed `/health`, exact version, and fresh workbook queries. Record the run link and last successful stage. For a passwordless access change, also verify the deployed identity and PostgreSQL authentication configuration.

Download `products-stack` for the plan and phase timings and `products-release-test-results` for the release checks, tested commit, ZIP digest, and source CI run and artifact IDs. The release report records whether the stack was applied or reused and when the exact API revision passed readiness. The source Main CI run retains the `api-verification` test reports and the immutable `products-live-package-<attempt>` artifact. After a partial CI rerun, the successful application job's package can come from an earlier attempt of the same run. The separate **Verify live workbook telemetry** job records the verified commit and telemetry status in its summary. The sandbox also samples native PostgreSQL metrics for timing comparison while the workbook check runs.

### Verify the release efficiency paths

1. Run the mocked stack and telemetry tests. Check that changed resources, diagnostics, missing prior outputs, and stale deployment evidence prevent reuse. Verify that native metrics alone cannot pass the workbook gate.
2. Run the exact draft through the isolated delivery sandbox. On a fresh sandbox, confirm the release report says `stackMode: applied` and records version, database-backed readiness, and workbook success.
3. Keep the same sandbox and repeat with the same template and parameters. Confirm `stackMode: reused`, the stack's deployment ID stays the same, and the API deployment, bootstrap, health, and revision checks still pass. Compare the recorded preview, apply, and reconciliation timings across runs.
4. Compare `apiReadyAt` with the telemetry job's completion. Read the native metric and workbook first-observed times from the telemetry log. Record any native metric probe that failed or returned no fresh data. Remove the sandbox and verify cleanup before closing the rehearsal.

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

### Release a branch to dev preview

The [branch preview workflow](../.github/workflows/branch-preview.yml) runs from `main` after Main CI succeeds for an exact same-repository draft PR. Application and migration changes share one Azure job and the same release lock as live deployments. Mixed infrastructure changes use separate review.

1. Package jobs test the exact draft and generate idempotent EF SQL for the base and candidate outside the Azure environment.
2. The Azure job checks the fixed private PostgreSQL binding, the recorded cutover identity, package and SQL digests, and exact PR head and base. It requires a reviewed what-if that creates exactly one run-owned private SQL helper. It stops the preview slot and checks for remaining client sessions before resetting the verification schema. The helper uses a verification-only Entra administrator for reset and a separate restricted PostgreSQL identity for candidate SQL.
3. The workflow initializes the old schema, seeds synthetic historical data when the feature cases require it, applies the candidate SQL, and publishes the draft to `preview`. It checks database-backed health, exact version, anonymous rejection, the declared API cases, and PostgreSQL state.
4. The workflow removes the SQL helper and verifies the removal before reporting success. The successful draft build and synthetic data remain on the slot until the next run. A failed verification stops the slot. The subsequent run starts by resetting the schema again.

Download `products-preview-test-results` for the tested commit and API results. The `products-preview-checks` artifact records the exact head, base and outcomes with package, SQL and helper plan digests. The release lock prevents concurrent preview builds and live releases from modifying the slot.

### Hosted feature acceptance

1. **Draft and qualify.** Open a same-repository draft PR to `main`. Finish local qualification and let normal PR CI trigger the hosted verification. The feature requirements and verification specification identify the Azure cases.
2. **Declare the API cases.** Add or update `engineering/<feature>/acceptance.json` in the same PR. Each bounded case links one requirement ID and lists exact HTTP statuses. Begin with authenticated `create` and `read` to prove fixture ownership. Remaining actions are `read`, `update`, or `delete`. Use `anonymous` for unauthorized calls and `precondition` set to `current` or `stale` for conditional writes. The runner creates synthetic fixture payloads. [Update acceptance example](../engineering/PROD-03-update-product/acceptance.json)
3. **Attach current evidence before requesting review.** Run `python scripts/hosted-preview.py review <pr-number>` to verify the successful trusted run behind `products/azure-preview`. Link the result in the PR and describe what passed. An updated head or base needs fresh evidence. Rerunning Main CI for the exact current revision retries the hosted workflow.

### Qualify a change to the Azure delivery path

When a change affects the runner, identity, network, deployment target, package transport, or database binding, qualify that path before relying on it for application feature verification. Run the proposed path in GitHub Actions with its intended identity and an isolated Azure target. The regular feature rehearsal runs the trusted workflow from `main` and qualifies that version of the delivery path. Use the separate sandbox review path for proposed infrastructure or workflow changes. Record qualification as pending when the sandbox route is unavailable.

Record which package and SQL inputs were verified, whether the actual ZIP upload succeeded, whether the deployed version and PostgreSQL-backed health checks passed, and whether the temporary resources were removed. Role assignments, Bicep snapshot validation, and Azure what-if are useful preflight evidence. The hosted checks establish that those settings work together. Keep the clean-up proof and the distinction between recorded events and verified external delivery in the PR.

Use `./infra/Invoke-ProductsDeliverySandbox.ps1 -Repository <owner/repo> -PullRequest <number> -Subscription <subscription-id>` for an isolated delivery rehearsal. It starts in Sweden Central and advances through North Europe and West Europe only after the terminal Azure deployment records eligible App Service or PostgreSQL capacity errors. Each attempt creates the entire workload in one region and removes the failed sandbox before continuing. Use `-StartRegion` to resume after a separately verified capacity failure and cleanup. The draft, base, and required CI must match the admitted revision.

The operator needs Azure permission to create the disposable sandbox group and its scoped credentials and GitHub permission to manage the temporary environment and the reserved `products-delivery-sandbox-lock` tag. The tag prevents overlapping uses of the sandbox. Keep the checkout and process available while the rehearsal runs. If interrupted after dispatch, check the exact run and the group's `CanaryPilot` tag. Remove the lock only after all matching runs are terminal and the group and temporary environment are absent. A package, application, telemetry, authorization, policy or ambiguous failure ends the rehearsal for diagnosis.

The rehearsal identity can publish on the parent Products App Service. The trusted workflow's explicit preview slot target, environment branch policy, and verified database binding are the isolation controls for the rehearsal.

When the trusted preview reports **Separate Azure sandbox rehearsal required**, use **Release Products branch preview** from `main` to record the separate rehearsal after cleanup. Provide the draft PR number, the advisory run, the successful canary run, and the successful cleanup run. Before selecting **cleanup_verified**, a maintainer verifies the sandbox deployment and its corresponding cleanup and independently confirms both Azure pilot groups are absent. The workflow checks the current head and base, GitHub job results, the package and release report, and that the canary used the trusted release workflow and deployment inputs. It links the retained evidence from `products/azure-preview`. A changed head or base needs a new rehearsal. This status records sandbox delivery qualification. The review still records the scope of any hosted feature cases and migration rehearsal.

### Provision the verification environment

The dedicated preview slot, verification PostgreSQL server, helper resources, and preview-scoped identities and access have standing authorization. Verify the exact affected scopes and seal the what-if before applying. Split any live changes out of a preview plan. A plan that touches shared application infrastructure qualifies for standing authorization only when its effects are demonstrably limited to preview.

1. Preview and apply the [verification stack](verification/main.bicep) as `products-verification-dev` in the rehearsal resource group. Use the existing dev app group for the private network and the dedicated rehearsal principal ID for scoped helper access. The first plan provisions two managed identities and their role assignments. Use the observed Entra object ID of `id-products-verification-db` to preview the database phase. The server stays private and uses its own DNS zone linked to the dev VNet. The SQL helper creates the fixed database `products_verification` on first use and owns its resettable schema.
2. Update the [access stack](github-oidc/rehearsal-access.bicep) to the reviewed permissions. Its cutover plan must explicitly remove the old app resource group deployment assignment, database child operations, access to the application PostgreSQL bootstrap identity, and recovery blob role. It preserves recovery storage and its data. Confirm the full IDs and the stack removal policy in the what-if. Verify the rehearsal identity can manage its helper and access the preview slot while application-server administration is gone.
3. Set `PRODUCTS_VERIFICATION_SERVER` to the verification stack server name in `azure-products-rehearsal`. Preview the sticky settings and legacy bootstrap changes with the preview slot stopped. The one-time cutover disables the old preview login and preserves the legacy database and live access. During live releases, the application stack preserves the verified sticky binding and cutover tag. An optional `PRODUCTS_VERIFICATION_SERVER` in `azure-products` must match that binding. The verification stack owns the server and its identities.
4. After verifying that the old login for the preview slot identity is disabled and the fixed verification binding is sticky, record that slot's managed identity **object ID** in the `ProductsPreviewCutoverPrincipalId` tag on the preview slot. Only an authorized Azure operator should write this tag. The rehearsal identity can read the slot and has no tag write permission. The hosted job compares the tag with the current identity and checks the sticky binding on every run. If a redeployment removes the tag or replaces the identity, verify the old server has no login access for the current identity before writing the tag again.
5. Restrict the `azure-products-rehearsal` environment to `main`. Configure `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `AZURE_RESOURCE_GROUP`, `PRODUCTS_APP_NAME`, and `AZURE_REHEARSAL_RESOURCE_GROUP` in that environment. Kudu publishing requires the app-level publish permission. The access stack grants this permission on the Products App Service, which permits publishing to the live app as well as the preview slot. Apply changes to this grant through the live-impact approval process. The trusted rehearsal workflow targets `preview` and generates its own probe key. Hosted verification runs automatically.

If a runner is interrupted, check the exact run-owned SQL helper stack and remove it only after confirming its members. A failed run cannot issue readiness success. The next eligible run checks the binding, stops the slot and waits for database sessions to drain before another reset.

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
