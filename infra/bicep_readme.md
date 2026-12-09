# infra

## Navigation

- [Resource Types](#resource-types)
- [Parameters](#parameters)
- [Outputs](#outputs)
- [Cross-referenced Modules](#cross-referenced-modules)

## Resource Types

| Resource Type | Existing |
| :-- | :-- |
| `Microsoft.Authorization/roleAssignments@2022-04-01` | No |
| `Microsoft.ContainerInstance/containerGroups@2023-05-01` | No |
| `Microsoft.Insights/components@2020-02-02` | No |
| `Microsoft.Network/natGateways@2024-05-01` | No |
| `Microsoft.Network/publicIPAddresses@2024-05-01` | No |
| `Microsoft.OperationalInsights/workspaces@2023-09-01` | No |
| `Microsoft.Web/sites/config@2024-11-01` | No |
| `Microsoft.Web/sites/slots/config@2024-11-01` | No |
| `Microsoft.Web/sites/slots@2024-11-01` | Yes |
| `Microsoft.Web/sites@2024-11-01` | Yes |

## Parameters

| Name | Type | Required | Description |
| :-- | :-- | :-- | :-- |
| `apiKeyHashes` | `array` | No | Lowercase SHA-256 hex digests of the Products API keys to allow. An empty array denies all Products API requests. |
| `bootstrapPrincipalId` | `string` | No | Object ID of the existing database bootstrap identity. Release previews supply it so Azure can resolve the PostgreSQL administrator resource ID. |
| `costCenter` | `string` | Yes | Cost center for the workload. |
| `environmentName` | `string` | No | Environment used in resource names and tags. |
| `githubSubjectPrefix` | `string` | Yes | Default OIDC subject prefix reported by the target GitHub repository for the dev preview publishing identity. |
| `location` | `string` | No | Azure region for the workload resources. |
| `owner` | `string` | Yes | Owner responsible for the workload. |
| `previewCutoverPrincipalId` | `string` | No | Verified preview identity object ID to retain in the preview slot cutover tag. |
| `previewProbeKeyHash` | `string` | No | SHA-256 digest for the dev preview slot probe. Leave empty to disable branch preview infrastructure. |
| `useGeneralPurposePostgres` | `bool` | No | Use the two-vCore General Purpose PostgreSQL SKU for the isolated delivery canary. |
| `verificationServerName` | `string` | No | Name of the separately provisioned PostgreSQL verification server for the dev preview slot. |

### `apiKeyHashes`

- Default value: `[]`

### `bootstrapPrincipalId`

- Default value: `''`

### `costCenter`

- Min length: 1

### `environmentName`

- Default value: `'dev'`

- Allowed values: `dev`, `prod`, `test`

### `githubSubjectPrefix`

- Min length: 7

### `location`

- Default value: `resourceGroup().location`

### `owner`

- Min length: 1

### `previewCutoverPrincipalId`

- Default value: `''`

### `previewProbeKeyHash`

- Default value: `''`

### `useGeneralPurposePostgres`

- Default value: `false`

### `verificationServerName`

- Default value: `''`

## Outputs

| Name | Type | Description |
| :-- | :-- | :-- |
| `appName` | `string` |  |
| `appUrl` | `string` |  |
| `databaseBootstrapName` | `string` |  |
| `postgresHost` | `string` |  |
| `previewDatabaseBootstrapName` | `string` |  |
| `previewPublisherClientId` | `string` |  |
| `previewPublisherPrincipalId` | `string` |  |
| `previewSlotResourceId` | `string` |  |
| `workbookResourceId` | `string` |  |

## Cross-referenced Modules

| Symbolic Name | Path | Description |
| :-- | :-- | :-- |
| `app` | `br/public:avm/res/web/site:0.24.0` | This module deploys a Web or Function App. |
| `identity` | `br/public:avm/res/managed-identity/user-assigned-identity:0.6.0` | This module deploys a User Assigned Identity. |
| `network` | `br/public:avm/res/network/virtual-network:0.10.2` | This module deploys a Virtual Network (vNet). |
| `plan` | `br/public:avm/res/web/serverfarm:0.7.1` | This module deploys an App Service Plan. |
| `postgres` | `br/public:avm/res/db-for-postgre-sql/flexible-server:0.16.2` | This module deploys a DBforPostgreSQL Flexible Server. |
| `postgresDns` | `br/public:avm/res/network/private-dns-zone:0.8.1` | This module deploys a Private DNS zone. |
| `previewPublisher` | `br/public:avm/res/managed-identity/user-assigned-identity:0.6.0` | This module deploys a User Assigned Identity. |
| `workbook` | `./workbook.bicep` |  |
