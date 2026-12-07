#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$StateDump,
    [Parameter(Mandatory)][string]$OutputPath
)

$ErrorActionPreference = 'Stop'

$expectedIds = & (Join-Path $PSScriptRoot 'Approved-Scenarios.ps1')
$decisions = [System.Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
$pattern = '^<<"(?<endpoint>[a-z-]+)", "(?<credential>[a-z-]+)", (?<status>[0-9]+), (?<reaches>TRUE|FALSE), (?<creates>TRUE|FALSE)>>$'
$stateCount = 0
$hasProjection = $false

foreach ($line in Get-Content -LiteralPath $StateDump) {
    if ($line -cmatch '^State [0-9]+:$') {
        if ($stateCount -gt 0 -and !$hasProjection) { throw 'TLC state has no scenario variable.' }
        $stateCount++
        $hasProjection = $false
        continue
    }
    if ($line -cnotmatch '^(?:/\\ )?scenario = (?<projection>.*)$') { continue }
    if ($stateCount -eq 0 -or $hasProjection) { throw 'Unexpected scenario variable in TLC state dump.' }
    $hasProjection = $true
    $projection = $Matches.projection
    if ($projection -ceq '<<>>') { continue }
    if ($projection -cnotmatch $pattern) { throw 'Unrecognized AUTH-01 TLC scenario projection.' }

    $endpoint = $Matches.endpoint
    $credential = $Matches.credential
    $status = [int]$Matches.status
    $id = "AUTH-01/$endpoint/$credential"
    if ($id -cnotin $expectedIds) {
        throw "TLC reached an unapproved scenario: $id."
    }
    if ($status -notin 200, 201, 401) { throw "Unexpected projected status for $id." }

    $outcome = [ordered]@{
        id = $id
        endpoint = $endpoint
        credential = $credential
        status = $status
        reachesHandler = $Matches.reaches -ceq 'TRUE'
        createsProduct = $Matches.creates -ceq 'TRUE'
    }
    # TLC can dump the same reachable state more than once.
    if ($decisions.ContainsKey($id)) {
        $previous = $decisions[$id]
        if ($previous.status -ne $outcome.status -or
            $previous.reachesHandler -ne $outcome.reachesHandler -or
            $previous.createsProduct -ne $outcome.createsProduct) {
            throw "TLC reached conflicting AUTH-01 outcomes for $id."
        }
    }
    else {
        $decisions.Add($id, $outcome)
    }
}

if ($stateCount -eq 0 -or !$hasProjection) { throw 'TLC dump has no complete state inventory.' }

$scenarios = foreach ($id in $expectedIds) {
    if (!$decisions.ContainsKey($id)) { throw "TLC did not export $id." }
    $decisions[$id]
}

$json = (ConvertTo-Json -InputObject @($scenarios) -Depth 3) -replace '\r\n', "`n"
[IO.File]::WriteAllText($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath), "$json`n")
