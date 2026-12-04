# github-oidc

## Navigation

- [Resource Types](#resource-types)
- [Parameters](#parameters)
- [Outputs](#outputs)

## Resource Types

| Resource Type | Existing |
| :-- | :-- |
| `Microsoft.Authorization/roleAssignments@2022-04-01` | No |
| `Microsoft.Authorization/roleDefinitions@2022-04-01` | No |
| `Microsoft.Web/sites/slots@2024-11-01` | Yes |
| `Microsoft.Web/sites@2024-11-01` | Yes |

## Parameters

| Name | Type | Required | Description |
| :-- | :-- | :-- | :-- |
| `appName` | `string` | Yes | Name of the dev App Service that hosts the preview slot. |
| `previewPublisherPrincipalId` | `string` | Yes | Object ID of the GitHub preview publisher managed identity. |

### `appName`

- Min length: 1

## Outputs

_No outputs are declared in this module._
