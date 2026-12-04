targetScope = 'resourceGroup'

@description('Name of the dev App Service that hosts the preview slot.')
@minLength(1)
param appName string

@description('Object ID of the GitHub preview publisher managed identity.')
param previewPublisherPrincipalId string

resource app 'Microsoft.Web/sites@2024-11-01' existing = { name: appName }

var websiteContributorRoleId = 'de139f84-1756-47ae-9be6-808fbbe84772'

// The standard Entra-based GitHub deployment action needs access to the parent app.
resource appPublisher 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: app
  name: guid(app.id, websiteContributorRoleId, previewPublisherPrincipalId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', websiteContributorRoleId)
    principalId: previewPublisherPrincipalId
    principalType: 'ServicePrincipal'
  }
}

resource previewSlot 'Microsoft.Web/sites/slots@2024-11-01' existing = {
  parent: app
  name: 'preview'
}

resource publishingRole 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: guid(resourceGroup().id, 'Products Preview Slot Publisher')
  properties: {
    roleName: 'Products Preview Slot Publisher'
    description: 'Read the preview slot hostname and publish a ZIP to its SCM endpoint.'
    type: 'CustomRole'
    assignableScopes: [resourceGroup().id]
    permissions: [
      {
        actions: [
          'Microsoft.Web/sites/slots/read'
          'Microsoft.Web/sites/slots/publish/action'
        ]
      }
    ]
  }
}

resource previewPublisher 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: previewSlot
  name: guid(previewSlot.id, publishingRole.id, previewPublisherPrincipalId)
  properties: {
    roleDefinitionId: publishingRole.id
    principalId: previewPublisherPrincipalId
    principalType: 'ServicePrincipal'
  }
}
