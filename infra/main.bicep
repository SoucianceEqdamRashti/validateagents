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

@description('PostgreSQL administrator password. Supply it from an existing Key Vault in a Bicep parameter file.')
@secure()
param postgresPassword string

var suffix = '${environmentName}-${take(uniqueString(resourceGroup().id), 8)}'
var databaseName = 'products'
var databaseUser = 'productsadmin'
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
    name: 'vnet-products-${environmentName}'
    location: location
    tags: tags
    enableTelemetry: false
    addressPrefixes: ['10.42.0.0/16']
    subnets: [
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
    ]
  }
}

module postgresDns 'br/public:avm/res/network/private-dns-zone:0.8.1' = {
  name: 'products-postgres-dns'
  params: {
    name: 'products-${suffix}.private.postgres.database.azure.com'
    tags: tags
    enableTelemetry: false
    virtualNetworkLinks: [
      {
        name: 'products'
        virtualNetworkResourceId: network.outputs.resourceId
        registrationEnabled: false
        tags: tags
      }
    ]
  }
}

module postgres 'br/public:avm/res/db-for-postgre-sql/flexible-server:0.16.2' = {
  name: 'products-postgres'
  params: {
    name: 'psql-products-${suffix}'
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
    administratorLogin: databaseUser
    administratorLoginPassword: postgresPassword
    authConfig: {
      activeDirectoryAuth: 'Disabled'
      passwordAuth: 'Enabled'
    }
    delegatedSubnetResourceId: '${network.outputs.resourceId}/subnets/postgresql'
    privateDnsZoneArmResourceId: postgresDns.outputs.resourceId
    publicNetworkAccess: 'Disabled'
    serverThreatProtection: 'Disabled'
    enableAdvancedThreatProtection: false
    databases: [
      {
        name: databaseName
      }
    ]
  }
}

module identity 'br/public:avm/res/managed-identity/user-assigned-identity:0.6.0' = {
  name: 'products-identity'
  params: {
    name: 'id-products-${environmentName}'
    location: location
    tags: tags
    enableTelemetry: false
  }
}

module vault 'br/public:avm/res/key-vault/vault:0.14.3' = {
  name: 'products-vault'
  params: {
    name: 'kv-prodapi-${suffix}'
    location: location
    tags: tags
    enableTelemetry: false
    sku: 'standard'
    enableVaultForDeployment: false
    enableVaultForTemplateDeployment: false
    enableVaultForDiskEncryption: false
    publicNetworkAccess: 'Enabled'
  }
}

module connectionString 'br/public:avm/res/key-vault/vault/secret:0.1.2' = {
  name: 'products-connection-string'
  params: {
    keyVaultName: vault.outputs.name
    name: 'products-connection-string'
    tags: tags
    enableTelemetry: false
    value: 'Host=${postgres.outputs.fqdn!};Database=${databaseName};Username=${databaseUser};Password="${replace(postgresPassword, '"', '""')}";SSL Mode=VerifyFull'
    roleAssignments: [
      {
        roleDefinitionIdOrName: 'Key Vault Secrets User'
        principalId: identity.outputs.principalId
        principalType: 'ServicePrincipal'
      }
    ]
  }
}

module plan 'br/public:avm/res/web/serverfarm:0.7.1' = {
  name: 'products-plan'
  params: {
    name: 'asp-products-${environmentName}'
    location: location
    tags: tags
    enableTelemetry: false
    kind: 'linux'
    skuName: 'B1'
    skuCapacity: 1
    zoneRedundant: false
  }
}

module app 'br/public:avm/res/web/site:0.24.0' = {
  name: 'products-app'
  params: {
    name: 'app-products-${suffix}'
    location: location
    tags: tags
    enableTelemetry: false
    kind: 'app,linux'
    serverFarmResourceId: plan.outputs.resourceId
    virtualNetworkSubnetResourceId: '${network.outputs.resourceId}/subnets/app-service'
    publicNetworkAccess: 'Enabled'
    httpsOnly: true
    clientAffinityEnabled: false
    managedIdentities: {
      userAssignedResourceIds: [identity.outputs.resourceId]
    }
    keyVaultAccessIdentityResourceId: identity.outputs.resourceId
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      alwaysOn: true
      minTlsVersion: '1.2'
      scmMinTlsVersion: '1.2'
      ftpsState: 'Disabled'
    }
    configs: [
      {
        name: 'appsettings'
        properties: {
          ConnectionStrings__Products: '@Microsoft.KeyVault(SecretUri=${connectionString.outputs.secretUri})'
        }
      }
    ]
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
  }
}

output appUrl string = 'https://${app.outputs.defaultHostname}'
output postgresHost string = postgres.outputs.fqdn!
