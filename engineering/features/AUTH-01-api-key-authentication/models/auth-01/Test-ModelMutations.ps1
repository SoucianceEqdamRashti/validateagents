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
$mutations = @(
    @{
        id = 'AUTH-M01'; requirement = 'AUTH-01-ACCESS'; fault = 'admit on a denied decision'
        from = 'IF Allows(request)'; to = 'IF TRUE'
        expected = 'Invariant AdmissionMatchesContract is violated.'
    },
    @{
        id = 'AUTH-M02'; requirement = 'AUTH-01-ACCESS'; fault = 'deny an allowed decision'
        from = 'IF Allows(request)'; to = 'IF FALSE'
        expected = 'Invariant AdmissionMatchesContract is violated.'
    },
    @{
        id = 'AUTH-M03'; requirement = 'AUTH-01-ISOLATION'; fault = 'record binding on denial'
        from = 'Step([progress EXCEPT !.phase = "completed"], DenialReply)'
        to = 'Step([progress EXCEPT !.phase = "completed", !.binding = TRUE], DenialReply)'
        expected = 'Invariant DeniedRequestsAreIsolated is violated.'
    },
    @{
        id = 'AUTH-M04'; requirement = 'AUTH-01-ISOLATION'; fault = 'record a protected read on denial'
        from = 'Step([progress EXCEPT !.phase = "completed"], DenialReply)'
        to = 'Step([progress EXCEPT !.phase = "completed", !.reads = 1], DenialReply)'
        expected = 'Invariant DeniedRequestsAreIsolated is violated.'
    },
    @{
        id = 'AUTH-M05'; requirement = 'AUTH-01-ISOLATION'; fault = 'record a row change on denial'
        from = 'Step([progress EXCEPT !.phase = "completed"], DenialReply)'
        to = 'Step([progress EXCEPT !.phase = "completed", !.rows = 1], DenialReply)'
        expected = 'Invariant DeniedRequestsAreIsolated is violated.'
    },
    @{
        id = 'AUTH-M06'; requirement = 'AUTH-01-ISOLATION'; fault = 'record a sequence change on denial'
        from = 'Step([progress EXCEPT !.phase = "completed"], DenialReply)'
        to = 'Step([progress EXCEPT !.phase = "completed", !.sequence = 1], DenialReply)'
        expected = 'Invariant DeniedRequestsAreIsolated is violated.'
    },
    @{
        id = 'AUTH-M07'; requirement = 'AUTH-01-CHALLENGE'; fault = 'use the wrong denial status'
        from = 'DenialReply == Reply(401'; to = 'DenialReply == Reply(403'
        expected = 'Invariant ChallengeMatchesContract is violated.'
    },
    @{
        id = 'AUTH-M08'; requirement = 'AUTH-01-ISOLATION'; fault = 'enter the authorized handler without binding'
        from = '!.phase = "executed", !.handler = TRUE, !.reads = 1'
        to = '!.phase = "executed", !.handler = TRUE, !.binding = FALSE, !.reads = 1'
        expected = 'Invariant PipelineOrder is violated.'
    },
    @{
        id = 'AUTH-M09'; requirement = 'AUTH-01-CREATE'; fault = 'record two rows written by one create'
        from = '!.rows = 1, !.sequence = 1'; to = '!.rows = 2, !.sequence = 1'
        expected = 'Invariant ProtectedEffectsMatchContract is violated.'
    },
    @{
        id = 'AUTH-M10'; requirement = 'AUTH-01-LOOKUP'; fault = 'use a success status when no product is found'
        from = 'ELSE IF request.target = "present" THEN 200 ELSE 404'
        to = 'ELSE 200'
        expected = 'Invariant AuthorizedCompletionMatchesContract is violated.'
    },
    @{
        id = 'AUTH-M11'; requirement = 'AUTH-01-ISOLATION'; fault = 'allow the scheduler to stall indefinitely'
        from = ' /\ WF_vars(Advance)'; to = ''
        expected = 'Temporal properties were violated.'
    },
    @{
        id = 'AUTH-M12'; requirement = 'AUTH-01-ISOLATION'; fault = 'omit the explicit completed self-loop'
        from = 'Next == Advance \/ StayCompleted'; to = 'Next == Advance'
        expected = 'Deadlock reached.'
    },
    @{
        id = 'AUTH-M13'; requirement = 'AUTH-01-CHALLENGE'; fault = 'add a second challenge to a denial'
        from = 'DenialReply == Reply(401, <<"ApiKey">>'
        to = 'DenialReply == Reply(401, <<"ApiKey", "ApiKey">>'
        expected = 'Invariant ChallengeMatchesContract is violated.'
    }
)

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

$policy = Join-Path $PSScriptRoot '../../../../../coverage-policy.yaml'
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
