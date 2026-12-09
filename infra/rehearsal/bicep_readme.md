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
| `baselineSql` | `securestring` | Yes | Base64 encoded EF SQL for the schema at the PR base. |
| `candidateSql` | `securestring` | Yes | Base64 encoded candidate EF migration SQL. |
| `expectedDeletesBase64` | `string` | No | Base64 encoded JSON product IDs and versions for successful deletes in the hosted cases. |
| `location` | `string` | No | Location of the existing helper subnet. |
| `previewPrincipalId` | `string` | Yes | Principal object ID of the preview slot managed identity. |
| `previewRole` | `string` | Yes | Name of the preview slot PostgreSQL role. |
| `runName` | `string` | Yes | Unique identifier for this workflow attempt, used for the disposable SQL helper. |
| `serverName` | `string` | Yes | Name of the existing private verification PostgreSQL server. |
| `subnetId` | `string` | Yes | Resource ID of the private database helper subnet. |

### `baselineSql`

- Secure: Yes

### `candidateSql`

- Secure: Yes

### `expectedDeletesBase64`

- Default value: `base64('[]')`

### `location`

- Default value: `resourceGroup().location`

### `runName`

- Min length: 5

- Max length: 35

## Outputs

_No outputs are declared in this module._

## Cross-referenced Modules

| Symbolic Name | Path | Description |
| :-- | :-- | :-- |
| `helper` | `br/public:avm/res/container-instance/container-group:0.7.0` | This module deploys a Container Instance Container Group. |
