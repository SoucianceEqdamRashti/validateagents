#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][guid]$Subscription,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9._()-]+$')][string]$ResourceGroup,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9._-]+$')][string]$StackName,
    [string]$ProbeKey = $env:PRODUCTS_TELEMETRY_API_KEY
)

$ErrorActionPreference = 'Stop'
function Read-AzureJson([string[]]$Arguments) {
    $result = az @Arguments --subscription $Subscription --output json
    if ($LASTEXITCODE -ne 0) { throw 'Could not verify the live Azure release target.' }
    ConvertFrom-Json -InputObject ($result -join "`n") -NoEnumerate
}

function Read-StackOutput($Output) {
    if ($Output -is [string]) { return $Output }
    if ($Output.value -is [string]) { return $Output.value }
}

if ($ProbeKey -cnotmatch '\A[0-9a-f]{64}\z') {
    throw 'Configure a valid Products telemetry API key before releasing.'
}

$scope = "/subscriptions/$Subscription/resourceGroups/$ResourceGroup/providers"
$stack = Read-AzureJson @('stack', 'group', 'show', '--resource-group', $ResourceGroup, '--name', $StackName)
$appName = Read-StackOutput $stack.outputs.appName
$appUrl = Read-StackOutput $stack.outputs.appUrl
$workbookId = Read-StackOutput $stack.outputs.workbookResourceId
$managedIds = @($stack.resources | Where-Object status -eq 'managed' | ForEach-Object id)
$appId = "$scope/Microsoft.Web/sites/$appName"
$scopePattern = [regex]::Escape($scope)
$workbookPattern = "^$scopePattern/Microsoft[.]Insights/workbooks/[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$"
if ($stack.id -ine "$scope/Microsoft.Resources/deploymentStacks/$StackName" -or
    $stack.provisioningState -ine 'Succeeded' -or
    $appName -cnotmatch '^app-products-[a-z0-9-]+$' -or $appId -inotIn $managedIds -or
    $workbookId -inotIn $managedIds -or $workbookId -notmatch $workbookPattern) {
    throw 'The successful live stack must manage the Products App Service and telemetry workbook.'
}
$insightsIds = @($managedIds -match "^$scopePattern/Microsoft[.]Insights/components/[a-zA-Z0-9._()-]+\z")
if ($insightsIds.Count -ne 1) {
    throw 'The live stack must manage exactly one Application Insights component in the verified resource group.'
}

$app = Read-AzureJson @('webapp', 'show', '--resource-group', $ResourceGroup, '--name', $appName)
if ($app.id -ine $appId -or $app.defaultHostName -cnotmatch '^[a-z0-9.-]+\.azurewebsites\.net$' -or
    $appUrl -cne "https://$($app.defaultHostName)") {
    throw 'The live App Service identity or HTTPS endpoint does not match the deployed stack.'
}

$settings = Read-AzureJson @('webapp', 'config', 'appsettings', 'list', '--resource-group', $ResourceGroup, '--name', $appName)
$hashes = @($settings | Where-Object { $_.name -cmatch '^Authentication__ApiKey__KeyHashes__[0-9]+$' } |
    ForEach-Object value)
$probeDigest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($ProbeKey))).ToLowerInvariant()
if ($probeDigest -cnotin $hashes) {
    throw 'The Products telemetry API key digest is missing from the deployed App Service.'
}

[pscustomobject]@{
    AppName = $appName
    AppUrl = $appUrl
    AppResourceId = $appId
    InsightsResourceId = $insightsIds[0]
    WorkbookId = $workbookId
}
