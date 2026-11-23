# Products API infrastructure

[main.bicep](main.bicep) targets an existing Azure resource group and uses pinned Azure Verified Modules from the public Bicep registry. It defines a Linux App Service for .NET 10, PostgreSQL 17 Flexible Server, the `products` database, and a virtual network with separate delegated subnets. App Service connects to PostgreSQL using private DNS and TLS with hostname verification. The API endpoint is public over HTTPS.

The template uses an App Service Basic B1 plan and a burstable PostgreSQL B1ms server with 32 GiB of storage. PostgreSQL uses a single zone and local backup redundancy. Supply the workload owner and cost center at deployment time. The location defaults to the resource group's location.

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

1. Push to `main`. [Release Products to Azure](../.github/workflows/release.yml) runs what-if automatically. To refresh a preview, dispatch the workflow with the plan hash blank.
2. Review the plan artifact. Copy the plan hash and full commit SHA from the run summary. Review any detaches or uncertain changes before setting the acknowledgement input.
3. Manually run the workflow on `main` with the reviewed `approved_plan_hash` and `approved_commit`. If `main` advanced or the plan changed, review a fresh preview. The approved run deploys the stack, waits for database bootstrap, publishes the API, verifies `/health`, and checks fresh workbook telemetry.

## Workload workbook

Open **Azure Monitor → Workbooks** and select **Products workload health** in the workload resource group. The workbook shows App Service health and HTTP 5xx responses, API traffic and latency, exceptions and startup logs, and PostgreSQL capacity, connections, and errors. App Service sends Application Insights telemetry using its managed identity. Workbook viewers need read access to the workbook and its monitoring data. Azure Monitor can take time to ingest logs and metrics after a new deployment.

## Local validation

Regenerate [Markdown](bicep_readme.md) and [HTML](bicep_report.html) after changing a deployment entrypoint, a Bicep dependency, or documentation inputs. From the solution directory in PowerShell 7 with Bicep CLI 0.49.2 on PATH, run:

```powershell
./infra/Update-BicepDocs.ps1 -EntryPoint ./infra/main.bicep
```

Use `-Check` to detect missing or stale reports without writing to the repository.

Open a PowerShell session at the solution directory with the Bicep CLI on PATH. The first command fetches published modules into the local registry cache. The other two checks run against the cache.

```powershell
bicep restore infra/main.bicep
bicep lint infra/main.bicep --no-restore
bicep build infra/main.bicep --no-restore --stdout | Out-Null
```
