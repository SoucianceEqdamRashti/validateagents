#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][uri]$AppUrl,
    [Parameter(Mandatory)][string]$WorkbookResourceId,
    [ValidatePattern('^/subscriptions/[a-f0-9-]{36}/resourceGroups/[\w.()-]+/providers/Microsoft.DBforPostgreSQL/flexibleServers/[a-z0-9-]+$')]
    [string]$PostgresResourceId,
    [ValidateRange(1, 60)][int]$MaxAttempts = 60,
    [ValidateRange(1, 60)][int]$RetryDelaySeconds = 30
)

$ErrorActionPreference = 'Stop'

if (!$AppUrl.IsAbsoluteUri -or $AppUrl.Scheme -ne 'https') {
    throw 'The Products API telemetry probe requires an HTTPS URL.'
}
if ($env:PRODUCTS_TELEMETRY_API_KEY -cnotmatch '\A[0-9a-f]{64}\z') {
    throw 'Configure a valid Products telemetry API key before running the probe.'
}

function Get-AzureToken([string]$Resource) {
    $token = az account get-access-token --resource $Resource --query accessToken --output tsv
    if ($LASTEXITCODE -ne 0 -or !$token) { throw "Could not authenticate to $Resource." }
    return $token
}

function Test-RequestTimeout([Exception]$Exception) {
    for ($failure = $Exception; $failure; $failure = $failure.InnerException) {
        if ($failure -is [System.TimeoutException] -or
            $failure -is [System.Threading.Tasks.TaskCanceledException] -or
            ($failure -is [Microsoft.PowerShell.Commands.HttpResponseException] -and
                $failure.Response.StatusCode -eq [System.Net.HttpStatusCode]::GatewayTimeout)) {
            return $true
        }
    }
    return $false
}

$armHeaders = @{ Authorization = "Bearer $(Get-AzureToken 'https://management.azure.com/')" }
$workbook = Invoke-RestMethod -Headers $armHeaders -TimeoutSec 20 `
    -Uri "https://management.azure.com${WorkbookResourceId}?api-version=2023-06-01&canFetchContent=true"
$workspaceId = $workbook.properties.sourceId
if (!$workspaceId -or !$workbook.properties.serializedData) {
    throw 'The deployed workbook is missing its Log Analytics workspace or query definition.'
}
$workspace = Invoke-RestMethod -Headers $armHeaders -TimeoutSec 20 `
    -Uri "https://management.azure.com${workspaceId}?api-version=2023-09-01"
$workspaceCustomerId = $workspace.properties.customerId
if (!$workspaceCustomerId) { throw 'Could not resolve the workbook workspace ID.' }

$definition = $workbook.properties.serializedData | ConvertFrom-Json -Depth 100
$apiPaneTitle = 'API requests and failures'
$paneTitles = $apiPaneTitle, 'PostgreSQL CPU, memory and storage', 'PostgreSQL active and failed connections'
$panes = foreach ($title in $paneTitles) {
    $pane = $definition.items | Where-Object { $_.content.title -eq $title }
    if (@($pane).Count -ne 1 -or !$pane.content.query -or
        @($pane.content.crossComponentResources).Count -ne 1 -or $workspaceId -notin $pane.content.crossComponentResources) {
        throw "Expected one workbook query targeting the deployed workspace for '$title'."
    }
    $pane.content
}

$logHeaders = @{ Authorization = "Bearer $(Get-AzureToken 'https://api.loganalytics.io')" }
$queryUri = "https://api.loganalytics.io/v1/workspaces/$workspaceCustomerId/query"
$probeUri = "$($AppUrl.AbsoluteUri.TrimEnd('/'))/api/products/-1"
function Invoke-ProductsTelemetryProbe {
    $probeAttempts = 3
    for ($probeAttempt = 1; $probeAttempt -le $probeAttempts; $probeAttempt++) {
        $probeStarted = [DateTimeOffset]::UtcNow.ToString('o')
        try {
            $probe = Invoke-WebRequest -Uri $probeUri -Headers @{ 'X-API-Key' = $env:PRODUCTS_TELEMETRY_API_KEY } `
                -MaximumRedirection 0 -TimeoutSec 30 -SkipHttpErrorCheck
            break
        }
        catch {
            if (!(Test-RequestTimeout $_.Exception)) {
                throw "The HTTPS Products API telemetry probe could not complete ($($_.Exception.GetType().Name))."
            }
            if ($probeAttempt -eq $probeAttempts) {
                throw "The HTTPS Products API telemetry probe timed out after $probeAttempts attempts."
            }
            Write-Warning "Products API telemetry probe attempt $probeAttempt timed out."
            Start-Sleep -Seconds $RetryDelaySeconds
        }
    }

    if ($probe.StatusCode -notin 200, 404) {
        throw "Products API telemetry probe returned HTTP $($probe.StatusCode)."
    }

    Write-Host "Products API probe returned HTTP $($probe.StatusCode) at $probeStarted."
    return $probeStarted
}

$started = Invoke-ProductsTelemetryProbe
Write-Host "Looking for records generated from $started."

$firstWorkbookRows = @{}
$observingNativeMetrics = [bool]$PostgresResourceId
$metricNames = 'cpu_percent', 'active_connections'
$freshAfter = [DateTimeOffset]$started
# Azure Monitor requires a range of at least one minute. Keep the freshness cutoff at the probe.
$nativeStart = $freshAfter.UtcDateTime.AddMinutes(-1).ToString('s') + 'Z'
for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
    $now = [DateTimeOffset]::UtcNow
    $timeRange = "$started/$($now.ToString('o'))"
    if ($observingNativeMetrics) {
        try {
            $range = [Uri]::EscapeDataString("$nativeStart/$($now.UtcDateTime.ToString('s'))Z")
            $url = "https://management.azure.com$PostgresResourceId/providers/Microsoft.Insights/metrics" +
                "?api-version=2023-10-01&metricnames=$($metricNames -join ',')&aggregation=Average&interval=PT1M&timespan=$range"
            $metrics = Invoke-RestMethod -Uri $url -Headers $armHeaders -TimeoutSec 5 -MaximumRedirection 0
            $fresh = @($metrics.value | Where-Object {
                $_.name.value -in $metricNames -and @($_.timeseries.data | Where-Object {
                    $null -ne $_.average -and $_.timeStamp -and
                    ([DateTimeOffset]$_.timeStamp) -ge $freshAfter
                }).Count
            } | ForEach-Object { $_.name.value } | Sort-Object -Unique)
            if ($fresh.Count -eq $metricNames.Count) {
                Write-Host "Fresh native PostgreSQL metrics first observed at $([DateTimeOffset]::UtcNow.ToString('o'))."
                $observingNativeMetrics = $false
            }
        } catch {
            Write-Warning 'The advisory native metrics probe was unavailable. Workbook verification continues.'
            $observingNativeMetrics = $false
        }
    }
    $missing = @(foreach ($pane in $panes) {
        $body = @{ query = $pane.query; timespan = $timeRange } | ConvertTo-Json -Compress
        try {
            $result = Invoke-RestMethod -Uri $queryUri -Method Post -Headers $logHeaders `
                -ContentType 'application/json' -Body $body -TimeoutSec 20
        }
        catch {
            if (!(Test-RequestTimeout $_.Exception)) { throw }
            Write-Warning "Attempt $attempt. '$($pane.title)' query timed out."
            "$($pane.title) (query timed out)"
            continue
        }
        if (!$result.tables) { throw "Log Analytics returned no query result for '$($pane.title)'." }
        $rowCount = $result.tables[0].rows.Count
        Write-Host "Attempt $attempt. '$($pane.title)' returned $rowCount row(s)."
        if (!$rowCount) {
            $pane.title
        } elseif (!$firstWorkbookRows.ContainsKey($pane.title)) {
            $firstWorkbookRows[$pane.title] = [DateTimeOffset]::UtcNow.ToString('o')
            Write-Host "Fresh workbook data for '$($pane.title)' first observed at $($firstWorkbookRows[$pane.title])."
        }
    })
    if (!$missing.Count) {
        if ($observingNativeMetrics) {
            Write-Host 'The workbook passed before the advisory native metrics probe observed fresh data for both metrics.'
        }
        Write-Host 'Fresh API and PostgreSQL telemetry verified in the deployed workbook queries.'
        return
    }
    if ($attempt -lt $MaxAttempts) {
        # A newly provisioned workspace can reject early exports instead of retrying them.
        if ($attempt % 5 -eq 0 -and $apiPaneTitle -in $missing) {
            $null = Invoke-ProductsTelemetryProbe
        }
        Start-Sleep -Seconds $RetryDelaySeconds
    }
}

throw "No fresh telemetry in the following workbook panes after $MaxAttempts attempts: $($missing -join ', ')."
