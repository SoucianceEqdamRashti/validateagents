targetScope = 'resourceGroup'

@discriminator('kind')
type provisioningPhase = {
  kind: 'identities'
} | {
  kind: 'database'

  @minLength(36)
  @maxLength(36)
  adminPrincipalId: string
}

@description('Provision the identities first, then supply the observed database administrator object ID for server provisioning.')
param phase provisioningPhase

@description('Resource group containing the existing Products dev virtual network.')
@minLength(1)
param appResourceGroupName string

@description('Object ID of the trusted Products rehearsal workflow identity.')
@minLength(36)
@maxLength(36)
param rehearsalPrincipalId string

@description('Region of the existing Products dev virtual network.')
param location string = resourceGroup().location

@description('Owner responsible for the verification database stack.')
@minLength(1)
param owner string

@description('Cost center for the verification database stack.')
@minLength(1)
param costCenter string

var suffix = take(uniqueString(resourceGroup().id), 8)
var verificationServer = 'psql-products-verification-${suffix}'
var verificationDatabase = 'products_verification'
var deployServer = phase.kind == 'database'
var identityNames = [
  'id-products-verification-db'
  'id-products-verification-migrator'
]
var identityOperator = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'f1a07417-d97a-45cb-824c-7a7467783830')
var reader = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'acdd72a7-3385-48ef-bd42-f606fba81ae7')
var tags = {
  Workload: 'Products API'
  Environment: 'dev'
  Purpose: 'Draft migration verification'
  ManagedBy: 'Bicep'
  Owner: owner
  CostCenter: costCenter
}

resource appNetwork 'Microsoft.Network/virtualNetworks@2024-05-01' existing = {
  scope: resourceGroup(appResourceGroupName)
  name: 'vnet-products-dev'
}

resource databaseSubnet 'Microsoft.Network/virtualNetworks/subnets@2024-05-01' existing = {
  parent: appNetwork
  name: 'postgresql'
}

resource helperSubnet 'Microsoft.Network/virtualNetworks/subnets@2024-05-01' existing = {
  parent: appNetwork
  name: 'database-bootstrap'
}

module identities 'br/public:avm/res/managed-identity/user-assigned-identity:0.6.0' = [for name in identityNames: {
  name: name
  params: {
    name: name
    location: location
    tags: tags
    enableTelemetry: false
    roleAssignments: [{
      name: guid(resourceGroup().id, name, rehearsalPrincipalId, identityOperator)
      principalId: rehearsalPrincipalId
      principalType: 'ServicePrincipal'
      roleDefinitionIdOrName: identityOperator
    }]
  }
}]

module dns 'br/public:avm/res/network/private-dns-zone:0.8.1' = if (deployServer) {
  name: 'products-verification-private-dns'
  params: {
    name: 'products-verification-${suffix}.private.postgres.database.azure.com'
    tags: tags
    enableTelemetry: false
    virtualNetworkLinks: [{
      name: 'products-dev'
      virtualNetworkResourceId: appNetwork.id
      registrationEnabled: false
      tags: tags
    }]
  }
}

module server 'br/public:avm/res/db-for-postgre-sql/flexible-server:0.16.2' = if (deployServer) {
  name: 'products-verification-postgresql'
  params: {
    name: verificationServer
    location: location
    tags: tags
    enableTelemetry: false
    skuName: 'Standard_D2s_v3'
    tier: 'GeneralPurpose'
    availabilityZone: -1
    highAvailability: 'Disabled'
    geoRedundantBackup: 'Disabled'
    storageSizeGB: 32
    version: '17'
    authConfig: {
      activeDirectoryAuth: 'Enabled'
      passwordAuth: 'Disabled'
      tenantId: tenant().tenantId
    }
    administrators: [{
      objectId: phase.?adminPrincipalId ?? ''
      principalName: identityNames[0]
      principalType: 'ServicePrincipal'
    }]
    delegatedSubnetResourceId: databaseSubnet.id
    privateDnsZoneArmResourceId: dns!.outputs.resourceId
    publicNetworkAccess: 'Disabled'
    serverThreatProtection: 'Disabled'
    enableAdvancedThreatProtection: false
    roleAssignments: [{
      name: guid(resourceGroup().id, verificationServer, rehearsalPrincipalId, reader)
      principalId: rehearsalPrincipalId
      principalType: 'ServicePrincipal'
      roleDefinitionIdOrName: reader
    }]
  }
}

@description('Dedicated verification PostgreSQL server name in the rehearsal resource group.')
output serverName string? = deployServer ? server!.outputs.name : null

@description('Private PostgreSQL endpoint hostname for the preview slot and rehearsal helpers.')
output serverHost string? = server.?outputs.fqdn

@description('Resource ID of the dedicated verification PostgreSQL server.')
output serverResourceId string? = deployServer ? server!.outputs.resourceId : null

@description('Stable database that the verified server administrator creates on first use and owns.')
output databaseName string = verificationDatabase

@description('Resource ID of the verification-only PostgreSQL Entra administrator identity.')
output adminIdentityResourceId string = identities[0].outputs.resourceId

@description('Resource ID of the non-admin identity used to run approved migration SQL.')
output migrationIdentityResourceId string = identities[1].outputs.resourceId

@description('Existing dev subnet used by the independently managed rehearsal helper container.')
output helperSubnetResourceId string = helperSubnet.id
