targetScope = 'subscription'

@description('Existing resource group of the dev Products application and PostgreSQL server.')
param appResourceGroupName string

@description('Existing dev Products App Service name.')
param appName string

@description('Region of the dedicated rehearsal resources.')
param location string = 'swedencentral'

@description('Separate resource group for disposable rehearsal stacks and recovery storage.')
param rehearsalResourceGroupName string = 'rg-products-rehearsal-dev'

@description('Immutable GitHub OIDC repository subject prefix.')
param githubSubjectPrefix string = 'repo:SoucianceEqdamRashti@6192200/validateagents@1467993735'

var appGroup = resourceGroup(appResourceGroupName)
var appGroupId = subscriptionResourceId('Microsoft.Resources/resourceGroups', appResourceGroupName)
var rehearsalRoleName = guid(subscription().id, 'Products Rehearsal Stack Operator')
var nestedRoleName = guid(subscription().id, 'Products Rehearsal Nested Deployment')
var databaseRoleName = guid(subscription().id, 'Products Rehearsal PostgreSQL Database')
var subnetRoleName = guid(subscription().id, 'Products Rehearsal Helper Network')
var slotRoleName = guid(subscription().id, 'Products Rehearsal Preview Slot')
var identityName = 'id-products-github-rehearsal'
var deploymentActions = [
  'Microsoft.Resources/deployments/read'
  'Microsoft.Resources/deployments/write'
  'Microsoft.Resources/deployments/validate/action'
  'Microsoft.Resources/deployments/whatIf/action'
  'Microsoft.Resources/deployments/operations/read'
  'Microsoft.Resources/deployments/operationstatuses/read'
  'Microsoft.Resources/subscriptions/resourceGroups/read'
]

resource rehearsalGroup 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: rehearsalResourceGroupName
  location: location
  tags: { Workload: 'Products rehearsal', Environment: 'dev', ManagedBy: 'Bicep' }
}

module identity 'br/public:avm/res/managed-identity/user-assigned-identity:0.6.0' = {
  scope: appGroup
  name: 'products-rehearsal-workflow-identity'
  params: {
    name: identityName
    location: location
    enableTelemetry: false
    federatedIdentityCredentials: [{
      name: 'github-azure-products-rehearsal'
      issuer: 'https://token.actions.githubusercontent.com'
      subject: '${githubSubjectPrefix}:environment:azure-products-rehearsal'
      audiences: ['api://AzureADTokenExchange']
    }]
  }
}

resource stackOperator 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: rehearsalRoleName
  properties: {
    roleName: 'Products Rehearsal Stack Operator'
    description: 'Manage temporary rehearsal stacks, container helpers, and migration identities in the rehearsal resource group.'
    type: 'CustomRole'
    assignableScopes: [rehearsalGroup.id]
    permissions: [{
      actions: concat(deploymentActions, [
        'Microsoft.Resources/subscriptions/resourceGroups/resources/read'
        'Microsoft.Resources/deploymentStacks/read'
        'Microsoft.Resources/deploymentStacks/write'
        'Microsoft.Resources/deploymentStacks/delete'
        'Microsoft.Resources/deploymentStacks/validate/action'
        'Microsoft.Resources/deploymentStacksWhatIfResults/read'
        'Microsoft.Resources/deploymentStacksWhatIfResults/write'
        'Microsoft.Resources/deploymentStacksWhatIfResults/whatIf/action'
        'Microsoft.ContainerInstance/containerGroups/read'
        'Microsoft.ContainerInstance/containerGroups/write'
        'Microsoft.ContainerInstance/containerGroups/delete'
        'Microsoft.ContainerInstance/containerGroups/start/action'
        'Microsoft.ContainerInstance/containerGroups/operationResults/read'
        'Microsoft.ContainerInstance/containerGroups/containers/exec/action'
        'Microsoft.ContainerInstance/containerGroups/containers/logs/read'
        'Microsoft.ManagedIdentity/userAssignedIdentities/read'
        'Microsoft.ManagedIdentity/userAssignedIdentities/write'
        'Microsoft.ManagedIdentity/userAssignedIdentities/delete'
        'Microsoft.ManagedIdentity/userAssignedIdentities/assign/action'
      ])
    }]
  }
}

resource nestedDeployments 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: nestedRoleName
  properties: {
    roleName: 'Products Rehearsal Nested Deployment'
    description: 'Submit and inspect the nested deployment of the disposable database in the existing dev resource group.'
    type: 'CustomRole'
    assignableScopes: [appGroupId]
    permissions: [{ actions: deploymentActions }]
  }
}

resource databaseOperator 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: databaseRoleName
  properties: {
    roleName: 'Products Rehearsal PostgreSQL Database'
    description: 'Read the dev PostgreSQL server and manage its database child resources.'
    type: 'CustomRole'
    assignableScopes: [appGroupId]
    permissions: [{
      actions: [
        'Microsoft.DBforPostgreSQL/flexibleServers/read'
        'Microsoft.DBforPostgreSQL/flexibleServers/databases/read'
        'Microsoft.DBforPostgreSQL/flexibleServers/databases/write'
        'Microsoft.DBforPostgreSQL/flexibleServers/databases/delete'
      ]
    }]
  }
}

resource subnetJoin 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: subnetRoleName
  properties: {
    roleName: 'Products Rehearsal Helper Network'
    description: 'Read and join the existing dev helper subnet.'
    type: 'CustomRole'
    assignableScopes: [appGroupId]
    permissions: [{
      actions: [
        'Microsoft.Network/virtualNetworks/subnets/read'
        'Microsoft.Network/virtualNetworks/subnets/join/action'
      ]
    }]
  }
}

resource slotOperator 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: slotRoleName
  properties: {
    roleName: 'Products Rehearsal Preview Slot'
    description: 'Read configuration, publish and restart only the designated preview slot.'
    type: 'CustomRole'
    assignableScopes: [appGroupId]
    permissions: [{
      actions: [
        'Microsoft.Web/sites/slots/read'
        'Microsoft.Web/sites/slots/config/read'
        'Microsoft.Web/sites/slots/config/list/action'
        'Microsoft.Web/sites/slots/config/write'
        'Microsoft.Web/sites/slots/basicPublishingCredentialsPolicies/read'
        'Microsoft.Web/sites/slots/deployments/read'
        'Microsoft.Web/sites/slots/publish/action'
        'Microsoft.Web/sites/slots/restart/action'
      ]
    }]
  }
}

module devAccess './rehearsal-existing-access.bicep' = {
  scope: appGroup
  name: 'products-rehearsal-existing-access'
  params: {
    appName: appName
    identityName: identityName
    principalId: identity.outputs.principalId
    deploymentRoleId: nestedDeployments.id
    databaseRoleId: databaseOperator.id
    subnetRoleId: subnetJoin.id
    slotRoleId: slotOperator.id
  }
}

module runtimeAccess './rehearsal-runtime-access.bicep' = {
  scope: rehearsalGroup
  name: 'products-rehearsal-runtime-access'
  params: {
    identityName: identityName
    principalId: identity.outputs.principalId
    stackOperatorRoleId: stackOperator.id
  }
}

@description('Client ID for the dedicated GitHub rehearsal environment.')
output clientId string = identity.outputs.clientId

@description('Principal ID of the dedicated rehearsal identity.')
output principalId string = identity.outputs.principalId

@description('Resource group for per-run rehearsal stacks.')
output rehearsalResourceGroup string = rehearsalGroup.name

@description('Recovery storage account name.')
output recoveryAccount string = runtimeAccess.outputs.recoveryAccount

@description('Recovery blob container name.')
output recoveryContainer string = runtimeAccess.outputs.recoveryContainer
