#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$TlcJar,
    [string]$ResultsDirectory = 'TestResults/auth-01-model-mutations'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$expectedJarHash = '936A262061C914694DFD669A543BE24573C45D5AA0FF20A8B96B23D01E050E88'
$jar = (Get-Item -LiteralPath $TlcJar).FullName
if ((Get-FileHash -LiteralPath $jar).Hash -cne $expectedJarHash) {
    throw 'TLC jar does not match the pinned SHA-256.'
}

$results = (New-Item -ItemType Directory -Force -Path $ResultsDirectory).FullName
$modulePath = Join-Path $PSScriptRoot 'Auth01.tla'
$configPath = Join-Path $PSScriptRoot 'Auth01.cfg'
$moduleHash = (Get-FileHash -LiteralPath $modulePath).Hash.ToLowerInvariant()
$configHash = (Get-FileHash -LiteralPath $configPath).Hash.ToLowerInvariant()
$source = Get-Content -LiteralPath $modulePath -Raw

# These faults change only the abstract model in separate generated directories.
$plan = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'mutation-plan.json') | ConvertFrom-Json
$mutations = $plan.mutations
if ($plan.schemaVersion -ne 1 -or !$mutations -or @($mutations.id | Select-Object -Unique).Count -ne $mutations.Count) {
    throw 'Expected a nonempty AUTH-01 mutation plan with unique IDs.'
}

$evidence = foreach ($mutation in $mutations) {
    $work = (New-Item -ItemType Directory -Force -Path (Join-Path $results $mutation.id)).FullName
    $logPath = Join-Path $work 'tlc.log'
    $occurrences = [regex]::Matches($source, [regex]::Escape($mutation.from)).Count
    if ($occurrences -ne 1) {
        throw "Mutation $($mutation.id) requires exactly one source match, found $occurrences."
    }
    $mutatedPath = Join-Path $work 'Auth01.tla'
    [IO.File]::WriteAllText($mutatedPath, $source.Replace($mutation.from, $mutation.to))
    Copy-Item -LiteralPath $configPath -Destination $work
    $arguments = @(
        '-XX:+UseParallelGC', '-Xmx512m', '-jar', $jar, '-workers', '1',
        '-metadir', 'metadata', '-config', 'Auth01.cfg', 'Auth01.tla'
    )
    Push-Location $work
    try {
        & java @arguments 2>&1 | Out-File -LiteralPath $logPath
        $code = $LASTEXITCODE
    }
    finally {
        Pop-Location
    }
    $detected = $code -ne 0 -and (Select-String -LiteralPath $logPath -SimpleMatch $mutation.expected -Quiet)
    $status = if ($detected) { 'detected' } elseif ($code -eq 0) { 'survived' } else { 'unresolved' }
    Write-Host "$($mutation.id) $status (TLC exit $code)"
    [ordered]@{
        id = $mutation.id
        requirement = $mutation.requirement
        fault = $mutation.fault
        outcome = $status
        exitCode = $code
        expectedDiagnostic = $mutation.expected
        modelSha256 = (Get-FileHash -LiteralPath $mutatedPath).Hash.ToLowerInvariant()
        logSha256 = (Get-FileHash -LiteralPath $logPath).Hash.ToLowerInvariant()
        log = "$($mutation.id)/tlc.log"
    }
}

$policy = Join-Path $PSScriptRoot '../../../../coverage-policy.yaml'
$summary = [ordered]@{
    command = 'java -XX:+UseParallelGC -Xmx512m -jar <pinned-tlc-jar> -workers 1 -metadir metadata -config Auth01.cfg Auth01.tla'
    tool = 'TLA+ tools v1.7.4, TLC2 2.19 (5a47802)'
    jarSha256 = $expectedJarHash.ToLowerInvariant()
    modelSha256 = $moduleHash
    configSha256 = $configHash
    policy = 'coverage-policy.yaml'
    policySha256 = (Get-FileHash -LiteralPath $policy).Hash.ToLowerInvariant()
    mutations = @($evidence)
}
$summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $results 'mutations.json')
if ($evidence.outcome -ccontains 'survived' -or $evidence.outcome -ccontains 'unresolved') {
    throw 'One or more AUTH-01 model mutations were not detected by the expected TLC check.'
}
