targetScope = 'resourceGroup'

@description('Stable name of the dedicated rehearsal workflow identity.')
param identityName string

@description('Principal ID of the dedicated rehearsal workflow identity.')
param principalId string

@description('Role definition for managing per-run stacks and helpers in this group.')
param stackOperatorRoleId string

var recoveryName = 'stprdreh${uniqueString(subscription().id, resourceGroup().name)}'
var containerName = 'recovery'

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

// Preserve the existing account and its data when removing rehearsal access.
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
      }]
    }
  }
}
