#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppUrl,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$Candidate
)

$ErrorActionPreference = 'Stop'
$classifier = Join-Path $PSScriptRoot 'Test-LiveReleaseInputChange.ps1'
$parent = & git rev-parse "$Candidate^1"
if ($LASTEXITCODE) { throw 'Could not determine the main parent of the release candidate.' }
if (& $classifier -Base $parent -Head $Candidate) { return }

# The release job supplies the host resolved and verified from its protected Azure environment.
if ($AppUrl -cnotmatch '\Ahttps://[a-z0-9.-]+\.azurewebsites\.net/?\z') {
    throw 'The managed live endpoint could not be verified for the release comparison.'
}
$endpoint = $AppUrl.TrimEnd('/')
try {
    $live = Invoke-RestMethod -Uri "$endpoint/version" -MaximumRedirection 0 -TimeoutSec 10
} catch {
    throw 'Could not read the deployed revision. Azure publication requires evidence of a release-input change.'
}
if ($live.commitSha -isnot [string] -or $live.commitSha -cnotmatch '\A[0-9a-f]{40}\z') {
    throw 'The deployed revision is unavailable. Azure publication requires evidence of a release-input change.'
}

# A newer merge can supersede an earlier release. Include any code or infrastructure
# changes since the deployed revision even when the most recent merge is docs-only.
if (!(& $classifier -Base $live.commitSha -Head $Candidate)) {
    return $live.commitSha
}
