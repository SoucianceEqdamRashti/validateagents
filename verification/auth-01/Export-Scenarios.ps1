#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$StateDump,
    [Parameter(Mandatory)][string]$OutputPath
)

$ErrorActionPreference = 'Stop'

$expectedIds = & (Join-Path $PSScriptRoot 'Approved-Scenarios.ps1')
$decisions = [System.Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
$pattern = '^scenario = <<"(?<endpoint>[a-z-]+)", "(?<credential>[a-z-]+)", (?<status>[0-9]+), (?<reaches>TRUE|FALSE), (?<creates>TRUE|FALSE)>>$'

foreach ($line in Get-Content -LiteralPath $StateDump) {
    if ($line -ceq '' -or $line -cmatch '^State [0-9]+:$') { continue }
    if ($line -cnotmatch $pattern) { throw 'Unrecognized AUTH-01 TLC state dump format.' }

    $endpoint = $Matches.endpoint
    $credential = $Matches.credential
    $status = [int]$Matches.status
    $id = "AUTH-01/$endpoint/$credential"
    if ($id -cnotin $expectedIds) {
        throw "TLC reached an unapproved scenario: $id."
    }
    if ($status -eq 0) { continue }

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

$scenarios = foreach ($id in $expectedIds) {
    if (!$decisions.ContainsKey($id)) { throw "TLC did not export $id." }
    $decisions[$id]
}

$json = (ConvertTo-Json -InputObject @($scenarios) -Depth 3) -replace '\r\n', "`n"
[IO.File]::WriteAllText($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath), "$json`n")
