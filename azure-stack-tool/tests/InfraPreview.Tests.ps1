BeforeAll {
    $runner = Join-Path $PSScriptRoot '../../infra/Invoke-InfraPreviews.ps1'
}

Describe 'Infrastructure preview runner' {
    It 'prints both outputs and exits nonzero when snapshot validation fails' {
        $infra = New-Item (Join-Path $TestDrive 'infra') -ItemType Directory
        $scripts = New-Item (Join-Path $TestDrive 'azure-stack-tool/scripts') -ItemType Directory -Force
        Copy-Item $runner $infra.FullName
        $bicep = New-Item (Join-Path $TestDrive 'bicep.ps1') -ItemType File -Value "Write-Output ('Snapshot args ' + (`$args -join ' ')); exit 1"
        Set-Content (Join-Path $scripts.FullName 'Invoke-StackWorkflow.ps1') "Write-Output ('Stack args ' + (`$args -join ' ')); exit 0"
        $parameters = New-Item (Join-Path $TestDrive 'test.bicepparam') -ItemType File
        $output = & pwsh -NoProfile -File (Join-Path $infra.FullName 'Invoke-InfraPreviews.ps1') -BicepCommand $bicep.FullName -SnapshotParameterFile $parameters.FullName -DeploymentParameterFile $parameters.FullName -Subscription 11111111-1111-1111-1111-111111111111 -ResourceGroup actual-rg -StackName products 6>&1
        $LASTEXITCODE | Should -Be 1
        ($output -join "`n") | Should -Match 'Snapshot args snapshot .*--mode validate'
        ($output -join "`n") | Should -Match 'Stack args .*actual-rg'
        ($output -join "`n") | Should -Match 'Stack args .*-WhatIfOnly: True'
        ($output -join "`n") | Should -Match 'Snapshot exit code 1'
        ($output -join "`n") | Should -Match 'Stack what-if exit code 0'
    }
}
