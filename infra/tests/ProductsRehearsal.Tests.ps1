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

    It 'Requires proof that the legacy preview login was disabled before a draft runs' {
        Mock az {
            $global:LASTEXITCODE = 0
            '[{"name":"ConnectionStrings__Products","slotSetting":true,"value":"Host=psql-products-verification-fixtures.postgres.database.azure.com;Database=products_verification;Username=app-products-dev-fixtures-preview;SSL Mode=VerifyFull"}]'
        } -ParameterFilter { $args[0] -eq 'webapp' -and $args[3] -eq 'list' }
        Mock az { $global:LASTEXITCODE = 0; '{"state":"Terminated","exitCode":0}' } -ParameterFilter {
            $args[0] -eq 'container' -and $args[1] -eq 'show'
        }
        Mock az { $global:LASTEXITCODE = 0; 'PostgreSQL workload identity is ready.' } -ParameterFilter {
            $args[0] -eq 'container' -and $args[1] -eq 'logs'
        }
        { & $scriptPath -Phase Deploy -Directory $scratch } | Should -Throw '*application-server access cutover*'
        Should -Invoke az -Times 0 -Exactly -ParameterFilter { $args[0] -eq 'stack' -or $args[1] -eq 'stop' }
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
