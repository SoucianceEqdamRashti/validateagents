#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputPath,
    [string]$Endpoint = $env:SLOT_ENDPOINT,
    [string]$CasesJson = $env:PREVIEW_CASES,
    [string]$ApiKey = $env:PROBE_API_KEY,
    [switch]$RequireSequentialFixtures,
    [switch]$CleanFixtures,
    [switch]$Loopback
)
$ErrorActionPreference = 'Stop'
$requestOptions = @{ MaximumRedirection = 0; TimeoutSec = 10; SkipHttpErrorCheck = $true }
if ($Loopback) {
    if ($Endpoint -cnotmatch '\Ahttp://127\.0\.0\.1:([1-9][0-9]{0,4})\z' -or
        [int]$Matches[1] -gt 65535 -or $ApiKey -notmatch '^[a-f0-9]{64}$') {
        throw 'Loopback acceptance requires a numeric IPv4 loopback endpoint with an explicit port and a probe key.'
    }
    $requestOptions.NoProxy = $true
} elseif ($Endpoint -cnotmatch '^https://app-products-dev-[a-z0-9]+-preview\.azurewebsites\.net$' -or
          $ApiKey -notmatch '^[a-f0-9]{64}$') {
    throw 'The acceptance runner requires the designated dev preview endpoint and probe key.'
}
$cases = @(ConvertFrom-Json -InputObject $CasesJson -AsHashtable -NoEnumerate)
$cases = @($cases[0])
$methods = @{ create = 'POST'; read = 'GET'; update = 'PUT'; delete = 'DELETE' }
if ($cases.Count -lt 1 -or $cases.Count -gt 12) { throw 'Expected 1 to 12 hosted acceptance cases.' }

$index = 0
$cleanupFailed = $false
$results = foreach ($case in $cases) {
    $index++
    $name = "Hosted acceptance $env:GITHUB_RUN_ID-$env:GITHUB_RUN_ATTEMPT-$index"
    $fixtureId = $currentTag = $staleTag = $null
    $price = 1
    $failed = $false
    $fixtureDeleted = $false
    if ($case.steps.Count -lt 2 -or $case.steps.Count -gt 12 -or
        $case.steps[0].action -cne 'create' -or $case.steps[0].status -ne 201 -or
        $case.steps[1].action -cne 'read' -or $case.steps[1].status -ne 200 -or
        $case.steps[0].anonymous -or $case.steps[1].anonymous) {
        throw 'Each case must create and read its own authenticated fixture.'
    }
    $rows = foreach ($step in $case.steps) {
        $action = $step.action
        $row = [ordered]@{ action = $action; expected = $step.status; observed = 'Skipped'; passed = $false }
        if (!$failed) {
            $failed = $true
            try {
                if (!$methods.ContainsKey($action)) { throw 'Unsupported acceptance action.' }
                $headers = @{ Accept = 'application/json' }
                if (!$step.anonymous) { $headers['X-API-Key'] = $ApiKey }
                if ($step.precondition) {
                    $tag = @{ current = $currentTag; stale = $staleTag }[$step.precondition]
                    if (!$tag) { throw 'Required ETag unavailable.' }
                    $headers['If-Match'] = $tag
                }
                $path = '/api/products'
                if ($action -ceq 'create') {
                    if ($null -ne $fixtureId) { throw 'Fixture already created.' }
                } else {
                    if ($null -eq $fixtureId) { throw 'Fixture ownership could not be established.' }
                    $path += "/$fixtureId"
                }
                $request = @{ Uri = "$Endpoint$path"; Method = $methods[$action]; Headers = $headers }
                if ($action -in 'create', 'update') {
                    $request.ContentType = 'application/json'
                    $request.Body = @{ name = $name; price = 1 + [int]($action -eq 'update') } | ConvertTo-Json -Compress
                }
                $response = Invoke-WebRequest @request @requestOptions
                $row.observed = [int]$response.StatusCode
                if ($row.observed -eq $row.expected) {
                    if ($action -ceq 'create') {
                        $product = ConvertFrom-Json $response.Content
                        if ($product.id -isnot [long] -or $product.id -le 0) { throw 'Invalid fixture identifier.' }
                        if ($RequireSequentialFixtures -and $product.id -ne $index) {
                            throw 'The fixture ID differs from the disposable database sequence.'
                        }
                        $fixtureId = $product.id
                    } elseif ($action -ceq 'read' -and $row.observed -eq 200) {
                        $product = ConvertFrom-Json $response.Content
                        if ($product.id -ne $fixtureId -or $product.name -cne $name -or $product.price -ne $price) {
                            throw 'Fixture contents differ.'
                        }
                        $etag = [string]($response.Headers['ETag'] | Select-Object -First 1)
                        if ($etag -cmatch '^"[!#-~]{1,128}"$' -and $etag -cne $currentTag) {
                            $staleTag = $currentTag
                            $currentTag = $etag
                        }
                    } elseif ($action -ceq 'update' -and $row.observed -lt 300) {
                        $price = 2
                    } elseif ($action -ceq 'delete' -and $row.observed -eq 204) {
                        $fixtureDeleted = $true
                    }
                    $row.passed = $true
                    $failed = $false
                }
            } catch {
                $row.observed = 'Request or fixture validation failed'
            }
        }
        $row
    }
    $cleanup = 'skipped'
    if ($CleanFixtures -and $null -ne $fixtureId) {
        $cleanup = if ($fixtureDeleted) { 'delete-acknowledged' } else { 'verified-absent' }
        if (!$fixtureDeleted) {
            try {
                $uri = "$Endpoint/api/products/$fixtureId"
                $headers = @{ Accept = 'application/json'; 'X-API-Key' = $ApiKey }
                $response = Invoke-WebRequest -Method GET -Uri $uri -Headers $headers @requestOptions
                if ($response.StatusCode -ne 404) {
                    if ($response.StatusCode -ne 200) { throw 'Fixture could not be checked before cleanup.' }
                    $product = ConvertFrom-Json $response.Content
                    $tag = [string]($response.Headers['ETag'] | Select-Object -First 1)
                    if ($product.id -ne $fixtureId -or $product.name -cne $name -or $tag -cnotmatch '^"[!#-~]{1,128}"$') {
                        throw 'Fixture ownership could not be verified before cleanup.'
                    }
                    $headers['If-Match'] = $tag
                    $removed = Invoke-WebRequest -Method DELETE -Uri $uri -Headers $headers @requestOptions
                    if ($removed.StatusCode -ne 204) { throw 'Fixture cleanup was rejected.' }
                    $cleanup = 'delete-acknowledged'
                }
            } catch {
                $cleanup = 'failed'
                $cleanupFailed = $true
            }
        }
    }
    @{ id = $case.id; requirement = $case.requirement; steps = @($rows); fixtureCleanup = $cleanup }
}
ConvertTo-Json -InputObject @($results) -Depth 8 | Set-Content -LiteralPath $OutputPath
if (@($results | ForEach-Object { $_.steps } | Where-Object { !$_.passed }).Count) {
    throw 'Hosted acceptance failed. See the HTTP results artifact.'
}
if ($cleanupFailed) { throw 'Hosted fixture cleanup failed. See the HTTP results artifact.' }
