#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('\A[A-Za-z0-9-]+/[A-Za-z0-9._-]+\z')]
    [string] $Repository
)

$ErrorActionPreference = 'Stop'
$response = gh api "repos/$Repository/actions/oidc/customization/sub"
if ($LASTEXITCODE -ne 0) {
    throw "Could not read GitHub OIDC metadata for $Repository."
}
$settings = $response | ConvertFrom-Json
if ($settings.use_default -isnot [bool] -or !$settings.use_default) {
    throw "The Azure templates require the default OIDC subject for $Repository."
}
if ($settings.use_immutable_subject -isnot [bool]) {
    throw "GitHub did not report a Boolean OIDC subject format for $Repository."
}

$prefix = $settings.sub_claim_prefix
if ($prefix -isnot [string]) {
    throw "The GitHub OIDC subject prefix does not match $Repository and its configured subject format."
}
if ($settings.use_immutable_subject) {
    $owner, $name = $Repository.Split('/') | ForEach-Object { [regex]::Escape($_) }
    $matchesRepository = $prefix -match ('\Arepo:{0}@[1-9][0-9]*/{1}@[1-9][0-9]*\z' -f $owner, $name)
} else {
    $matchesRepository = $prefix -ieq "repo:$Repository"
}
if (!$matchesRepository) {
    throw "The GitHub OIDC subject prefix does not match $Repository and its configured subject format."
}

$prefix
