#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$Base,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$Head
)

$ErrorActionPreference = 'Stop'
& git merge-base --is-ancestor $Base $Head
if ($LASTEXITCODE -ne 0) { throw 'The release comparison requires a known ancestor of the candidate.' }

$inputs = @(
    'Products.Api/',
    'azure-stack-tool/scripts/',
    ':(glob)infra/**/*.bicep',
    ':(glob)infra/**/*.bicepparam',
    ':(glob)infra/**/*.json',
    'infra/bootstrap.sh',
    'global.json',
    'Directory.Build.props',
    'Directory.Build.targets',
    'Directory.Build.rsp',
    'Directory.Packages.props',
    ':(icase)NuGet.Config',
    'bicepconfig.json',
    ':(exclude,icase,glob)**/*.md',
    ':(exclude,icase,glob)Products.Api/**/*.http',
    ':(exclude)infra/tests/',
    ':(exclude)infra/verification/',
    ':(exclude)infra/rehearsal/',
    ':(exclude,glob)infra/**/*.preview.bicepparam',
    ':(exclude,glob)infra/github-oidc/preview-access*',
    ':(exclude,glob)infra/github-oidc/rehearsal-*',
    ':(exclude,glob)infra/**/*.snapshot.json',
    ':(exclude,glob)infra/**/bicep-docs-*.json'
)

$changed = @(& git diff --name-only --no-ext-diff --no-renames $Base $Head -- @inputs)
if ($LASTEXITCODE -ne 0) { throw 'Could not compare the candidate release inputs.' }
return $changed.Count -gt 0
