BeforeAll {
    . "$PSScriptRoot/../ProductsSandboxCapacity.ps1"
}

Describe 'Regional sandbox fallback' {
    It 'starts in Sweden Central and tries each remaining region once in order' {
        (Get-ProductsSandboxRegions) -join ',' | Should -Be 'swedencentral,northeurope,westeurope'
        (Get-ProductsSandboxRegions northeurope) -join ',' | Should -Be 'northeurope,westeurope'
        (Get-ProductsSandboxRegions westeurope) -join ',' | Should -Be 'westeurope'
    }

    It 'recognizes the observed App Service capacity conflict in a deployment wrapper' {
        $errorDetails = @{ code = 'DeploymentFailed'; details = @(
            @{ message = 'No available instances to satisfy this request. App Service is attempting to increase capacity.' }
        ) }
        Test-ProductsSandboxCapacityFailure products-plan $errorDetails | Should -BeTrue
    }

    It 'recognizes PostgreSQL provisioning capacity errors' -ForEach @(
        @{ Code = 'CapacityNotAvailable'; Message = 'Capacity is not available in this region/zone.' }
        @{ Code = 'LocationIsOfferRestricted'; Message = 'Provisioning is temporarily unavailable due to capacity constraints.' }
        @{ Code = 'SkuNotAvailable'; Message = 'Capacity is not available in this region for the requested SKU.' }
        @{ Code = 'BadRequest'; Message = 'This availability zone is temporarily unavailable due to capacity constraints.' }
    ) {
        Test-ProductsSandboxCapacityFailure products-postgres @{ code = $Code; message = $Message } | Should -BeTrue
    }

    It 'does not fall back for quotas, unrelated errors, unrelated resources or ambiguous failures' {
        Test-ProductsSandboxCapacityFailure products-plan @{ code = 'Conflict'; message = 'The resource already exists.' } | Should -BeFalse
        Test-ProductsSandboxCapacityFailure products-plan @{ code = 'SubscriptionIsOverQuotaForSku'; message = 'No available instances to satisfy this request.' } | Should -BeFalse
        Test-ProductsSandboxCapacityFailure products-postgres @{ code = 'QuotaExceeded'; message = 'Increase your vCore quota.' } | Should -BeFalse
        Test-ProductsSandboxCapacityFailure products-postgres @{ code = 'LocationIsOfferRestricted'; message = 'This subscription lacks regional access.' } | Should -BeFalse
        Test-ProductsSandboxCapacityFailure products-app @{ code = 'Conflict'; message = 'No available instances to satisfy this request.' } | Should -BeFalse
        Test-ProductsSandboxCapacityFailure products-plan @{ code = 'DeploymentFailed'; details = @(
            @{ code = 'Conflict'; message = 'No available instances to satisfy this request.' }
            @{ code = 'AuthorizationFailed'; message = 'Access denied.' }
        ) } | Should -BeFalse
        Test-ProductsSandboxCapacityFailure products-postgres @{ code = 'CapacityNotAvailable'; details = @(
            @{ code = 'AuthorizationFailed'; message = 'Access denied.' }
        ) } | Should -BeFalse
    }
}
