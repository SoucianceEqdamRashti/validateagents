#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$Commit,
    [Parameter(Mandatory)][ValidateRange(1, [long]::MaxValue)][long]$CiRunId,
    [Parameter(Mandatory)][ValidateRange(1, [long]::MaxValue)][long]$RepositoryId,
    [Parameter(Mandatory)][ValidateRange(1, [int]::MaxValue)][int]$TriggerAttempt
)
$ErrorActionPreference = 'Stop'

function Select-LatestArtifact([string]$Prefix, [array]$Artifacts) {
    $pattern = '\A' + [regex]::Escape($Prefix) + '-([1-9][0-9]*)\z'
    $named = @(foreach ($artifact in $Artifacts) {
        if ($artifact.name -isnot [string] -or $artifact.name -cnotmatch $pattern) { continue }
        $attempt = 0
        if (![int]::TryParse($Matches[1], [ref]$attempt) -or $attempt -gt $TriggerAttempt) { continue }
        @{ Artifact = $artifact; Attempt = $attempt }
    })
    $latest = $named | Group-Object -Property Attempt | Sort-Object -Property { [int]$_.Name } -Descending | Select-Object -First 1
    if (!$latest -or $latest.Count -ne 1) {
        throw "Expected a unique $Prefix artifact from the latest eligible Main CI attempt."
    }
    $selection = $latest.Group[0]
    $artifact = $selection.Artifact
    if ($artifact.id -isnot [long] -or $artifact.id -le 0 -or $artifact.expired -isnot [bool] -or $artifact.expired -or
        $artifact.digest -isnot [string] -or $artifact.digest -cnotmatch '\Asha256:[0-9a-f]{64}\z') {
        throw "The latest $Prefix artifact has expired or has invalid integrity metadata."
    }
    @{ Id = $artifact.id; Attempt = $selection.Attempt }
}

$pages = ConvertFrom-Json -InputObject (Get-Content -LiteralPath $Path -Raw) -AsHashtable -NoEnumerate
if ($pages -isnot [array] -or !$pages.Count) { throw 'Expected artifact inventory pages from Main CI.' }
$artifacts = @(foreach ($page in $pages) {
    if ($page.artifacts -isnot [array]) { throw 'A Main CI artifact inventory page is malformed.' }
    foreach ($artifact in $page.artifacts) {
        $run = $artifact.workflow_run
        if ($run.id -is [long] -and $run.id -eq $CiRunId -and
            $run.repository_id -is [long] -and $run.repository_id -eq $RepositoryId -and
            $run.head_repository_id -is [long] -and $run.head_repository_id -eq $RepositoryId -and
            $run.head_branch -is [string] -and $run.head_branch -ceq 'main' -and
            $run.head_sha -is [string] -and $run.head_sha -ceq $Commit) {
            $artifact
        }
    }
})
@{
    Package = Select-LatestArtifact 'products-live-package' $artifacts
    Docker = Select-LatestArtifact 'products-container-attestation' $artifacts
}
