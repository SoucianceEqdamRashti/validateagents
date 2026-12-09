using './main.bicep'

param owner = 'preview-owner'
param costCenter = 'preview-cost-center'
param previewProbeKeyHash = '3333333333333333333333333333333333333333333333333333333333333333'
param verificationServerName = 'psql-products-verification-example1'
param previewCutoverPrincipalId = 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee'
param apiKeyHashes = [
  '1111111111111111111111111111111111111111111111111111111111111111'
  '2222222222222222222222222222222222222222222222222222222222222222'
]
