# github-oidc

## Navigation

- [Resource Types](#resource-types)
- [Parameters](#parameters)
- [Outputs](#outputs)
- [Cross-referenced Modules](#cross-referenced-modules)

## Resource Types

| Resource Type | Existing |
| :-- | :-- |
| `Microsoft.Authorization/roleDefinitions@2022-04-01` | No |
| `Microsoft.Resources/resourceGroups@2024-03-01` | No |

## Parameters

| Name | Type | Required | Description |
| :-- | :-- | :-- | :-- |
| `appName` | `string` | Yes | Existing dev Products App Service name. |
| `appResourceGroupName` | `string` | Yes | Existing resource group of the dev Products application and PostgreSQL server. |
| `githubSubjectPrefix` | `string` | No | Immutable GitHub OIDC repository subject prefix. |
| `location` | `string` | No | Region of the dedicated rehearsal resources. |
| `rehearsalResourceGroupName` | `string` | No | Separate resource group for disposable rehearsal stacks and recovery storage. |

### `githubSubjectPrefix`

- Default value: `'repo:SoucianceEqdamRashti@6192200/validateagents@1467993735'`

### `location`

- Default value: `'swedencentral'`

### `rehearsalResourceGroupName`

- Default value: `'rg-products-rehearsal-dev'`

## Outputs

| Name | Type | Description |
| :-- | :-- | :-- |
| `clientId` | `string` | Client ID for the dedicated GitHub rehearsal environment. |
| `principalId` | `string` | Principal ID of the dedicated rehearsal identity. |
| `recoveryAccount` | `string` | Recovery storage account name. |
| `recoveryContainer` | `string` | Recovery blob container name. |
| `rehearsalResourceGroup` | `string` | Resource group for per-run rehearsal stacks. |

## Cross-referenced Modules

| Symbolic Name | Path | Description |
| :-- | :-- | :-- |
| `devAccess` | `./rehearsal-existing-access.bicep` |  |
| `identity` | `br/public:avm/res/managed-identity/user-assigned-identity:0.6.0` | This module deploys a User Assigned Identity. |
| `runtimeAccess` | `./rehearsal-runtime-access.bicep` |  |
