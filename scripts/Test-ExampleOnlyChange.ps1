#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Base,
    [Parameter(Mandatory)][string]$Head
)

$ErrorActionPreference = 'Stop'
if ($Base -cnotmatch '\A[0-9a-f]{40}\z' -or $Head -cnotmatch '\A[0-9a-f]{40}\z') { return $false }
& git merge-base --is-ancestor $Base $Head
if ($LASTEXITCODE -ne 0) { return $false }

# Require a modification of the example file itself. Renames, deletes, type changes and all
# other paths qualify the full pipeline. Git quotes unusual paths, which fail this comparison.
$changes = @(& git diff --name-status --no-renames $Base $Head --)
if ($LASTEXITCODE -ne 0) { return $false }
return $changes.Count -eq 1 -and $changes[0] -ceq "M`tProducts.Api/Products.Api.http"
