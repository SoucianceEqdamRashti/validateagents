// br/public is a built-in Bicep alias for the public module registry.
// br identifies a Bicep registry reference, and public maps to mcr.microsoft.com/bicep.
// Each module reference pins a version. Bicep downloads that version during restore.

targetScope = 'resourceGroup'

@description('Azure region for the workload resources.')
param location string = resourceGroup().location

@description('Environment used in resource names and tags.')
@allowed([
  'dev'
  'test'
  'prod'
])
param environmentName string = 'dev'

@description('Owner responsible for the workload.')
@minLength(1)
param owner string

@description('Cost center for the workload.')
@minLength(1)
param costCenter string

@description('Object ID of the existing database bootstrap identity. Release previews supply it so Azure can resolve the PostgreSQL administrator resource ID.')
param bootstrapPrincipalId string = ''

@description('Lowercase SHA-256 hex digests of the Products API keys to allow. An empty array denies all Products API requests.')
param apiKeyHashes string[] = []

@description('SHA-256 digest for the dev preview slot probe. Leave empty to disable branch preview infrastructure.')
param previewProbeKeyHash string = ''

var previewEnabled = environmentName == 'dev' && !empty(previewProbeKeyHash)
var previewSlotName = 'preview'
var previewDatabaseName = 'products_preview'
var previewRoleName = '${appName}-${previewSlotName}'
var previewPublisherName = 'id-products-github-preview'
var suffix = '${environmentName}-${take(uniqueString(resourceGroup().id), 8)}'
var databaseName = 'products'
var appName = 'app-products-${suffix}'
var postgresName = 'psql-products-${suffix}'
var bootstrapIdentityName = 'id-products-bootstrap-${environmentName}'
var networkName = 'vnet-products-${environmentName}'
var networkId = resourceId('Microsoft.Network/virtualNetworks', networkName)
var postgresDnsName = 'products-${suffix}.private.postgres.database.azure.com'
var planName = 'asp-products-${environmentName}'
var tags = {
  Workload: 'Products API'
  Environment: environmentName
  ManagedBy: 'Bicep'
  Owner: owner
  CostCenter: costCenter
}

module network 'br/public:avm/res/network/virtual-network:0.10.2' = {
  name: 'products-network'
  params: {
    name: networkName
    location: location
    tags: tags
    enableTelemetry: false
    addressPrefixes: ['10.42.0.0/16']
    subnets: concat([
      {
        name: 'app-service'
        addressPrefix: '10.42.0.0/26'
        delegation: 'Microsoft.Web/serverFarms'
      }
      {
        name: 'postgresql'
        addressPrefix: '10.42.1.0/27'
        delegation: 'Microsoft.DBforPostgreSQL/flexibleServers'
      }
      {
        name: 'database-bootstrap'
        addressPrefix: '10.42.2.0/24'
        delegation: 'Microsoft.ContainerInstance/containerGroups'
        natGatewayResourceId: bootstrapNat.id
      }
    ], previewEnabled ? [
      {
        name: 'postgresql-preview'
        addressPrefix: '10.42.3.0/27'
        delegation: 'Microsoft.DBforPostgreSQL/flexibleServers'
      }
    ] : [])
  }
}

module postgresDns 'br/public:avm/res/network/private-dns-zone:0.8.1' = {
  name: 'products-postgres-dns'
  dependsOn: [network]
  params: {
    name: postgresDnsName
    tags: tags
    enableTelemetry: false
    virtualNetworkLinks: [
      {
        name: 'products'
        virtualNetworkResourceId: networkId
        registrationEnabled: false
        tags: tags
      }
    ]
  }
}

module postgres 'br/public:avm/res/db-for-postgre-sql/flexible-server:0.16.2' = {
  name: 'products-postgres'
  dependsOn: [postgresDns]
  params: {
    name: postgresName
    location: location
    tags: tags
    enableTelemetry: false
    skuName: 'Standard_B1ms'
    tier: 'Burstable'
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
    administrators: [
      {
        objectId: empty(bootstrapPrincipalId) ? identity.outputs.principalId : bootstrapPrincipalId
        principalName: bootstrapIdentityName
        principalType: 'ServicePrincipal'
      }
    ]
    delegatedSubnetResourceId: '${networkId}/subnets/postgresql'
    privateDnsZoneArmResourceId: resourceId('Microsoft.Network/privateDnsZones', postgresDnsName)
    publicNetworkAccess: 'Disabled'
    serverThreatProtection: 'Disabled'
    enableAdvancedThreatProtection: false
    diagnosticSettings: [
      {
        name: 'products-workspace'
        workspaceResourceId: workspace.id
        logAnalyticsDestinationType: 'Dedicated'
        logCategoriesAndGroups: [{ category: 'PostgreSQLLogs' }]
        metricCategories: [{ category: 'AllMetrics' }]
      }
    ]
  }
}

module identity 'br/public:avm/res/managed-identity/user-assigned-identity:0.6.0' = {
  name: 'products-identity'
  params: {
    name: bootstrapIdentityName
    location: location
    tags: tags
    enableTelemetry: false
  }
}

module previewPostgres 'br/public:avm/res/db-for-postgre-sql/flexible-server:0.16.2' = if (previewEnabled) {
  name: 'products-preview-postgres'
  dependsOn: [postgresDns]
  params: {
    name: 'psql-products-preview-${suffix}'
    location: location
    tags: tags
    enableTelemetry: false
    skuName: 'Standard_B1ms'
    tier: 'Burstable'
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
    administrators: [
      {
        objectId: empty(bootstrapPrincipalId) ? identity.outputs.principalId : bootstrapPrincipalId
        principalName: bootstrapIdentityName
        principalType: 'ServicePrincipal'
      }
    ]
    delegatedSubnetResourceId: '${networkId}/subnets/postgresql-preview'
    privateDnsZoneArmResourceId: resourceId('Microsoft.Network/privateDnsZones', postgresDnsName)
    publicNetworkAccess: 'Disabled'
    serverThreatProtection: 'Disabled'
    enableAdvancedThreatProtection: false
  }
}

module previewPublisher 'br/public:avm/res/managed-identity/user-assigned-identity:0.6.0' = if (previewEnabled) {
  name: 'products-github-preview-identity'
  params: {
    name: previewPublisherName
    location: location
    tags: tags
    enableTelemetry: false
    federatedIdentityCredentials: [
      {
        name: 'github-branch-preview'
        issuer: 'https://token.actions.githubusercontent.com'
        subject: 'repo:SoucianceEqdamRashti@6192200/validateagents@1467993735:environment:azure-products-preview'
        audiences: ['api://AzureADTokenExchange']
      }
    ]
  }
}

resource bootstrapOutboundIp 'Microsoft.Network/publicIPAddresses@2024-05-01' = {
  name: 'pip-products-bootstrap-${environmentName}'
  location: location
  tags: tags
  sku: { name: 'Standard' }
  properties: { publicIPAllocationMethod: 'Static' }
}

resource bootstrapNat 'Microsoft.Network/natGateways@2024-05-01' = {
  name: 'nat-products-bootstrap-${environmentName}'
  location: location
  tags: tags
  sku: { name: 'Standard' }
  properties: {
    publicIpAddresses: [{ id: bootstrapOutboundIp.id }]
  }
}

module plan 'br/public:avm/res/web/serverfarm:0.7.1' = {
  name: 'products-plan'
  params: {
    name: planName
    location: location
    tags: tags
    enableTelemetry: false
    kind: 'linux'
    skuName: previewEnabled ? 'S1' : 'B1'
    skuCapacity: 1
    zoneRedundant: false
  }
}

module app 'br/public:avm/res/web/site:0.24.0' = {
  name: 'products-app'
  dependsOn: [network, plan]
  params: {
    name: appName
    location: location
    tags: tags
    enableTelemetry: false
    kind: 'app,linux'
    serverFarmResourceId: resourceId('Microsoft.Web/serverfarms', planName)
    virtualNetworkSubnetResourceId: '${networkId}/subnets/app-service'
    publicNetworkAccess: 'Enabled'
    httpsOnly: true
    clientAffinityEnabled: false
    diagnosticSettings: [
      {
        name: 'products-workspace'
        workspaceResourceId: workspace.id
        logAnalyticsDestinationType: 'Dedicated'
        logCategoriesAndGroups: [
          { category: 'AppServiceConsoleLogs' }
          { category: 'AppServicePlatformLogs' }
          { category: 'AppServiceHTTPLogs' }
        ]
        metricCategories: [{ category: 'AllMetrics' }]
      }
    ]
    managedIdentities: {
      systemAssigned: true
    }
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      alwaysOn: true
      minTlsVersion: '1.2'
      scmMinTlsVersion: '1.2'
      ftpsState: 'Disabled'
      healthCheckPath: '/health'
    }
    basicPublishingCredentialsPolicies: [
      {
        name: 'scm'
        allow: false
      }
      {
        name: 'ftp'
        allow: false
      }
    ]
    slots: previewEnabled ? [
      {
        name: previewSlotName
        location: location
        tags: tags
        serverFarmResourceId: resourceId('Microsoft.Web/serverfarms', planName)
        virtualNetworkSubnetResourceId: '${networkId}/subnets/app-service'
        publicNetworkAccess: 'Enabled'
        httpsOnly: true
        clientAffinityEnabled: false
        managedIdentities: { systemAssigned: true }
        siteConfig: {
          linuxFxVersion: 'DOTNETCORE|10.0'
          alwaysOn: true
          minTlsVersion: '1.2'
          scmMinTlsVersion: '1.2'
          ftpsState: 'Disabled'
          healthCheckPath: '/health'
        }
        basicPublishingCredentialsPolicies: [
          { name: 'scm', allow: false }
          { name: 'ftp', allow: false }
        ]
      }
    ] : []
  }
}

resource appSite 'Microsoft.Web/sites@2024-11-01' existing = {
  name: appName
}

resource previewSite 'Microsoft.Web/sites/slots@2024-11-01' existing = {
  parent: appSite
  name: previewSlotName
}

resource previewSettings 'Microsoft.Web/sites/slots/config@2024-11-01' = if (previewEnabled) {
  parent: previewSite
  name: 'appsettings'
  dependsOn: [app]
  properties: {
    ConnectionStrings__Products: 'Host=${previewPostgres!.outputs.fqdn!};Database=${previewDatabaseName};Username=${previewRoleName};SSL Mode=VerifyFull'
    Database__UseManagedIdentity: 'true'
    Authentication__ApiKey__KeyHashes__0: previewProbeKeyHash
  }
}

// The pinned Web Site AVM does not accept slotConfigNames in its app config parameter.
resource slotSettingNames 'Microsoft.Web/sites/config@2024-11-01' = if (previewEnabled) {
  parent: appSite
  name: 'slotConfigNames'
  dependsOn: [app]
  properties: {
    appSettingNames: concat([
      'ConnectionStrings__Products'
      'Database__UseManagedIdentity'
      'APPLICATIONINSIGHTS_CONNECTION_STRING'
    ], map(range(0, length(apiKeyHashes)), index => 'Authentication__ApiKey__KeyHashes__${index}'))
  }
}

resource appSettings 'Microsoft.Web/sites/config@2024-11-01' = {
  parent: appSite
  name: 'appsettings'
  dependsOn: [app]
  properties: union({
    ConnectionStrings__Products: 'Host=${postgres.outputs.fqdn!};Database=${databaseName};Username=${appName};SSL Mode=VerifyFull'
    Database__UseManagedIdentity: 'true'
    APPLICATIONINSIGHTS_CONNECTION_STRING: appInsights.properties.ConnectionString
  }, toObject(range(0, length(apiKeyHashes)), index => 'Authentication__ApiKey__KeyHashes__${index}', index => apiKeyHashes[index]))
}

resource workspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-products-${suffix}'
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
    features: { enableLogAccessUsingOnlyResourcePermissions: true }
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'appi-products-${suffix}'
  location: location
  kind: 'web'
  tags: tags
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: workspace.id
    DisableLocalAuth: true
  }
}

resource insightsPublisher 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: appInsights
  name: guid(appInsights.id, appName, 'Monitoring Metrics Publisher')
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '3913510d-42f4-4e42-8a64-420c390055eb')
    principalId: app.outputs.systemAssignedMIPrincipalId!
    principalType: 'ServicePrincipal'
  }
}

resource databaseBootstrap 'Microsoft.ContainerInstance/containerGroups@2023-05-01' = {
  name: 'aci-products-bootstrap-${environmentName}'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${resourceId('Microsoft.ManagedIdentity/userAssignedIdentities', bootstrapIdentityName)}': {} }
  }
  properties: {
    osType: 'Linux'
    restartPolicy: 'Never'
    subnetIds: [{ id: '${network.outputs.resourceId}/subnets/database-bootstrap' }]
    dnsConfig: { nameServers: ['168.63.129.16'] }
    containers: [
      {
        name: 'postgres-role'
        properties: {
          image: 'docker.io/library/postgres:17-alpine@sha256:cdef2be34fbbd163d0d633177c02d228c6c47937b95fdffe1eefb91914dfd47f'
          command: ['/bin/sh', '-c', replace(loadTextContent('./bootstrap.sh'), '\r\n', '\n')]
          environmentVariables: [
            { name: 'PGHOST', value: postgres.outputs.fqdn! }
            { name: 'PGUSER', value: identity.outputs.name }
            { name: 'BOOTSTRAP_CLIENT_ID', value: identity.outputs.clientId }
            { name: 'PRODUCTS_DB', value: databaseName }
            { name: 'APP_ROLE', value: appName }
            { name: 'APP_OBJECT_ID', value: app.outputs.systemAssignedMIPrincipalId! }
            { name: 'APP_TENANT_ID', value: tenant().tenantId }
          ]
          resources: { requests: { cpu: 1, memoryInGB: 1 } }
        }
      }
    ]
  }
}

resource previewDatabaseBootstrap 'Microsoft.ContainerInstance/containerGroups@2023-05-01' = if (previewEnabled) {
  name: 'aci-products-preview-bootstrap-${environmentName}'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${resourceId('Microsoft.ManagedIdentity/userAssignedIdentities', bootstrapIdentityName)}': {} }
  }
  properties: {
    osType: 'Linux'
    restartPolicy: 'Never'
    subnetIds: [{ id: '${network.outputs.resourceId}/subnets/database-bootstrap' }]
    dnsConfig: { nameServers: ['168.63.129.16'] }
    containers: [
      {
        name: 'preview-postgres-role'
        properties: {
          image: 'docker.io/library/postgres:17-alpine@sha256:cdef2be34fbbd163d0d633177c02d228c6c47937b95fdffe1eefb91914dfd47f'
          command: ['/bin/sh', '-c', replace(loadTextContent('./bootstrap.sh'), '\r\n', '\n')]
          environmentVariables: [
            { name: 'PGHOST', value: previewPostgres!.outputs.fqdn! }
            { name: 'PGUSER', value: identity.outputs.name }
            { name: 'BOOTSTRAP_CLIENT_ID', value: identity.outputs.clientId }
            { name: 'PRODUCTS_DB', value: previewDatabaseName }
            { name: 'APP_ROLE', value: previewRoleName }
            { name: 'APP_OBJECT_ID', value: app.outputs.slots[0].systemAssignedMIPrincipalId! }
            { name: 'APP_TENANT_ID', value: tenant().tenantId }
          ]
          resources: { requests: { cpu: 1, memoryInGB: 1 } }
        }
      }
    ]
  }
}

module workbook './workbook.bicep' = {
  name: 'products-workbook'
  dependsOn: [app, postgres]
  params: {
    environmentName: environmentName
    location: location
    tags: tags
    workspaceResourceId: workspace.id
    appResourceId: appSite.id
    postgresResourceId: resourceId('Microsoft.DBforPostgreSQL/flexibleServers', postgresName)
    insightsResourceId: appInsights.id
  }
}

output appUrl string = 'https://${app.outputs.defaultHostname}'
output appName string = app.outputs.name
output postgresHost string = postgres.outputs.fqdn!
output workbookResourceId string = workbook.outputs.resourceId
output databaseBootstrapName string = databaseBootstrap.name
output previewDatabaseBootstrapName string = previewEnabled ? previewDatabaseBootstrap!.name : ''
output previewPublisherClientId string = previewEnabled ? previewPublisher!.outputs.clientId : ''
output previewPublisherPrincipalId string = previewEnabled ? previewPublisher!.outputs.principalId : ''
output previewSlotResourceId string = previewEnabled ? previewSite.id : ''
