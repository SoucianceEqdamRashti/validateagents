using './rehearsal-access.bicep'

param appResourceGroupName = 'rg-products-dev-snapshot'
param appName = 'app-products-dev-snapshot'
param rehearsalResourceGroupName = 'rg-products-rehearsal-snapshot'
param location = 'swedencentral'
param githubSubjectPrefix = 'repo:example-engineering@12345/example-products@67890'
