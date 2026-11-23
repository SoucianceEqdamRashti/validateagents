targetScope = 'resourceGroup'

@description('Region of the GitHub release identity.')
param location string = resourceGroup().location

@description('Name of the dedicated user-assigned managed identity used by GitHub Actions.')
@minLength(3)
@maxLength(128)
param identityName string = 'id-products-github-release'

@description('GitHub repository owner as it appears in the OIDC subject.')
@minLength(1)
param githubOwner string = 'SoucianceEqdamRashti'

@description('Immutable GitHub repository owner ID in the OIDC subject.')
@minLength(1)
param githubOwnerId string = '6192200'

@description('GitHub repository name as it appears in the OIDC subject.')
@minLength(1)
param githubRepository string = 'validateagents'

@description('Immutable GitHub repository ID in the OIDC subject.')
@minLength(1)
param githubRepositoryId string = '1467993735'

@description('Protected GitHub environment used by the Azure release job.')
@minLength(1)
param githubEnvironment string = 'azure-products'

@description('Additional tags for the GitHub release identity.')
param tags object = {}

var contributorRoleId = 'b24988ac-6180-42a0-ab88-20f7382dd24c'
var rbacAdministratorRoleId = 'f58310d9-a9f6-439a-9e8d-f62e7b41a168'
var metricsPublisherRoleId = '3913510d-42f4-4e42-8a64-420c390055eb'
var subject = 'repo:${githubOwner}@${githubOwnerId}/${githubRepository}@${githubRepositoryId}:environment:${replace(githubEnvironment, ':', '%3A')}'

module releaseIdentity 'br/public:avm/res/managed-identity/user-assigned-identity:0.6.0' = {
  name: 'products-github-release-identity'
  params: {
    name: identityName
    location: location
    enableTelemetry: false
    tags: union(tags, {
      Workload: 'Products API'
      ManagedBy: 'Bicep'
    })
    federatedIdentityCredentials: [
      {
        name: 'github-release'
        issuer: 'https://token.actions.githubusercontent.com'
        subject: subject
        audiences: ['api://AzureADTokenExchange']
      }
    ]
  }
}

resource workloadContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, identityName, contributorRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', contributorRoleId)
    principalId: releaseIdentity.outputs.principalId
    principalType: 'ServicePrincipal'
  }
}

// The release stack creates the App Service's telemetry publisher assignment.
var metricsPublisherCondition = replace('''
(
  (!(ActionMatches{'Microsoft.Authorization/roleAssignments/write'})) OR
  (
    @Request[Microsoft.Authorization/roleAssignments:RoleDefinitionId] ForAnyOfAnyValues:GuidEquals {METRICS_PUBLISHER_ROLE_ID}
    AND @Request[Microsoft.Authorization/roleAssignments:PrincipalType] ForAnyOfAnyValues:StringEqualsIgnoreCase {'ServicePrincipal'}
  )
)
AND
(
  (!(ActionMatches{'Microsoft.Authorization/roleAssignments/delete'})) OR
  (
    @Resource[Microsoft.Authorization/roleAssignments:RoleDefinitionId] ForAnyOfAnyValues:GuidEquals {METRICS_PUBLISHER_ROLE_ID}
    AND @Resource[Microsoft.Authorization/roleAssignments:PrincipalType] ForAnyOfAnyValues:StringEqualsIgnoreCase {'ServicePrincipal'}
  )
)
''', 'METRICS_PUBLISHER_ROLE_ID', metricsPublisherRoleId)

resource telemetryRoleDelegation 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, identityName, rbacAdministratorRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', rbacAdministratorRoleId)
    principalId: releaseIdentity.outputs.principalId
    principalType: 'ServicePrincipal'
    conditionVersion: '2.0'
    condition: metricsPublisherCondition
  }
}

@description('The GitHub environment AZURE_CLIENT_ID value.')
output clientId string = releaseIdentity.outputs.clientId

@description('The GitHub environment AZURE_TENANT_ID value.')
output tenantId string = tenant().tenantId

@description('The GitHub environment AZURE_SUBSCRIPTION_ID value.')
output subscriptionId string = subscription().subscriptionId

@description('Object ID of the GitHub release managed identity.')
output principalId string = releaseIdentity.outputs.principalId
