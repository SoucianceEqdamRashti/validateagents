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
| `githubSubjectPrefix` | `string` | Yes | Default OIDC subject prefix reported by the target GitHub repository, including immutable IDs when enabled. |
| `location` | `string` | Yes | Region of the dedicated rehearsal resources. |
| `rehearsalResourceGroupName` | `string` | Yes | Separate resource group for verification server and disposable SQL helpers. |

### `githubSubjectPrefix`

- Min length: 7

## Outputs

| Name | Type | Description |
| :-- | :-- | :-- |
| `clientId` | `string` | Client ID for the dedicated GitHub rehearsal environment. |
| `principalId` | `string` | Principal ID of the dedicated rehearsal identity. |
| `rehearsalResourceGroup` | `string` | Resource group for per-run rehearsal stacks. |

## Cross-referenced Modules

| Symbolic Name | Path | Description |
| :-- | :-- | :-- |
| `devAccess` | `./rehearsal-existing-access.bicep` |  |
| `identity` | `br/public:avm/res/managed-identity/user-assigned-identity:0.6.0` | This module deploys a User Assigned Identity. |
| `runtimeAccess` | `./rehearsal-runtime-access.bicep` |  |
