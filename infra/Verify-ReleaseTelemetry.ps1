#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][uri]$AppUrl,
    [Parameter(Mandatory)][ValidatePattern('\A/subscriptions/[0-9a-f-]{36}/resourceGroups/[\w.()-]+/providers/Microsoft\.Insights/workbooks/[0-9a-f-]{36}\z')]
    [string]$WorkbookResourceId,
    [Parameter(Mandatory)][ValidatePattern('\A/subscriptions/[0-9a-f-]{36}/resourceGroups/[\w.()-]+/providers/Microsoft\.Web/sites/[\w-]+\z')]
    [string]$AppResourceId,
    [Parameter(Mandatory)][ValidatePattern('\A/subscriptions/[0-9a-f-]{36}/resourceGroups/[\w.()-]+/providers/Microsoft\.Insights/components/[\w.-]+\z')]
    [string]$InsightsResourceId,
    [Parameter(Mandatory)][DateTimeOffset]$DeploymentStarted,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$ExpectedCommit,
    [ValidateRange(1, 600)][int]$ObservationSeconds = 120,
    [ValidateRange(1, 900)][int]$IngestionGraceSeconds = 300,
    [ValidateRange(1, 60)][int]$MaxAttempts = 20,
    [ValidateRange(1, 60)][int]$RetryDelaySeconds = 30
)

$ErrorActionPreference = 'Stop'

if (!$AppUrl.IsAbsoluteUri -or $AppUrl.Scheme -ne 'https' -or
    $AppUrl.UserInfo -or $AppUrl.Query -or $AppUrl.Fragment -or $AppUrl.AbsolutePath -ne '/') {
    throw 'The Products release health check requires an HTTPS origin.'
}
if ($DeploymentStarted -ge [DateTimeOffset]::UtcNow) {
    throw 'DeploymentStarted must precede release health verification.'
}

function Get-AzureToken([string]$Resource) {
    $token = az account get-access-token --resource $Resource --query accessToken --output tsv
    if ($LASTEXITCODE -ne 0 -or !$token) { throw "Could not authenticate to $Resource." }
    return $token
}

function Test-RequestTimeout([Exception]$Failure) {
    for ($cause = $Failure; $cause; $cause = $cause.InnerException) {
        if ($cause -is [System.TimeoutException] -or
            $cause -is [System.Threading.Tasks.TaskCanceledException] -or
            ($cause -is [Microsoft.PowerShell.Commands.HttpResponseException] -and
                $cause.Response.StatusCode -eq [System.Net.HttpStatusCode]::GatewayTimeout)) {
            return $true
        }
    }
    return $false
}

function Invoke-ReleaseProbe([string]$Path, [string]$TraceId) {
    $spanId = [guid]::NewGuid().ToString('N').Substring(0, 16)
    $response = Invoke-WebRequest -Uri ([uri]::new($AppUrl, $Path)) -UserAgent $probeAgent `
        -Headers @{ traceparent = "00-$TraceId-$spanId-01" } -MaximumRedirection 0 -TimeoutSec 30 -SkipHttpErrorCheck
    if ($response.StatusCode -ne 200) { throw "Release health probe $Path returned HTTP $($response.StatusCode)." }

    return $response.Content
}

$armHeaders = @{ Authorization = "Bearer $(Get-AzureToken 'https://management.azure.com/')" }
$workbook = Invoke-RestMethod -Headers $armHeaders -TimeoutSec 20 `
    -Uri "https://management.azure.com$($WorkbookResourceId)?api-version=2023-06-01"
$workspaceId = $workbook.properties.sourceId
if ($workspaceId -notmatch '\A/subscriptions/[0-9a-f-]{36}/resourceGroups/[\w.()-]+/providers/Microsoft\.OperationalInsights/workspaces/[\w.-]+\z') {
    throw 'The deployed workbook is missing its Log Analytics workspace.'
}
$workspace = Invoke-RestMethod -Headers $armHeaders -TimeoutSec 20 `
    -Uri "https://management.azure.com$($workspaceId)?api-version=2023-09-01"
$workspaceCustomerId = [guid]::Empty
if (![guid]::TryParseExact($workspace.properties.customerId, 'D', [ref]$workspaceCustomerId) -or
    $workspaceCustomerId -eq [guid]::Empty) {
    throw 'Could not resolve the workbook workspace ID.'
}

$versionTraceId = [guid]::NewGuid().ToString('N')
$probeAgent = "ProductsReleaseHealth/$versionTraceId"
$healthTraceId = [guid]::NewGuid().ToString('N')
Start-Sleep -Seconds $ObservationSeconds
if ((Invoke-ReleaseProbe '/health' $healthTraceId) -cne 'Healthy') {
    throw 'Release health probe /health did not return Healthy.'
}
$versionBody = Invoke-ReleaseProbe '/version' $versionTraceId
try {
    $version = ConvertFrom-Json -InputObject $versionBody -AsHashtable -NoEnumerate
}
catch {
    throw 'Release health probe /version did not return valid commit metadata.'
}
if ($version -isnot [System.Collections.IDictionary] -or $version.Count -ne 1 -or $version.commitSha -cne $ExpectedCommit) {
    throw 'Release health probe /version did not return the expected commit.'
}

$observedUntil = [DateTimeOffset]::UtcNow
$window = "$($DeploymentStarted.UtcDateTime.ToString('o'))/$($observedUntil.UtcDateTime.ToString('o'))"
Write-Host "Release health observation window $window."
Start-Sleep -Seconds $IngestionGraceSeconds

# AppExceptions can be absent until its first event. Other sources are required.
$query = @"
let hostHttp = AppServiceHTTPLogs
    | where _ResourceId =~ '$AppResourceId'
    | summarize HostHealthProbes = countif(UserAgent == '$probeAgent' and CsMethod == 'GET' and CsUriStem == '/health' and ScStatus == 200),
                HostVersionProbes = countif(UserAgent == '$probeAgent' and CsMethod == 'GET' and CsUriStem == '/version' and ScStatus == 200),
                HostHttpErrors = countif(ScStatus between (500 .. 599) or (UserAgent == '$probeAgent' and ScStatus != 200));
let appHttp = AppRequests
    | where _ResourceId =~ '$InsightsResourceId'
    | summarize AppVersionProbes = countif(OperationId == '$versionTraceId' and ResultCode == '200'),
                AppHttpErrors = countif(toint(ResultCode) between (500 .. 599) or (OperationId == '$versionTraceId' and ResultCode != '200'));
let hostFailures = union AppServiceConsoleLogs, AppServicePlatformLogs
    | where _ResourceId =~ '$AppResourceId'
    | extend Detail = coalesce(ResultDescription, Message)
    | where Level in~ ('Error', 'Critical', 'Fatal') or isnotempty(Exception)
        or Detail matches regex @"(?i)(^\s*(fail|crit|error|fatal)\s*:|unhandled exception|host failed to start|hosting failed to start|failed to start (the )?(app|application|site|host|container)|failing site start|did not respond to http pings|didn't respond to http pings|start.?up (failed|failure|exception)|(?:container|process).{0,80}(?:exited|terminated).{0,25}(?:exit code|code)\s*[:=]?\s*-?[1-9][0-9]*)"
    | count;
let appErrors = AppTraces
    | where _ResourceId =~ '$InsightsResourceId' and SeverityLevel >= 3
    | count;
let appExceptions = union isfuzzy=true (datatable(_ResourceId:string)[]), AppExceptions
    | where _ResourceId =~ '$InsightsResourceId'
    | count;
print HostHealthProbes = toscalar(hostHttp | project HostHealthProbes),
      HostVersionProbes = toscalar(hostHttp | project HostVersionProbes),
      AppVersionProbes = toscalar(appHttp | project AppVersionProbes),
      HostErrors = toscalar(hostFailures),
      ApplicationErrors = toscalar(appErrors) + toscalar(appExceptions),
      UnexpectedHttpResponses = toscalar(hostHttp | project HostHttpErrors) + toscalar(appHttp | project AppHttpErrors)
"@
$logHeaders = @{ Authorization = "Bearer $(Get-AzureToken 'https://api.loganalytics.io')" }
$queryUri = "https://api.loganalytics.io/v1/workspaces/$workspaceCustomerId/query"
$body = @{ query = $query; timespan = $window } | ConvertTo-Json -Compress
$columns = 'HostHealthProbes', 'HostVersionProbes', 'AppVersionProbes', 'HostErrors', 'ApplicationErrors', 'UnexpectedHttpResponses'

for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
    $result = $null
    try {
        $result = Invoke-RestMethod -Uri $queryUri -Method Post -Headers $logHeaders `
            -ContentType 'application/json' -Body $body -TimeoutSec 20
    }
    catch {
        if (!(Test-RequestTimeout $_.Exception)) { throw }
        Write-Warning "Release health telemetry query timed out on attempt $attempt."
    }

    if ($null -ne $result) {
        $table = $result.tables | Select-Object -First 1
        if ($result.error -or @($result.tables).Count -ne 1 -or $table.name -cne 'PrimaryResult' -or
            ($table.columns.name -join ',') -cne ($columns -join ',') -or $table.rows.Count -ne 1) {
            throw 'Log Analytics returned invalid or incomplete release health telemetry.'
        }
        $counts = $table.rows[0]
        if ($counts.Count -ne $columns.Count -or
            @($counts | Where-Object { ($_ -isnot [int] -and $_ -isnot [long]) -or $_ -lt 0 }).Count) {
            throw 'Log Analytics returned invalid or incomplete release health counts.'
        }

        $hostHealthProbes, $hostVersionProbes, $appVersionProbes, $hostErrors, $appErrors, $httpErrors = $counts
        Write-Host "Release health telemetry attempt $attempt. Probe counts: host /health=$hostHealthProbes, host /version=$hostVersionProbes, app /version=$appVersionProbes."
        Write-Host "Release health error counts: host=$hostErrors, application=$appErrors, HTTP=$httpErrors."
        if ($hostErrors -or $appErrors -or $httpErrors) {
            throw "Azure release health failures observed (host=$hostErrors, application=$appErrors, HTTP=$httpErrors)."
        }
        if ($hostHealthProbes -gt 0 -and $hostVersionProbes -gt 0 -and $appVersionProbes -gt 0) {
            Write-Host 'The deployed revision passed release health verification.'
            return
        }
    }
    if ($attempt -lt $MaxAttempts) { Start-Sleep -Seconds $RetryDelaySeconds }
}

throw "Fresh release health telemetry was missing or timed out after $MaxAttempts attempts."
