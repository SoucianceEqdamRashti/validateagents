targetScope = 'resourceGroup'

@description('Unique identifier for this workflow attempt, used only for disposable resources.')
@minLength(5)
@maxLength(35)
param runName string

@description('Name of the existing private dev PostgreSQL server.')
param serverName string

@description('Resource group containing the existing dev PostgreSQL server and bootstrap identity.')
param appResourceGroupName string

@description('Resource ID of the existing private database helper subnet.')
param subnetId string

@description('Name of the existing PostgreSQL bootstrap identity.')
param bootstrapIdentityName string

@description('Name of the preview slot PostgreSQL role.')
param previewRole string

@description('Base64 encoded EF SQL for the schema at the PR base.')
param baselineSql string

@description('Base64 encoded candidate EF migration SQL.')
param candidateSql string

@description('JSON array of product IDs and versions for successful deletes in the hosted cases.')
param expectedDeletes string = '[]'

@description('Location of the existing helper subnet.')
param location string = resourceGroup().location

var databaseName = 'products_${replace(runName, '-', '_')}'
var tags = {
  Environment: 'dev'
  Workload: 'Products'
  Purpose: 'Draft migration rehearsal'
  Rehearsal: runName
  ManagedBy: 'Bicep'
}
var helperImage = 'docker.io/library/postgres:17-alpine@sha256:cdef2be34fbbd163d0d633177c02d228c6c47937b95fdffe1eefb91914dfd47f'
var helperCommand = [
  '/bin/sh'
  '-ec'
  'umask 077; printf %s "$REHEARSAL_SCRIPT" | base64 -d > /tmp/rehearsal.sh; if /bin/sh /tmp/rehearsal.sh "$REHEARSAL_PHASE"; then exit 0; fi; echo REHEARSAL_HELPER_FAILED; test "$REHEARSAL_PHASE" = access && exec sleep 7200; exit 1'
]
var commonEnvironment = [
  { name: 'REHEARSAL_SCRIPT', value: base64(loadTextContent('database.sh')) }
  { name: 'PGHOST', value: '${serverName}.postgres.database.azure.com' }
  { name: 'REHEARSAL_DATABASE', value: databaseName }
  { name: 'PREVIEW_ROLE', value: previewRole }
]

resource bootstrap 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: bootstrapIdentityName
  scope: resourceGroup(appResourceGroupName)
}

module database 'br/public:avm/res/db-for-postgre-sql/flexible-server/database:0.1.0' = {
  name: '${runName}-database'
  scope: resourceGroup(appResourceGroupName)
  params: {
    name: databaseName
    flexibleServerName: serverName
    enableTelemetry: false
  }
}

module migrationIdentity 'br/public:avm/res/managed-identity/user-assigned-identity:0.6.0' = {
  name: '${runName}-identity'
  params: {
    name: 'id-${runName}-migration'
    location: location
    tags: tags
    enableTelemetry: false
  }
}

module accessHelper 'br/public:avm/res/container-instance/container-group:0.7.0' = {
  name: '${runName}-access'
  params: {
    name: 'aci-${runName}-access'
    location: location
    tags: tags
    enableTelemetry: false
    availabilityZone: -1
    restartPolicy: 'Never'
    subnets: [{ subnetResourceId: subnetId }]
    managedIdentities: { userAssignedResourceIds: [bootstrap.id] }
    containers: [{
      name: 'postgres-client'
      properties: {
        image: helperImage
        command: helperCommand
        resources: { requests: { cpu: 1, memoryInGB: '1' } }
        environmentVariables: concat(commonEnvironment, [
          { name: 'REHEARSAL_PHASE', value: 'access' }
          { name: 'PGUSER', value: bootstrap.name }
          { name: 'CLIENT_ID', value: bootstrap.properties.clientId }
          { name: 'MIGRATION_PRINCIPAL_ID', value: migrationIdentity.outputs.principalId }
          { name: 'STACK_DATABASE', value: database.outputs.name }
        ])
      }
    }]
  }
}

module migrationHelper 'br/public:avm/res/container-instance/container-group:0.7.0' = {
  name: '${runName}-migration'
  params: {
    name: 'aci-${runName}-migration'
    location: location
    tags: tags
    enableTelemetry: false
    availabilityZone: -1
    restartPolicy: 'Never'
    subnets: [{ subnetResourceId: subnetId }]
    managedIdentities: { userAssignedResourceIds: [migrationIdentity.outputs.resourceId] }
    containers: [{
      name: 'postgres-client'
      properties: {
        image: helperImage
        command: helperCommand
        resources: { requests: { cpu: 1, memoryInGB: '1' } }
        environmentVariables: concat(commonEnvironment, [
          { name: 'REHEARSAL_PHASE', value: 'migrate' }
          { name: 'PGUSER', value: '${databaseName}_migrator' }
          { name: 'CLIENT_ID', value: migrationIdentity.outputs.clientId }
          { name: 'BASELINE_SQL', value: baselineSql }
          { name: 'CANDIDATE_SQL', value: candidateSql }
          { name: 'EXPECTED_DELETES', value: expectedDeletes }
          { name: 'ACCESS_HELPER', value: accessHelper.outputs.name }
        ])
      }
    }]
  }
}

@description('Resource ID of the database owned by this stack.')
output databaseResourceId string = database.outputs.resourceId
