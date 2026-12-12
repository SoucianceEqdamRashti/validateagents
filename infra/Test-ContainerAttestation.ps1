#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$Commit,
    [Parameter(Mandatory)][ValidatePattern('\A[1-9][0-9]*\z')][string]$CiRunId,
    [Parameter(Mandatory)][ValidateRange(1, 2147483647)][int]$TriggerAttempt,
    [Parameter(Mandatory)][ValidatePattern('\A[1-9][0-9]*\z')][string]$PackageArtifactId,
    [Parameter(Mandatory)][ValidateRange(1, 2147483647)][int]$PackageAttempt,
    [Parameter(Mandatory)][ValidateRange(1, 2147483647)][int]$ContainerAttempt
)
$ErrorActionPreference = 'Stop'
if ($PackageAttempt -gt $ContainerAttempt -or $ContainerAttempt -gt $TriggerAttempt) {
    throw 'Package production must occur before or during Docker verification, within the triggering CI attempt.'
}
if ((Get-Item -LiteralPath $Path).Length -gt 8192) { throw 'Docker evidence exceeds the expected size.' }
$evidence = ConvertFrom-Json -InputObject (Get-Content -LiteralPath $Path -Raw) -AsHashtable -NoEnumerate
$expected = @{
    commit = $Commit
    ciRunId = $CiRunId
    ciArtifactId = $PackageArtifactId
    ciRunAttempt = [string]$PackageAttempt
    containerRunAttempt = [string]$ContainerAttempt
    dockerVerification = 'success'
}
if ($evidence -isnot [System.Collections.IDictionary]) { throw 'Docker evidence must be a JSON object.' }
foreach ($field in $expected.Keys) {
    if ($evidence[$field] -isnot [string] -or $evidence[$field] -cne $expected[$field]) {
        throw "Docker evidence does not match the admitted package. Invalid field $field."
    }
}
if ($evidence.packageSha256 -isnot [string] -or $evidence.packageSha256 -cnotmatch '\A[0-9a-f]{64}\z') {
    throw 'Docker evidence must contain the verified ZIP digest.'
}
$evidence.packageSha256
