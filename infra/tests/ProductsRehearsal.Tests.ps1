BeforeAll {
    $scriptPath = Join-Path $PSScriptRoot '../Invoke-ProductsRehearsal.ps1'
    function az { throw 'This test must never call Azure.' }
}

Describe 'Migration rehearsal disposal safeguards' {
    BeforeEach {
        $parameters = @{
            APP_NAME = 'app-products-dev-fixtures'
            AZURE_GROUP = 'rg-preview-fixtures'
            AZURE_SUBSCRIPTION = 'aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee'
            RECOVERY_ACCOUNT = 'rehearsalfixtures'
            RECOVERY_CONTAINER = 'recovery'
            PR = '42'
            HEAD = 'a' * 40
            BASE = 'b' * 40
            GITHUB_RUN_ID = '1234567'
            GITHUB_RUN_ATTEMPT = '1'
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

    It 'Refuses to restore or delete resources belonging to another workflow revision' {
        $state.base = 'e' * 40
        $state | ConvertTo-Json | Set-Content -LiteralPath $stateFile
        { & $scriptPath -Phase Dispose -Directory $scratch } | Should -Throw '*does not belong*'
        Should -Invoke az -Times 0 -Exactly
    }
}
