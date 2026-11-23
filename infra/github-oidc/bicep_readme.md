# github-oidc

## Navigation

- [Resource Types](#resource-types)
- [Parameters](#parameters)
- [Outputs](#outputs)
- [Cross-referenced Modules](#cross-referenced-modules)

## Resource Types

| Resource Type | Existing |
| :-- | :-- |
| `Microsoft.Authorization/roleAssignments@2022-04-01` | No |

## Parameters

| Name | Type | Required | Description |
| :-- | :-- | :-- | :-- |
| `githubEnvironment` | `string` | No | Protected GitHub environment used by the Azure release job. |
| `githubOwner` | `string` | No | GitHub repository owner as it appears in the OIDC subject. |
| `githubOwnerId` | `string` | No | Immutable GitHub repository owner ID in the OIDC subject. |
| `githubRepository` | `string` | No | GitHub repository name as it appears in the OIDC subject. |
| `githubRepositoryId` | `string` | No | Immutable GitHub repository ID in the OIDC subject. |
| `identityName` | `string` | No | Name of the dedicated user-assigned managed identity used by GitHub Actions. |
| `location` | `string` | No | Region of the GitHub release identity. |
| `tags` | `object` | No | Additional tags for the GitHub release identity. |

### `githubEnvironment`

- Default value: `'azure-products'`

- Min length: 1

### `githubOwner`

- Default value: `'SoucianceEqdamRashti'`

- Min length: 1

### `githubOwnerId`

- Default value: `'6192200'`

- Min length: 1

### `githubRepository`

- Default value: `'validateagents'`

- Min length: 1

### `githubRepositoryId`

- Default value: `'1467993735'`

- Min length: 1

### `identityName`

- Default value: `'id-products-github-release'`

- Min length: 3

- Max length: 128

### `location`

- Default value: `resourceGroup().location`

### `tags`

- Default value: `{}`

- Properties:
  - `>Any_other_property<` (`any`)

## Outputs

| Name | Type | Description |
| :-- | :-- | :-- |
| `clientId` | `string` | The GitHub environment AZURE_CLIENT_ID value. |
| `principalId` | `string` | Object ID of the GitHub release managed identity. |
| `subscriptionId` | `string` | The GitHub environment AZURE_SUBSCRIPTION_ID value. |
| `tenantId` | `string` | The GitHub environment AZURE_TENANT_ID value. |

## Cross-referenced Modules

| Symbolic Name | Path | Description |
| :-- | :-- | :-- |
| `releaseIdentity` | `br/public:avm/res/managed-identity/user-assigned-identity:0.6.0` | This module deploys a User Assigned Identity. |
