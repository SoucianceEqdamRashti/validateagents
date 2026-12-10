#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $RegistrationPath,
    [ValidateRange(1, 1800)] [int] $ListenSeconds = 120,
    [ValidateRange(1, 1440)] [int] $WatchMinutes = 120,
    [switch] $Once,
    [switch] $Inspect,
    [string] $ResolvePending
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'GitHubFeedback.psm1') -Force
Invoke-CodexFeedback @PSBoundParameters
