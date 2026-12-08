targetScope = 'resourceGroup'

@description('Stable name of the dedicated rehearsal workflow identity.')
param identityName string

@description('Principal ID of the dedicated rehearsal workflow identity.')
param principalId string

@description('Role definition for managing per-run stacks and helpers in this group.')
param stackOperatorRoleId string

var recoveryName = 'stprdreh${uniqueString(subscription().id, resourceGroup().name)}'
var containerName = 'recovery'
var blobContributor = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'ba92f5b4-2d11-453d-a403-e96b0029c9fe')

module rehearsalAssignment 'br/public:avm/res/authorization/role-assignment/rg-scope:0.1.0' = {
  name: 'products-rehearsal-stack-access'
  params: {
    name: guid(resourceGroup().id, stackOperatorRoleId, identityName)
    roleDefinitionIdOrName: stackOperatorRoleId
    enableTelemetry: false
    principalId: principalId
    principalType: 'ServicePrincipal'
  }
}

module storage 'br/public:avm/res/storage/storage-account:0.18.0' = {
  name: 'products-rehearsal-private-recovery'
  params: {
    name: recoveryName
    skuName: 'Standard_LRS'
    enableTelemetry: false
    allowSharedKeyAccess: false
    allowBlobPublicAccess: false
    defaultToOAuthAuthentication: true
    publicNetworkAccess: 'Enabled'
    networkAcls: { defaultAction: 'Allow' }
    blobServices: {
      containers: [{
        name: containerName
        publicAccess: 'None'
        roleAssignments: [{
          name: guid(resourceGroup().id, recoveryName, containerName, identityName, blobContributor)
          roleDefinitionIdOrName: blobContributor
          principalId: principalId
          principalType: 'ServicePrincipal'
        }]
      }]
    }
  }
}

@description('Recovery storage account name.')
output recoveryAccount string = storage.outputs.name

@description('Recovery blob container name.')
output recoveryContainer string = containerName
