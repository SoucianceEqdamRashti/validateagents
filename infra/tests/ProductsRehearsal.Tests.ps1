BeforeAll {
    $scriptPath = Join-Path $PSScriptRoot '../Invoke-ProductsRehearsal.ps1'
    function az { throw 'This test must never call Azure.' }
    function gh { throw 'This test must never call GitHub.' }
}

Describe 'Dedicated verification database safeguards' {
    BeforeEach {
        $parameters = @{
            APP_NAME = 'app-products-dev-fixtures'
            AZURE_GROUP = 'rg-preview-fixtures'
            REHEARSAL_GROUP = 'rg-products-rehearsal-fixtures'
            AZURE_SUBSCRIPTION = 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee'
            VERIFICATION_SERVER = 'psql-products-verification-fixtures'
            PR = '42'
            HEAD = 'a' * 40
            BASE = 'b' * 40
            GITHUB_RUN_ID = '1234567'
            GITHUB_RUN_ATTEMPT = '1'
            GITHUB_ACTIONS = 'true'
            GITHUB_REPOSITORY = 'fixtures/products'
            PREVIEW_SCOPE = 'migration'
            PREVIEW_REBASELINE = ''
            PREVIEW_ACCEPTANCE_SUCCEEDED = ''
            GITHUB_OUTPUT = (Join-Path $TestDrive 'preview-output')
            PREVIEW_CASES = ''
            PACKAGE_DIGEST = ''
            BASELINE_DIGEST = ''
            CANDIDATE_DIGEST = ''
        }
        $old = @{}
        foreach ($name in $parameters.Keys) {
            $old[$name] = [Environment]::GetEnvironmentVariable($name)
            [Environment]::SetEnvironmentVariable($name, $parameters[$name])
        }
        Mock az { $global:LASTEXITCODE = 0; throw 'Unexpected Azure operation.' }
        Mock gh {
            $global:LASTEXITCODE = 0
            @{
                state = 'open'; draft = $true
                base = @{ ref = 'main'; sha = $env:BASE }
                head = @{ repo = @{ full_name = $env:GITHUB_REPOSITORY }; sha = $env:HEAD }
            } | ConvertTo-Json -Depth 4
        }
        Mock gh { $global:LASTEXITCODE = 0; $env:BASE } -ParameterFilter { $args -contains '.object.sha' }
        $scratch = Join-Path $TestDrive ([guid]::NewGuid().ToString())
        New-Item -ItemType Directory -Path $scratch | Out-Null
        $state = @{
            stack = 'products-verification-pr-42-1234567-1'; head = $env:HEAD; base = $env:BASE
        }
        $stateFile = Join-Path $scratch 'rehearsal-state.json'
    }

    AfterEach {
        foreach ($name in $old.Keys) { [Environment]::SetEnvironmentVariable($name, $old[$name]) }
    }

    It 'Requires GitHub Actions before invoking any external command' {
        $env:GITHUB_ACTIONS = 'false'
        { & $scriptPath -Phase Deploy -Directory $scratch } | Should -Throw '*trusted GitHub Actions workflow*'
        Should -Invoke az -Times 0 -Exactly
        Should -Invoke gh -Times 0 -Exactly
    }

    It 'Refuses to target the application PostgreSQL server' {
        $env:VERIFICATION_SERVER = 'psql-products-dev-fixtures'
        { & $scriptPath -Phase Deploy -Directory $scratch } | Should -Throw '*dedicated PostgreSQL server*'
        Should -Invoke az -Times 0 -Exactly
    }

    It 'Refuses to reset the database if the slot still has its legacy binding' {
        Mock az {
            $global:LASTEXITCODE = 0
            '[{"name":"ConnectionStrings__Products","slotSetting":true,"value":"Host=psql-products-dev-fixtures.postgres.database.azure.com;Database=products_preview;Username=app-products-dev-fixtures-preview;SSL Mode=VerifyFull"}]'
        } -ParameterFilter { $args[0] -eq 'webapp' -and $args[1] -eq 'config' -and $args[3] -eq 'list' }
        { & $scriptPath -Phase Deploy -Directory $scratch } | Should -Throw '*not bound to the dedicated verification database*'
        Should -Invoke az -Times 1 -Exactly
    }

    Context 'One-time preview cutover' {
        BeforeEach {
            $slotPrincipal = '12345678-9abc-4def-8123-456789abcdef'
            $cutoverPrincipal = $slotPrincipal
            $identityType = 'SystemAssigned'
            Mock az {
                $global:LASTEXITCODE = 0
                '[{"name":"ConnectionStrings__Products","slotSetting":true,"value":"Host=psql-products-verification-fixtures.postgres.database.azure.com;Database=products_verification;Username=app-products-dev-fixtures-preview;SSL Mode=VerifyFull"}]'
            } -ParameterFilter { $args[0] -eq 'webapp' -and $args[3] -eq 'list' }
            Mock az {
                $global:LASTEXITCODE = 0
                @{
                    id = "/subscriptions/$env:AZURE_SUBSCRIPTION/resourceGroups/$env:AZURE_GROUP/providers/Microsoft.Web/sites/$env:APP_NAME/slots/preview"
                    properties = @{ defaultHostName = "$env:APP_NAME-preview.azurewebsites.net" }
                    identity = @{ principalId = $slotPrincipal; type = $identityType }
                    tags = @{ ProductsPreviewCutoverPrincipalId = $cutoverPrincipal }
                } | ConvertTo-Json
            } -ParameterFilter { $args[0] -eq 'rest' }
        }

        It 'Stops before reset when the cutover record is missing' {
            $cutoverPrincipal = $null
            { & $scriptPath -Phase Deploy -Directory $scratch } | Should -Throw '*record the preview slot identity*'
            Should -Invoke az -Times 0 -Exactly -ParameterFilter { $args[0] -eq 'stack' -or $args[1] -eq 'stop' }
        }

        It 'Stops before reset after the preview slot identity changes' {
            $cutoverPrincipal = '87654321-9abc-4def-8123-456789abcdef'
            { & $scriptPath -Phase Deploy -Directory $scratch } | Should -Throw '*does not match the recorded cutover*'
            Should -Invoke az -Times 0 -Exactly -ParameterFilter { $args[0] -eq 'stack' -or $args[1] -eq 'stop' }
        }

        It 'Stops before reset if the preview slot gains another identity' {
            $identityType = 'SystemAssigned, UserAssigned'
            { & $scriptPath -Phase Deploy -Directory $scratch } | Should -Throw '*only its system-assigned identity*'
            Should -Invoke az -Times 0 -Exactly -ParameterFilter { $args[0] -eq 'stack' -or $args[1] -eq 'stop' }
        }

        It 'Continues to the verification stack checks without reading the legacy helper' {
            Mock az { $global:LASTEXITCODE = 0; '[{"name":"products-verification-pr-42-1234567-2"}]' } -ParameterFilter {
                $args[0] -eq 'stack' -and $args[2] -eq 'list'
            }
            Mock az { $global:LASTEXITCODE = 0; '[]' } -ParameterFilter {
                $args[0] -eq 'container' -and $args[1] -eq 'list'
            }
            { & $scriptPath -Phase Deploy -Directory $scratch } | Should -Throw '*previous verification helper or stack*'
            Should -Invoke az -Times 0 -Exactly -ParameterFilter { $args -contains 'aci-products-preview-bootstrap-dev' }
        }

        It 'Checks the ordinary preview package digest before publishing and uses no Azure helper' -ForEach @(
            @{ corrupt = $false }
            @{ corrupt = $true }
        ) {
            $env:PREVIEW_SCOPE = 'feature'
            $script:probeDigest = $null
            Mock az { $global:LASTEXITCODE = 0; '[]' } -ParameterFilter {
                ($args[0] -eq 'stack' -and $args[2] -eq 'list') -or
                ($args[0] -eq 'container' -and $args[1] -eq 'list')
            }
            Mock az {
                $global:LASTEXITCODE = 0
                @(
                    @{ name = 'ConnectionStrings__Products'; slotSetting = $true; value = 'Host=psql-products-verification-fixtures.postgres.database.azure.com;Database=products_verification;Username=app-products-dev-fixtures-preview;SSL Mode=VerifyFull' }
                    @{ name = 'Authentication__ApiKey__KeyHashes__0'; slotSetting = $true; value = $script:probeDigest }
                ) | ConvertTo-Json
            } -ParameterFilter { $args[0] -eq 'webapp' -and $args[3] -eq 'list' }
            Mock az {
                $global:LASTEXITCODE = 0
                $script:probeDigest = ($args | Where-Object { $_ -like 'Authentication__ApiKey__KeyHashes__0=*' }) -replace '^.*=', ''
            } -ParameterFilter { $args[0] -eq 'webapp' -and $args[3] -eq 'set' }
            Mock az { $global:LASTEXITCODE = 0 } -ParameterFilter {
                $args[0] -eq 'webapp' -and $args[1] -in 'start', 'deployment'
            }
            Mock az {
                $global:LASTEXITCODE = 0
                @{
                    id = "/subscriptions/$env:AZURE_SUBSCRIPTION/resourceGroups/$env:REHEARSAL_GROUP/providers/Microsoft.DBforPostgreSQL/flexibleServers/$env:VERIFICATION_SERVER"
                    fullyQualifiedDomainName = "$env:VERIFICATION_SERVER.postgres.database.azure.com"
                    network = @{ publicNetworkAccess = 'Disabled' }
                } | ConvertTo-Json -Depth 4
            } -ParameterFilter { $args[0] -eq 'postgres' }
            Mock Invoke-WebRequest { @{ StatusCode = 200; Content = 'Healthy' } }
            Mock Invoke-RestMethod { @{ commitSha = $env:HEAD } }
            Set-Content -LiteralPath (Join-Path $scratch 'products.zip') -Value 'test fixture'
            $env:PACKAGE_DIGEST = (Get-FileHash (Join-Path $scratch 'products.zip')).Hash.ToLowerInvariant()
            if ($corrupt) {
                Add-Content -LiteralPath (Join-Path $scratch 'products.zip') -Value 'unexpected change'
                { & $scriptPath -Phase Deploy -Directory $scratch } | Should -Throw '*digest mismatch*'
                Should -Invoke az -Times 0 -Exactly -ParameterFilter {
                    $args[0] -eq 'webapp' -and ($args[1] -in 'deployment', 'start' -or $args[3] -eq 'set')
                }
                return
            }
            & $scriptPath -Phase Deploy -Directory $scratch
            (Get-Content -LiteralPath $env:GITHUB_OUTPUT -Raw).Trim() | Should -Be 'endpoint=https://app-products-dev-fixtures-preview.azurewebsites.net'
            $env:PREVIEW_ACCEPTANCE_SUCCEEDED = 'true'
            & $scriptPath -Phase Cleanup -Directory $scratch
            Should -Invoke az -Times 1 -Exactly -ParameterFilter { $args[0] -eq 'webapp' -and $args[1] -eq 'deployment' }
            Should -Invoke az -Times 0 -Exactly -ParameterFilter {
                ($args[0] -in 'stack', 'container' -and $args -notcontains 'list') -or $args[1] -eq 'stop'
            }
            Test-Path -LiteralPath (Join-Path $scratch 'probe.key') | Should -BeFalse
        }

        It 'Transports <count> successful deletions without exposing JSON array delimiters to ARM' -ForEach @(
            @{ count = 0; statuses = @(412, 404); expected = @() }
            @{ count = 1; statuses = @(412, 204); expected = @('2:2') }
            @{ count = 2; statuses = @(204, 204); expected = @('1:1', '2:2') }
            @{ count = 0; statuses = @(412, 404); expected = @(); mismatchedRebaseline = $true }
        ) {
            Mock az { $global:LASTEXITCODE = 0; '[]' } -ParameterFilter {
                ($args[0] -eq 'stack' -and $args[2] -eq 'list') -or
                ($args[0] -eq 'container' -and $args[1] -eq 'list')
            }
            Mock az {
                $global:LASTEXITCODE = 0
                @{
                    id = "/subscriptions/$env:AZURE_SUBSCRIPTION/resourceGroups/$env:REHEARSAL_GROUP/providers/Microsoft.DBforPostgreSQL/flexibleServers/$env:VERIFICATION_SERVER"
                    fullyQualifiedDomainName = "$env:VERIFICATION_SERVER.postgres.database.azure.com"
                    network = @{ publicNetworkAccess = 'Disabled' }
                    location = 'swedencentral'
                } | ConvertTo-Json
            } -ParameterFilter { $args[0] -eq 'postgres' }
            Mock Import-Module { throw 'Stopped before stack preview.' } -ParameterFilter { $Name -like '*AzureStackTool.psm1' }

            foreach ($file in 'products.zip', 'baseline.sql', 'candidate.sql') {
                Set-Content -LiteralPath (Join-Path $scratch $file) -Value 'test fixture'
            }
            if ($mismatchedRebaseline) {
                $env:PREVIEW_REBASELINE = 'true'
                Add-Content -LiteralPath (Join-Path $scratch 'candidate.sql') -Value 'different SQL'
            }
            $env:PACKAGE_DIGEST = (Get-FileHash (Join-Path $scratch 'products.zip')).Hash.ToLowerInvariant()
            $env:BASELINE_DIGEST = (Get-FileHash (Join-Path $scratch 'baseline.sql')).Hash.ToLowerInvariant()
            $env:CANDIDATE_DIGEST = (Get-FileHash (Join-Path $scratch 'candidate.sql')).Hash.ToLowerInvariant()
            $env:PREVIEW_CASES = ConvertTo-Json -Depth 4 -InputObject @(
                @{ steps = @(@{ action = 'delete'; status = $statuses[0] }) }
                @{ steps = @(@{ action = 'update'; status = 200 }, @{ action = 'delete'; status = $statuses[1] }) }
            )

            if ($mismatchedRebaseline) {
                { & $scriptPath -Phase Deploy -Directory $scratch } | Should -Throw '*identical verified base and candidate SQL*'
                Should -Invoke az -Times 0 -Exactly -ParameterFilter { $args[1] -eq 'stop' }
                Should -Invoke Import-Module -Times 0 -Exactly -ParameterFilter { $Name -like '*AzureStackTool.psm1' }
                return
            }

            { & $scriptPath -Phase Deploy -Directory $scratch } | Should -Throw '*Stopped before stack preview*'
            $document = Get-Content -Raw -LiteralPath (Join-Path $scratch 'verification.parameters.json') | ConvertFrom-Json
            $payload = $document.parameters.expectedDeletesBase64.value
            $payload | Should -Match '^[A-Za-z0-9+/]+={0,2}$'
            $json = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($payload))
            $records = ConvertFrom-Json -InputObject $json -NoEnumerate
            ($records -is [array]) | Should -BeTrue
            $records.Count | Should -Be $count
            ($records | ForEach-Object { "$($_.id):$($_.version)" }) -join ',' | Should -Be ($expected -join ',')
        }
    }

    It 'Refuses to clean up resources belonging to another workflow revision' {
        $state.base = 'e' * 40
        $state | ConvertTo-Json | Set-Content -LiteralPath $stateFile
        { & $scriptPath -Phase Cleanup -Directory $scratch } | Should -Throw '*does not belong*'
        Should -Invoke az -Times 0 -Exactly
    }

    It 'Refuses to delete a stack that also manages the permanent database' {
        $state | ConvertTo-Json | Set-Content -LiteralPath $stateFile
        New-Item -ItemType File -Path (Join-Path $scratch 'storage-verified') | Out-Null
        Mock az {
            $global:LASTEXITCODE = 0
            $scope = "/subscriptions/$env:AZURE_SUBSCRIPTION/resourceGroups/$env:REHEARSAL_GROUP"
            @{
                id = "$scope/providers/Microsoft.Resources/deploymentStacks/$($state.stack)"
                resources = @(
                    @{ id = "$scope/providers/Microsoft.ContainerInstance/containerGroups/aci-pr-42-1234567-1-verification" }
                    @{ id = "$scope/providers/Microsoft.DBforPostgreSQL/flexibleServers/$env:VERIFICATION_SERVER/databases/products_verification" }
                )
            } | ConvertTo-Json -Depth 4
        } -ParameterFilter { $args[0] -eq 'stack' -and $args[2] -eq 'list' }
        { & $scriptPath -Phase Cleanup -Directory $scratch } | Should -Throw '*only its verification helper*'
        Should -Invoke az -Times 0 -Exactly -ParameterFilter { $args[2] -eq 'delete' }
    }
}
