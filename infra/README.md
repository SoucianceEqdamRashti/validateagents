# Products API infrastructure

[main.bicep](main.bicep) targets an existing Azure resource group and uses pinned Azure Verified Modules from the public Bicep registry. It defines a Linux App Service for .NET 10, PostgreSQL 17 Flexible Server, the `products` database, and a virtual network with separate delegated subnets. App Service connects to PostgreSQL using private DNS and TLS with hostname verification. The API endpoint is public over HTTPS.

The template uses an App Service Basic B1 plan and a burstable PostgreSQL B1ms server with 32 GiB of storage. PostgreSQL uses a single zone and local backup redundancy. Supply the workload owner and cost center at deployment time. The location defaults to the resource group's location.

## Credentials and application startup

Supply `postgresPassword` through `az.getSecret(subscriptionId, resourceGroupName, vaultName, secretName)` in a deployment-specific Bicep parameter file. The existing source vault must allow ARM template deployment, and the deployment identity needs permission to retrieve its secret for deployment. The deployment identity also needs permission to create role assignments on the workload vault's secret.

The workload vault stores the full connection string. App Service reads it through its user-assigned managed identity, which has Secrets User access scoped to that secret. The vault uses its public endpoint with Azure RBAC. PostgreSQL uses private access. The API uses the PostgreSQL administrator login because its current startup applies EF Core migrations.

Publishing the API binaries is separate from provisioning. Publish after the App Service Key Vault reference resolves.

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
