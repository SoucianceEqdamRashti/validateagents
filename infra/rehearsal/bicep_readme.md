# rehearsal

## Navigation

- [Resource Types](#resource-types)
- [Parameters](#parameters)
- [Outputs](#outputs)
- [Cross-referenced Modules](#cross-referenced-modules)

## Resource Types

| Resource Type | Existing |
| :-- | :-- |
| `Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31` | Yes |

## Parameters

| Name | Type | Required | Description |
| :-- | :-- | :-- | :-- |
| `appResourceGroupName` | `string` | Yes | Resource group containing the existing dev PostgreSQL server and bootstrap identity. |
| `baselineSql` | `string` | Yes | Base64 encoded EF SQL for the schema at the PR base. |
| `bootstrapIdentityName` | `string` | Yes | Name of the existing PostgreSQL bootstrap identity. |
| `candidateSql` | `string` | Yes | Base64 encoded candidate EF migration SQL. |
| `expectedDeletes` | `string` | No | JSON array of product IDs and versions for successful deletes in the hosted cases. |
| `location` | `string` | No | Location of the existing helper subnet. |
| `previewRole` | `string` | Yes | Name of the preview slot PostgreSQL role. |
| `runName` | `string` | Yes | Unique identifier for this workflow attempt, used only for disposable resources. |
| `serverName` | `string` | Yes | Name of the existing private dev PostgreSQL server. |
| `subnetId` | `string` | Yes | Resource ID of the existing private database helper subnet. |

### `expectedDeletes`

- Default value: `'[]'`

### `location`

- Default value: `resourceGroup().location`

### `runName`

- Min length: 5

- Max length: 35

## Outputs

| Name | Type | Description |
| :-- | :-- | :-- |
| `databaseResourceId` | `string` | Resource ID of the database owned by this stack. |

## Cross-referenced Modules

| Symbolic Name | Path | Description |
| :-- | :-- | :-- |
| `accessHelper` | `br/public:avm/res/container-instance/container-group:0.7.0` | This module deploys a Container Instance Container Group. |
| `database` | `br/public:avm/res/db-for-postgre-sql/flexible-server/database:0.1.0` | This module deploys a DBforPostgreSQL Flexible Server Database. |
| `migrationHelper` | `br/public:avm/res/container-instance/container-group:0.7.0` | This module deploys a Container Instance Container Group. |
| `migrationIdentity` | `br/public:avm/res/managed-identity/user-assigned-identity:0.6.0` | This module deploys a User Assigned Identity. |
