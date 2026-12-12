#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppUrl,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$Candidate
)

$ErrorActionPreference = 'Stop'
$classifier = Join-Path $PSScriptRoot '../scripts/Test-ExampleOnlyChange.ps1'
$parent = & git rev-parse "$Candidate^1"
if ($LASTEXITCODE -or !(& $classifier -Base $parent -Head $Candidate)) { return }
if ($AppUrl -cnotmatch '\Ahttps://[a-z0-9-]+\.azurewebsites\.net/?\z') { return }

try {
    # The release job supplies the host resolved and verified from its protected Azure environment.
    $endpoint = $AppUrl.TrimEnd('/')
    $health = Invoke-WebRequest -Uri "$endpoint/health" -MaximumRedirection 0 -TimeoutSec 10
    $live = Invoke-RestMethod -Uri "$endpoint/version" -MaximumRedirection 0 -TimeoutSec 10
    if ($health.StatusCode -eq 200 -and $health.Content -ceq 'Healthy' -and
        $live.commitSha -is [string] -and $live.commitSha -cne $Candidate -and
        (& $classifier -Base $live.commitSha -Head $Candidate)) {
        return $live.commitSha
    }
} catch {
    Write-Warning 'The deployed revision could not be confirmed. The normal release path will run.'
}
