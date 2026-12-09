using './main.bicep'

param phase = {
  kind: 'database'
  adminPrincipalId: 'c0ffee00-cafe-4000-8000-000000000002'
}
param appResourceGroupName = 'rg-products-dev-snapshot'
param rehearsalPrincipalId = 'c0ffee00-cafe-4000-8000-000000000001'
param location = 'swedencentral'
param owner = 'Products Platform'
param costCenter = 'Products Verification'
