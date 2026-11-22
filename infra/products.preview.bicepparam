using './main.bicep'

param owner = 'preview-owner'
param costCenter = 'preview-cost-center'

// Fixture value for snapshot validation and Azure what-if.
param postgresPassword = '123dummy'
