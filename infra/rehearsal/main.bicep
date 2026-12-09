targetScope = 'resourceGroup'

@description('Unique identifier for this workflow attempt, used for the disposable SQL helper.')
@minLength(5)
@maxLength(35)
param runName string

@description('Name of the existing private verification PostgreSQL server.')
param serverName string

@description('Resource ID of the private database helper subnet.')
param subnetId string

@description('Name of the preview slot PostgreSQL role.')
param previewRole string

@description('Principal object ID of the preview slot managed identity.')
param previewPrincipalId string

@description('Base64 encoded EF SQL for the schema at the PR base.')
@secure()
param baselineSql string

@description('Base64 encoded candidate EF migration SQL.')
@secure()
param candidateSql string

@description('Base64 encoded JSON product IDs and versions for successful deletes in the hosted cases.')
param expectedDeletesBase64 string = base64('[]')

@description('Location of the existing helper subnet.')
param location string = resourceGroup().location

resource administrator 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: 'id-products-verification-db'
}

resource migrator 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: 'id-products-verification-migrator'
}

module helper 'br/public:avm/res/container-instance/container-group:0.7.0' = {
  name: '${runName}-verification'
  params: {
    name: 'aci-${runName}-verification'
    location: location
    tags: {
      Environment: 'dev'
      Workload: 'Products'
      Purpose: 'Draft verification'
      Rehearsal: runName
      ManagedBy: 'Bicep'
    }
    enableTelemetry: false
    availabilityZone: -1
    restartPolicy: 'Never'
    subnets: [{ subnetResourceId: subnetId }]
    managedIdentities: { userAssignedResourceIds: [administrator.id, migrator.id] }
    containers: [{
      name: 'postgres-client'
      properties: {
        image: 'docker.io/library/postgres:17-alpine@sha256:cdef2be34fbbd163d0d633177c02d228c6c47937b95fdffe1eefb91914dfd47f'
        command: [
          '/bin/sh'
          '-ec'
          'umask 077; printf %s "$VERIFICATION_SCRIPT" | base64 -d > /tmp/verification.sh; exec /bin/sh /tmp/verification.sh prepare'
        ]
        resources: { requests: { cpu: 1, memoryInGB: '1' } }
        environmentVariables: [
          { name: 'VERIFICATION_SCRIPT', value: base64(loadTextContent('database.sh')) }
          { name: 'PGHOST', value: '${serverName}.postgres.database.azure.com' }
          { name: 'PREVIEW_ROLE', value: previewRole }
          { name: 'PREVIEW_PRINCIPAL_ID', value: previewPrincipalId }
          { name: 'ADMIN_CLIENT_ID', value: administrator.properties.clientId }
          { name: 'MIGRATOR_CLIENT_ID', value: migrator.properties.clientId }
          { name: 'MIGRATOR_PRINCIPAL_ID', value: migrator.properties.principalId }
          { name: 'BASELINE_SQL', secureValue: baselineSql }
          { name: 'CANDIDATE_SQL', secureValue: candidateSql }
          { name: 'EXPECTED_DELETES_BASE64', value: expectedDeletesBase64 }
        ]
      }
    }]
  }
}
