#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputPath,
    [string]$Endpoint = $env:CONTAINER_ENDPOINT,
    [string]$CasesJson = $env:PREVIEW_CASES,
    [string]$ApiKey = $env:PROBE_API_KEY,
    [string]$SubmitterKey = $env:PROBE_SUBMITTER_KEY,
    [string]$ApproverKey = $env:PROBE_APPROVER_KEY,
    [switch]$RequireSequentialFixtures,
    [switch]$CleanFixtures
)
$ErrorActionPreference = 'Stop'
if ($Endpoint -cnotmatch '\Ahttp://127\.0\.0\.1:([1-9][0-9]{0,4})\z' -or
    [int]$Matches[1] -gt 65535 -or $ApiKey -notmatch '^[a-f0-9]{64}$') {
    throw 'Acceptance requires a numeric IPv4 loopback endpoint with an explicit port and a probe key.'
}
$requestOptions = @{ MaximumRedirection = 0; TimeoutSec = 10; SkipHttpErrorCheck = $true; NoProxy = $true }
$cases = @(ConvertFrom-Json -InputObject $CasesJson -AsHashtable -NoEnumerate)
$cases = @($cases[0])
$methods = @{
    create = 'POST'; read = 'GET'; head = 'HEAD'; update = 'PUT'; delete = 'DELETE'; approve = 'POST'
    replay = 'POST'; conflict = 'POST'; 'anonymous-replay' = 'POST'
}
if ($cases.Count -lt 1 -or $cases.Count -gt 12) { throw 'Expected 1 to 12 hosted acceptance cases.' }

$index = 0
$cleanupFailed = $false
$results = foreach ($case in $cases) {
    $index++
    $name = "Hosted acceptance $env:GITHUB_RUN_ID-$env:GITHUB_RUN_ATTEMPT-$index"
    $isApproval = $case.kind -ceq 'approval'
    $isKeyed = $case.kind -ceq 'keyed-create'
    $idempotencyKey = if ($isKeyed) { [guid]::NewGuid().ToString() }
    if ($isApproval) {
        if ($SubmitterKey -cnotmatch '^[a-f0-9]{64}$' -or $ApproverKey -cnotmatch '^[a-f0-9]{64}$' -or
            $SubmitterKey -ceq $ApproverKey) { throw 'Approval smoke requires distinct submitter and approver keys.' }
        $name = "Review $name"
    }
    $fixtureId = $submissionId = $currentTag = $staleTag = $creationLocation = $null
    $price = 1
    $failed = $false
    $fixtureDeleted = $false
    $createStatus = if ($isApproval) { 202 } else { 201 }
    $firstReadStatus = if ($isApproval) { 404 } else { 200 }
    if ($case.steps.Count -lt 2 -or $case.steps.Count -gt 12 -or
        $case.steps[0].action -cne 'create' -or $case.steps[0].status -ne $createStatus -or
        $case.steps[1].action -cne 'read' -or $case.steps[1].status -ne $firstReadStatus -or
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
                $isRetry = $action -cin 'replay', 'conflict', 'anonymous-replay'
                if ($isRetry -and (!$isKeyed -or $null -eq $fixtureId)) {
                    throw 'Keyed retry requires an established keyed fixture.'
                }
                $headers = @{ Accept = 'application/json' }
                if (!$step.anonymous -and $action -cne 'anonymous-replay') {
                    $headers['X-API-Key'] = if ($action -ceq 'approve' -and $isApproval) { $ApproverKey }
                    elseif ($isApproval -and $action -ceq 'create') { $SubmitterKey }
                    else { $ApiKey }
                }
                if ($isRetry -or ($isKeyed -and $action -ceq 'create')) {
                    $headers['Idempotency-Key'] = $idempotencyKey
                }
                if ($step.precondition) {
                    $tag = @{ current = $currentTag; stale = $staleTag }[$step.precondition]
                    if (!$tag) { throw 'Required ETag unavailable.' }
                    $headers['If-Match'] = $tag
                }
                $path = '/api/products'
                if ($action -ceq 'create') {
                    if ($null -ne $fixtureId) { throw 'Fixture already created.' }
                } elseif (!$isRetry) {
                    if ($null -eq $fixtureId) { throw 'Fixture ownership could not be established.' }
                    $path += "/$fixtureId"
                    if ($action -ceq 'approve') {
                        if (!$isApproval -or !$submissionId) { throw 'No approval submission was created for this fixture.' }
                        $path += "/approvals/$submissionId/approve"
                    }
                }
                $request = @{ Uri = "$Endpoint$path"; Method = $methods[$action]; Headers = $headers }
                if ($isRetry -or $action -cin 'create', 'update') {
                    $request.ContentType = 'application/json'
                    $request.Body = @{ name = $name; price = 1 + [int]($action -cin 'update', 'conflict') } | ConvertTo-Json -Compress
                }
                $response = Invoke-WebRequest @request @requestOptions
                $row.observed = [int]$response.StatusCode
                if ($row.observed -eq $row.expected) {
                    if ($action -ceq 'create' -and $isApproval) {
                        $submission = ConvertFrom-Json $response.Content
                        $parsedId = [guid]::Empty
                        if ($submission.productId -isnot [long] -or $submission.productId -le 0 -or
                            ![guid]::TryParse($submission.submissionId, [ref]$parsedId) -or $parsedId -eq [guid]::Empty -or
                            $submission.status -cne 'pending' -or $submission.name -cne $name -or
                            $submission.price -ne $price -or $submission.submittedBy -cne 'ci-submitter') {
                            throw 'Invalid pending approval fixture.'
                        }
                        $fixtureId = $submission.productId
                        $submissionId = $parsedId
                    } elseif ($action -ceq 'approve') {
                        $decision = ConvertFrom-Json $response.Content
                        if ($decision.status -cne 'approved' -or $decision.productId -ne $fixtureId -or
                            $decision.submissionId -ne $submissionId.ToString() -or $decision.decidedBy -cne 'ci-approver') {
                            throw 'Approval was not recorded for the submitted fixture and approver.'
                        }
                    } elseif ($action -ceq 'create') {
                        $product = ConvertFrom-Json $response.Content
                        if ($product.id -isnot [long] -or $product.id -le 0) { throw 'Invalid fixture identifier.' }
                        if ($RequireSequentialFixtures -and $product.id -ne $index) {
                            throw 'The fixture ID differs from the disposable database sequence.'
                        }
                        $fixtureId = $product.id
                        if ($isKeyed) {
                            $creationLocation = [string]($response.Headers['Location'] | Select-Object -First 1)
                            $fixturePath = "/api/products/$fixtureId"
                            if ($product.name -cne $name -or $product.price -ne 1 -or
                                $creationLocation -cnotin $fixturePath, "$Endpoint$fixturePath") {
                                throw 'Keyed creation did not return the expected product and Location.'
                            }
                        }
                    } elseif ($action -ceq 'replay') {
                        $product = ConvertFrom-Json $response.Content
                        $location = [string]($response.Headers['Location'] | Select-Object -First 1)
                        if ($product.id -isnot [long] -or $product.id -ne $fixtureId -or
                            $product.name -cne $name -or $product.price -ne 1 -or $location -cne $creationLocation) {
                            throw 'Keyed replay did not return the original product and Location.'
                        }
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
                    } elseif ($action -ceq 'head') {
                        $tag = [string]($response.Headers['ETag'] | Select-Object -First 1)
                        if ($response.RawContentLength -ne 0 -or
                            ($row.observed -eq 200 -and (!$currentTag -or $tag -cne $currentTag)) -or
                            ($row.observed -ne 200 -and $tag)) {
                            throw 'HEAD did not match the empty response and ETag contract.'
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
