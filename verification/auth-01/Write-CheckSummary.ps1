#Requires -Version 7.0
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$TestedSha,
    [Parameter(Mandatory)][string]$TrxPath,
    [Parameter(Mandatory)][string]$SummaryPath,
    [ValidateSet('Passed', 'Failed', 'Did not run')][string]$TlcResult = 'Did not run',
    [ValidateSet('Passed', 'Failed', 'Did not run')][string]$FixtureResult = 'Did not run',
    [ValidateSet('success', 'failure', 'skipped', 'cancelled')][string]$TestStepResult = 'skipped'
)

$ErrorActionPreference = 'Stop'
$config = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../../engineering/features/AUTH-01-api-key-authentication/models/auth-01/Auth01.cfg')
$invariants = [regex]::Matches($config, '(?m)^    ([A-Za-z][A-Za-z0-9]+)\r?$').Groups |
    Where-Object Name -eq '1' | ForEach-Object Value
$temporal = [regex]::Match($config, '(?m)^PROPERTY ([A-Za-z][A-Za-z0-9]+)\r?$').Groups[1].Value
$expectedIds = & (Join-Path $PSScriptRoot 'Approved-Scenarios.ps1')
$resultsById = @{}
$reportIssue = $null
try {
    [xml]$trx = Get-Content -Raw -LiteralPath $TrxPath
    if ($trx.DocumentElement.LocalName -cne 'TestRun') { throw 'Invalid .NET test report.' }
    foreach ($result in $trx.SelectNodes('/*[local-name()="TestRun"]/*[local-name()="Results"]/*[local-name()="UnitTestResult"]')) {
        $scenario = [regex]::Match($result.testName, '^(AUTH-01/[a-z-]+/[a-z-]+)(?=\(|$)')
        if (!$scenario.Success) { continue }
        $id = $scenario.Groups[1].Value
        if ($id -cnotin $expectedIds) {
            $reportIssue = 'The .NET report contains an unapproved AUTH-01 scenario.'
            continue
        }
        $resultsById[$id] += @($result.outcome)
    }
}
catch {
    $reportIssue = 'The .NET TRX report is missing or unreadable.'
}

$success = $TlcResult -ceq 'Passed' -and $FixtureResult -ceq 'Passed' -and
    $TestStepResult -ceq 'success' -and !$reportIssue
$testResult = switch ($TestStepResult) {
    'success' { 'Passed' }
    'failure' { 'Failed' }
    default { 'Did not finish' }
}
$summary = @(
    '## AUTH-01 verification'
    ''
    "Tested checkout: **$TestedSha**"
    ''
    "| Check | Result |"
    "| --- | --- |"
    "| TLC model checking | $TlcResult |"
    "| Model-derived fixture comparison | $FixtureResult |"
    "| .NET PostgreSQL integration suite | $testResult |"
    ''
    "TLC invariants in the config: $($invariants -join ', ')."
    "TLC temporal property: $temporal."
    ''
    '| Scenario | Actual .NET result |'
    '| --- | --- |'
    foreach ($id in $expectedIds) {
        $outcomes = @(if ($resultsById.ContainsKey($id)) { $resultsById[$id] })
        $status = switch ($outcomes.Count) {
            0 { 'FAIL (no result)' }
            1 {
                switch -CaseSensitive ($outcomes[0]) {
                    'Passed' { 'PASS' }
                    'Failed' { 'FAIL' }
                    default { 'FAIL (skipped or incomplete)' }
                }
            }
            default { 'FAIL (multiple results)' }
        }
        if ($status -cne 'PASS') { $success = $false }
        "| $id | $status |"
    }
    if ($reportIssue) { '', $reportIssue }
)

Add-Content -LiteralPath $SummaryPath -Value $summary
if (!$success) { throw 'AUTH-01 verification failed. See the check summary and available evidence.' }
