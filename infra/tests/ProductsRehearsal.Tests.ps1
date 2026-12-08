BeforeAll {
    $scriptPath = Join-Path $PSScriptRoot '../Invoke-ProductsRehearsal.ps1'
    function az { throw 'This test must never call Azure.' }
}

Describe 'Expired rehearsal cleanup helper' {
    BeforeAll {
        $source = [Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$null, [ref]$null)
        $definition = $source.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
            $node.Name -eq 'Start-CleanupHelper' }, $false)
        . ([scriptblock]::Create($definition.Extent.Text))
        function Invoke-Azure { param([Parameter(ValueFromRemainingArguments)][string[]]$Arguments) }
        function Wait-Helper([string]$Name, [string]$Marker, [switch]$ForCleanup) {}
    }

    BeforeEach {
        $runName = 'pr-42-1234567-1'
        $access = "aci-$runName-access"
        $expected = @('', '', "/subscriptions/example/resourceGroups/rg/providers/Microsoft.ContainerInstance/containerGroups/$access")
        $groupArgs = @('--resource-group', 'rg')
        Mock Wait-Helper {}
        Mock Invoke-Azure {
            if ($Arguments[1] -eq 'show') {
                @{ id = $expected[2]; tags = @{ Rehearsal = $runName }; containers = @(
                    @{ instanceView = @{ currentState = @{ state = 'Terminated' } } }
                ) } | ConvertTo-Json -Depth 6
            }
        }
    }

    It 'Starts the terminated run-owned helper before waiting for cleanup availability' {
        Start-CleanupHelper
        Should -Invoke Invoke-Azure -Times 1 -Exactly -ParameterFilter { $Arguments[1] -eq 'start' -and $Arguments -contains $access }
        Should -Invoke Wait-Helper -Times 1 -Exactly -ParameterFilter { $Name -eq $access -and $ForCleanup }
    }

    It 'Refuses to start an access helper owned by a different rehearsal' {
        Mock Invoke-Azure { '{"id":"another helper","tags":{"Rehearsal":"another run"}}' }
        { Start-CleanupHelper } | Should -Throw '*outside this rehearsal*'
        Should -Invoke Invoke-Azure -Times 0 -Exactly -ParameterFilter { $Arguments[1] -eq 'start' }
        Should -Invoke Wait-Helper -Times 0 -Exactly
    }
}

Describe 'Migration rehearsal disposal safeguards' {
    BeforeEach {
        $parameters = @{
            APP_NAME = 'app-products-dev-fixtures'
            AZURE_GROUP = 'rg-preview-fixtures'
            REHEARSAL_GROUP = 'rg-products-rehearsal-fixtures'
            AZURE_SUBSCRIPTION = 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee'
            RECOVERY_ACCOUNT = 'rehearsalfixtures'
            RECOVERY_CONTAINER = 'recovery'
            PR = '42'
            HEAD = 'a' * 40
            BASE = 'b' * 40
            GITHUB_RUN_ID = '1234567'
            GITHUB_RUN_ATTEMPT = '1'
            GITHUB_ACTIONS = 'true'
        }
        $old = @{}
        foreach ($name in $parameters.Keys) {
            $old[$name] = [Environment]::GetEnvironmentVariable($name)
            [Environment]::SetEnvironmentVariable($name, $parameters[$name])
        }
        Mock az { throw 'This test must never call Azure.' }
        $scratch = Join-Path $TestDrive 'rehearsal'
        New-Item -ItemType Directory -Force -Path $scratch | Out-Null
        $state = @{
            stack = 'products-rehearsal-pr-42-1234567-1'; head = $env:HEAD; base = $env:BASE
            baselineCommit = 'c' * 40; backupDigest = 'D' * 64; slotTouched = $true
        }
        $stateFile = Join-Path $scratch 'rehearsal-state.json'
        'invalid replacement' | Set-Content -LiteralPath (Join-Path $scratch 'recovery.zip')
    }

    AfterEach {
        foreach ($name in $old.Keys) { [Environment]::SetEnvironmentVariable($name, $old[$name]) }
    }

    It 'Retains the database when the recovery ZIP digest differs' {
        $state | ConvertTo-Json | Set-Content -LiteralPath $stateFile
        { & $scriptPath -Phase Dispose -Directory $scratch } | Should -Throw '*Recovery ZIP changed*'
        Should -Invoke az -Times 0 -Exactly
    }

    It 'Requires GitHub Actions before invoking any Azure command' {
        $env:GITHUB_ACTIONS = 'false'
        { & $scriptPath -Phase Deploy -Directory $scratch } | Should -Throw '*trusted GitHub Actions workflow*'
        Should -Invoke az -Times 0 -Exactly
    }

    It 'Refuses to restore or delete resources belonging to another workflow revision' {
        $state.base = 'e' * 40
        $state | ConvertTo-Json | Set-Content -LiteralPath $stateFile
        { & $scriptPath -Phase Dispose -Directory $scratch } | Should -Throw '*does not belong*'
        Should -Invoke az -Times 0 -Exactly
    }
}
