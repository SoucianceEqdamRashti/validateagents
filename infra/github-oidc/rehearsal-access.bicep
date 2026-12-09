targetScope = 'subscription'

@description('Existing resource group of the dev Products application and PostgreSQL server.')
param appResourceGroupName string

@description('Existing dev Products App Service name.')
param appName string

@description('Region of the dedicated rehearsal resources.')
param location string = 'swedencentral'

@description('Separate resource group for verification server and disposable SQL helpers.')
param rehearsalResourceGroupName string = 'rg-products-rehearsal-dev'

@description('Immutable GitHub OIDC repository subject prefix.')
param githubSubjectPrefix string = 'repo:SoucianceEqdamRashti@6192200/validateagents@1467993735'

var appGroup = resourceGroup(appResourceGroupName)
var appGroupId = subscriptionResourceId('Microsoft.Resources/resourceGroups', appResourceGroupName)
var rehearsalRoleName = guid(subscription().id, 'Products Rehearsal Stack Operator')
var subnetRoleName = guid(subscription().id, 'Products Rehearsal Helper Network')
var slotRoleName = guid(subscription().id, 'Products Rehearsal Preview Slot')
var appPublishRoleName = guid(subscription().id, 'Products Rehearsal App Publisher')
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
    description: 'Manage temporary stacks and SQL helpers in the verification resource group.'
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
      ])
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

resource appPublisher 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: appPublishRoleName
  properties: {
    roleName: 'Products Rehearsal App Publisher'
    description: 'Authorize Kudu publishing on the Products App Service.'
    type: 'CustomRole'
    assignableScopes: [appGroupId]
    permissions: [{
      actions: ['Microsoft.Web/sites/publish/action']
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
        'Microsoft.Web/sites/slots/start/action'
        'Microsoft.Web/sites/slots/stop/action'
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
    subnetRoleId: subnetJoin.id
    slotRoleId: slotOperator.id
    appPublishRoleId: appPublisher.id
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
