#Requires -Version 7.0

function Get-ProductsSandboxRegions {
    param([ValidateSet('swedencentral', 'northeurope', 'westeurope')][string]$StartRegion = 'swedencentral')

    $regions = 'swedencentral', 'northeurope', 'westeurope'
    $regions[([array]::IndexOf($regions, $StartRegion.ToLowerInvariant()))..2]
}

function Test-ProductsSandboxCapacityFailure {
    param([Parameter(Mandatory)][string]$Deployment, [Parameter(Mandatory)]$ErrorRecord)

    $code = [string]$ErrorRecord.code
    $message = [string]$ErrorRecord.message
    if ($code -in 'AuthorizationFailed', 'LinkedAuthorizationFailed', 'RequestDisallowedByPolicy', 'InvalidTemplate',
        'SubscriptionIsOverQuotaForSku', 'QuotaExceeded') {
        return $false
    }
    $details = @($ErrorRecord.details | Where-Object { $null -ne $_ })
    if ($details.Count) {
        return @($details | Where-Object { !(Test-ProductsSandboxCapacityFailure $Deployment $_) }).Count -eq 0
    }
    if ($Deployment -eq 'products-plan' -and $code -in '', 'Conflict', 'CapacityNotAvailable') {
        return $message -match 'No available instances to satisfy this request|Not enough available reserved instance servers to satisfy this request'
    }
    if ($Deployment -eq 'products-postgres') {
        if ($code -in 'CapacityNotAvailable', 'RegionCapacityExceeded') {
            return $true
        }
        if ($code -in '', 'Conflict', 'BadRequest', 'ResourceNotAvailable', 'ProvisioningDisabled', 'SkuNotAvailable', 'LocationIsOfferRestricted') {
            return $message -match 'due to capacity constraints|capacity is not available in this region|temporarily unavailable.{0,80}capacity'
        }
    }
    return $false
}
