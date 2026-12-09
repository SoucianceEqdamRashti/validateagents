# verification

## Navigation

- [Resource Types](#resource-types)
- [Parameters](#parameters)
- [Outputs](#outputs)
- [Cross-referenced Modules](#cross-referenced-modules)

## Resource Types

| Resource Type | Existing |
| :-- | :-- |
| `Microsoft.Network/virtualNetworks/subnets@2024-05-01` | Yes |
| `Microsoft.Network/virtualNetworks@2024-05-01` | Yes |

## Parameters

| Name | Type | Required | Description |
| :-- | :-- | :-- | :-- |
| `appResourceGroupName` | `string` | Yes | Resource group containing the existing Products dev virtual network. |
| `costCenter` | `string` | Yes | Cost center for the verification database stack. |
| `location` | `string` | No | Region of the existing Products dev virtual network. |
| `owner` | `string` | Yes | Owner responsible for the verification database stack. |
| `phase` | `object` | Yes | Provision the identities first, then supply the observed database administrator object ID for server provisioning. |
| `rehearsalPrincipalId` | `string` | Yes | Object ID of the trusted Products rehearsal workflow identity. |

### `appResourceGroupName`

- Min length: 1

### `costCenter`

- Min length: 1

### `location`

- Default value: `resourceGroup().location`

### `owner`

- Min length: 1

### `phase`

- Discriminator: `kind`
  - `database`:
    - `adminPrincipalId` (`string`), required
      - Min length: 36
      - Max length: 36
    - `kind` (`string`), required
      - Allowed values: `database`
  - `identities`:
    - `kind` (`string`), required
      - Allowed values: `identities`

### `rehearsalPrincipalId`

- Min length: 36

- Max length: 36

## Outputs

| Name | Type | Description |
| :-- | :-- | :-- |
| `adminIdentityResourceId` | `string` | Resource ID of the verification-only PostgreSQL Entra administrator identity. |
| `databaseName` | `string` | Stable database that the verified server administrator creates on first use and owns. |
| `helperSubnetResourceId` | `string` | Existing dev subnet used by the independently managed rehearsal helper container. |
| `migrationIdentityResourceId` | `string` | Resource ID of the non-admin identity used to run approved migration SQL. |
| `serverHost` | `string` | Private PostgreSQL endpoint hostname for the preview slot and rehearsal helpers. |
| `serverName` | `string` | Dedicated verification PostgreSQL server name in the rehearsal resource group. |
| `serverResourceId` | `string` | Resource ID of the dedicated verification PostgreSQL server. |

## Cross-referenced Modules

| Symbolic Name | Path | Description |
| :-- | :-- | :-- |
| `dns` | `br/public:avm/res/network/private-dns-zone:0.8.1` | This module deploys a Private DNS zone. |
| `identities` | `br/public:avm/res/managed-identity/user-assigned-identity:0.6.0` | This module deploys a User Assigned Identity. |
| `server` | `br/public:avm/res/db-for-postgre-sql/flexible-server:0.16.2` | This module deploys a DBforPostgreSQL Flexible Server. |
