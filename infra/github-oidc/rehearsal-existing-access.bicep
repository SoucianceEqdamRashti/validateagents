targetScope = 'resourceGroup'

@description('Name of the existing dev Products application.')
param appName string

@description('Stable name of the dedicated rehearsal workflow identity.')
param identityName string

@description('Principal ID of the dedicated rehearsal workflow identity.')
param principalId string

@description('Role definition for the nested database deployment.')
param deploymentRoleId string

@description('Role definition for the PostgreSQL database child operations.')
param databaseRoleId string

@description('Role definition for the existing helper subnet.')
param subnetRoleId string

@description('Role definition for the dev preview slot only.')
param slotRoleId string

resource app 'Microsoft.Web/sites@2024-11-01' existing = { name: appName }
resource preview 'Microsoft.Web/sites/slots@2024-11-01' existing = {
  parent: app
  name: 'preview'
}
resource postgres 'Microsoft.DBforPostgreSQL/flexibleServers@2025-08-01' existing = {
  name: replace(appName, 'app-', 'psql-')
}
resource network 'Microsoft.Network/virtualNetworks@2024-05-01' existing = { name: 'vnet-products-dev' }
resource helperSubnet 'Microsoft.Network/virtualNetworks/subnets@2024-05-01' existing = {
  parent: network
  name: 'database-bootstrap'
}
resource bootstrap 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: 'id-products-bootstrap-dev'
}

var reader = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'acdd72a7-3385-48ef-bd42-f606fba81ae7')
var identityOperator = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'f1a07417-d97a-45cb-824c-7a7467783830')

module deployDatabase 'br/public:avm/res/authorization/role-assignment/rg-scope:0.1.0' = {
  name: 'rehearsal-nested-database-access'
  params: {
    name: guid(resourceGroup().id, identityName, deploymentRoleId)
    roleDefinitionIdOrName: deploymentRoleId
    principalId: principalId
    principalType: 'ServicePrincipal'
    enableTelemetry: false
  }
}

var resourceGrants = [
  { label: 'database', scopeId: postgres.id, roleId: databaseRoleId }
  { label: 'subnet', scopeId: helperSubnet.id, roleId: subnetRoleId }
  { label: 'bootstrap', scopeId: bootstrap.id, roleId: identityOperator }
  { label: 'app-metadata', scopeId: app.id, roleId: reader }
  { label: 'preview', scopeId: preview.id, roleId: slotRoleId }
]

module scopedGrants 'br/public:avm/ptn/authorization/resource-role-assignment:0.1.0' = [
  for grant in resourceGrants: {
    name: 'products-rehearsal-${grant.label}'
    params: {
      name: guid(grant.scopeId, identityName, grant.roleId)
      resourceId: grant.scopeId
      roleDefinitionId: grant.roleId
      principalId: principalId
      principalType: 'ServicePrincipal'
      enableTelemetry: false
    }
  }
]
