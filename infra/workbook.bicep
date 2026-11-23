targetScope = 'resourceGroup'

@description('Environment used in the workbook name and display name.')
param environmentName string

@description('Azure region for the workbook.')
param location string

@description('Tags applied to the workbook.')
param tags object

@description('Resource ID of the Log Analytics workspace that receives workload telemetry.')
param workspaceResourceId string

@description('Resource ID of the monitored App Service.')
param appResourceId string

@description('Resource ID of the monitored PostgreSQL flexible server.')
param postgresResourceId string

@description('Resource ID of the Application Insights component for the API.')
param insightsResourceId string

var workbookItems = [for query in loadJsonContent('./workbook-queries.json'): {
  type: 3
  name: query.title
  content: {
    version: 'KqlItem/1.0'
    title: query.title
    query: replace(replace(replace(query.kql, '{AppId}', appResourceId), '{PostgresId}', postgresResourceId), '{InsightsId}', insightsResourceId)
    size: 1
    timeContext: { durationMs: 86400000 }
    queryType: 0
    resourceType: 'microsoft.operationalinsights/workspaces'
    crossComponentResources: [workspaceResourceId]
    visualization: query.visualization
  }
}]

resource workbook 'Microsoft.Insights/workbooks@2023-06-01' = {
  name: guid(resourceGroup().id, 'products-health', environmentName)
  location: location
  kind: 'shared'
  tags: tags
  properties: {
    displayName: 'Products workload health (${environmentName})'
    category: 'workbook'
    sourceId: workspaceResourceId
    serializedData: string({
      version: 'Notebook/1.0'
      items: workbookItems
      fallbackResourceIds: [workspaceResourceId]
    })
  }
}

@description('Resource ID of the shared Products workload health workbook.')
output resourceId string = workbook.id
