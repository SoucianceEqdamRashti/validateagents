# infra

## Navigation

- [Resource Types](#resource-types)
- [Parameters](#parameters)
- [Outputs](#outputs)
- [Cross-referenced Modules](#cross-referenced-modules)

## Resource Types

_No resources are declared in this module._

## Parameters

| Name | Type | Required | Description |
| :-- | :-- | :-- | :-- |
| `costCenter` | `string` | Yes | Cost center for the workload. |
| `environmentName` | `string` | No | Environment used in resource names and tags. |
| `location` | `string` | No | Azure region for the workload resources. |
| `owner` | `string` | Yes | Owner responsible for the workload. |
| `postgresPassword` | `securestring` | Yes | PostgreSQL administrator password. Supply it from an existing Key Vault in a Bicep parameter file. |

### `costCenter`

- Min length: 1

### `environmentName`

- Default value: `'dev'`

- Allowed values: `dev`, `prod`, `test`

### `location`

- Default value: `resourceGroup().location`

### `owner`

- Min length: 1

### `postgresPassword`

- Secure: Yes

## Outputs

| Name | Type | Description |
| :-- | :-- | :-- |
| `appUrl` | `string` |  |
| `postgresHost` | `string` |  |

## Cross-referenced Modules

| Symbolic Name | Path | Description |
| :-- | :-- | :-- |
| `app` | `br/public:avm/res/web/site:0.24.0` | This module deploys a Web or Function App. |
| `connectionString` | `br/public:avm/res/key-vault/vault/secret:0.1.2` | This module deploys a Key Vault Secret. |
| `identity` | `br/public:avm/res/managed-identity/user-assigned-identity:0.6.0` | This module deploys a User Assigned Identity. |
| `network` | `br/public:avm/res/network/virtual-network:0.10.2` | This module deploys a Virtual Network (vNet). |
| `plan` | `br/public:avm/res/web/serverfarm:0.7.1` | This module deploys an App Service Plan. |
| `postgres` | `br/public:avm/res/db-for-postgre-sql/flexible-server:0.16.2` | This module deploys a DBforPostgreSQL Flexible Server. |
| `postgresDns` | `br/public:avm/res/network/private-dns-zone:0.8.1` | This module deploys a Private DNS zone. |
| `vault` | `br/public:avm/res/key-vault/vault:0.14.3` | This module deploys a Key Vault. |
