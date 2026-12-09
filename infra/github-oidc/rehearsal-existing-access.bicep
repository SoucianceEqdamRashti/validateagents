targetScope = 'resourceGroup'

@description('Name of the existing dev Products application.')
param appName string

@description('Stable name of the dedicated rehearsal workflow identity.')
param identityName string

@description('Principal ID of the dedicated rehearsal workflow identity.')
param principalId string

@description('Role definition for the existing helper subnet.')
param subnetRoleId string

@description('Role definition for the dev preview slot only.')
param slotRoleId string

@description('Role definition for Kudu publishing on the Products App Service.')
param appPublishRoleId string

resource app 'Microsoft.Web/sites@2024-11-01' existing = { name: appName }
resource preview 'Microsoft.Web/sites/slots@2024-11-01' existing = {
  parent: app
  name: 'preview'
}
resource network 'Microsoft.Network/virtualNetworks@2024-05-01' existing = { name: 'vnet-products-dev' }
resource helperSubnet 'Microsoft.Network/virtualNetworks/subnets@2024-05-01' existing = {
  parent: network
  name: 'database-bootstrap'
}
resource legacyPreviewBootstrap 'Microsoft.ContainerInstance/containerGroups@2023-05-01' existing = {
  name: 'aci-products-preview-bootstrap-dev'
}
var reader = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'acdd72a7-3385-48ef-bd42-f606fba81ae7')
var resourceGrants = [
  { label: 'subnet', scopeId: helperSubnet.id, roleId: subnetRoleId }
  { label: 'app-metadata', scopeId: app.id, roleId: reader }
  { label: 'app-publish', scopeId: app.id, roleId: appPublishRoleId }
  { label: 'legacy-preview-cutover', scopeId: legacyPreviewBootstrap.id, roleId: reader }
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
