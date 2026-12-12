BeforeAll {
    $source = (Resolve-Path (Join-Path $PSScriptRoot '../../engineering/verification/StrykerShards.cs')).Path
    $master = (Resolve-Path (Join-Path $PSScriptRoot '../../engineering/PROD-07-bulk-product-update/stryker.json')).Path
    $files = [ordered]@{
        bulk = 'Products/BulkUpdate/BulkUpdateProductEndpoint.cs'
        approval = 'Products/Approval/ProductApprovalEndpoints.cs'
        persistence = 'Shared/Persistence/ProductsDbContext.cs'
        endpoints = 'Products/Add/AddProductEndpoint.cs'
        authentication = 'Shared/Authentication/ApiKeyAuthentication.cs'
    }
    function New-Mutant([int]$Line, [string]$Status) {
        @{ id = "$Line"; status = $Status; mutatorName = 'Boolean mutation'; replacement = 'false'
            location = @{ start = @{ line = $Line; column = 1 }; end = @{ line = $Line; column = 5 } } }
    }
    function Save-Report([string]$Shard, [System.Collections.IDictionary]$Sources, [string[]]$Names = @('Designated.Test', 'Other.Test'),
        [string]$ProjectRoot = '/runner/Products.Api') {
        $path = Join-Path $TestDrive "prod07-mutation-$Shard"
        New-Item -ItemType Directory -Path $path -Force | Out-Null
        $data = @{
            schemaVersion = '2'; projectRoot = $ProjectRoot; files = @{}
            testFiles = @{ 'Test.cs' = @{ tests = @(for ($n = 0; $n -lt $Names.Count; $n++) { @{ id = "$n"; name = $Names[$n] } }) } }
        }
        foreach ($file in $Sources.Keys) {
            $data.files["$ProjectRoot/$file"] = @{ mutants = @($Sources[$file]); source = 'true' }
        }
        ConvertTo-Json -InputObject $data -Depth 10 | Set-Content -LiteralPath (Join-Path $path 'mutation-report.json')
    }
    function Invoke-ShardTool([string[]]$Arguments) {
        $output = & dotnet run --file $source -- @Arguments 2>&1
        @{ Code = $LASTEXITCODE; Output = $output -join [Environment]::NewLine }
    }
    function Invoke-ShardMerge([string[]]$Options = @()) {
        Set-Content -LiteralPath $summary -Value '' -NoNewline
        Invoke-ShardTool (@('merge', $master, $TestDrive, $summary) + $Options)
    }
    function Save-Critical([string]$Status, [string[]]$Killers = @(), [string]$Reason = '', [string[]]$Covering = @('0')) {
        $variant = (New-Mutant 1 $Status) + @{ statusReason = $Reason; killedBy = $Killers; coveredBy = $Covering }
        $variants = @($variant) + @(2..21 | ForEach-Object { New-Mutant $_ 'Killed' })
        Save-Report bulk @{ $files.bulk = $variants }
    }
    $rule = @{ requirement = 'PROD-07-TEST'; file = $files.bulk; source = 'true'; operator = 'Boolean mutation'
        replacement = 'false'; test = 'Designated.Test' }
}

Describe 'Combined mutation qualification' {
    BeforeEach {
        $summary = Join-Path $TestDrive 'summary.md'
        $rules = Join-Path $TestDrive 'critical.json'
        $diagnostics = Join-Path $TestDrive 'diagnostics.json'
        foreach ($shard in $files.Keys) { Save-Report $shard @{ $files[$shard] = @() } }
        ConvertTo-Json -InputObject @($rule) | Set-Content -LiteralPath $rules
    }

    It 'partitions configuration while preserving the other Stryker settings' {
        $config = Get-Content -LiteralPath $master -Raw | ConvertFrom-Json -AsHashtable
        $original = $config['stryker-config']
        $patterns = @(foreach ($shard in $files.Keys) {
            $target = Join-Path $TestDrive "config-$shard.json"
            (Invoke-ShardTool @('config', $master, $shard, $target)).Code | Should -Be 0
            $generated = (Get-Content $target -Raw | ConvertFrom-Json -AsHashtable)['stryker-config']
            $generated.thresholds.break | Should -Be 0
            $generated['test-case-filter'] | Should -Be $original['test-case-filter']
            $generated['timeout-ratio'] | Should -Be $original['timeout-ratio']
            $generated['additional-timeout'] | Should -Be $original['additional-timeout']
            $generated.mutate
        })
        ($patterns | Sort-Object) -join ',' | Should -Be (($original.mutate | Sort-Object) -join ',')
        $original.mutate += '**/Unexpected/*.cs'
        $invalid = Join-Path $TestDrive 'invalid.json'
        $config | ConvertTo-Json -Depth 10 | Set-Content $invalid
        Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $master) 'stryker-shards.json') -Destination $TestDrive
        $result = Invoke-ShardTool @('plan', $invalid)
        $result.Code | Should -Be 1
        $result.Output | Should -Match 'partition'
    }

    It 'counts aggregate-only timeouts and reports the score with and without timeout credit' {
        Save-Report bulk @{ $files.bulk = @(1..18 | ForEach-Object { New-Mutant $_ 'Killed' }) + @(New-Mutant 19 'Timeout') }
        Save-Report approval @{ $files.approval = @(New-Mutant 1 'Survived') }
        (Invoke-ShardMerge).Code | Should -Be 0
        Get-Content $summary -Raw | Should -Match 'Combined score 95\.00% \(19/20\)'
        Get-Content $summary -Raw | Should -Match 'Score excluding timeout credit 90\.00%'
        Get-Content $summary -Raw | Should -Match 'Aggregate only · Timeout'
    }

    It 'rejects scores below threshold without rounding and counts uncovered mutations' {
        Save-Report bulk @{ $files.bulk = @(1..9499 | ForEach-Object { New-Mutant $_ 'Killed' }) }
        Save-Report approval @{ $files.approval = @(1..501 | ForEach-Object { New-Mutant $_ 'NoCoverage' }) }
        (Invoke-ShardMerge).Code | Should -Be 1
        Get-Content $summary -Raw | Should -Match 'Mutation gate failed'
    }

    It 'requires exact critical kill attribution and preserves timeout candidates' {
        Save-Critical Timeout
        (Invoke-ShardMerge @('--critical', $rules, '--diagnostics', $diagnostics)).Code | Should -Be 1
        Get-Content $summary -Raw | Should -Match 'Critical · Timeout'
        $timeout = (Get-Content $diagnostics -Raw | ConvertFrom-Json).mutations[0]
        $timeout.coveredBy | Should -Be 'Designated.Test'
        $timeout.killedBy.Count | Should -Be 0
        Save-Critical Killed @('1')
        (Invoke-ShardMerge @('--critical', $rules)).Code | Should -Be 1
        Get-Content $summary -Raw | Should -Match 'Killed without the designated test'
        Save-Critical Killed @('0')
        (Invoke-ShardMerge @('--critical', $rules)).Code | Should -Be 0
    }

    It 'rejects unsupported critical outcomes and requires coverage for an affected comparison skip' {
        foreach ($status in 'Survived', 'NoCoverage', 'CompileError', 'Ignored') {
            Save-Critical $status -Reason 'Removed by mutate filter'
            (Invoke-ShardMerge @('--critical', $rules)).Code | Should -Be 1
        }
        Save-Critical Ignored -Reason 'Removed by since filter' -Covering @('1')
        (Invoke-ShardMerge @('--critical', $rules)).Code | Should -Be 1
        Save-Critical Ignored -Reason 'Removed by since filter'
        (Invoke-ShardMerge @('--critical', $rules)).Code | Should -Be 0
        Get-Content $summary -Raw | Should -Match 'Outside this affected run with designated coverage'
        Save-Critical Killed @('0')
        ConvertTo-Json -InputObject @($rule + @{}) | Set-Content $rules
        $wrong = (Get-Content $rules -Raw | ConvertFrom-Json -AsHashtable -NoEnumerate)
        $wrong[0].source = 'tru'
        ConvertTo-Json -InputObject $wrong | Set-Content $rules
        (Invoke-ShardMerge @('--critical', $rules)).Code | Should -Be 1
        Get-Content $summary -Raw | Should -Match 'Expected one native variant, found 0'
    }

    It 'fails closed for missing evidence, unexpected states and inconsistent discovery' {
        (Invoke-ShardMerge).Output | Should -Match 'No shard'
        Save-Report bulk @{ $files.bulk = @(New-Mutant 1 'Killed') }
        Save-Report approval @{ $files.bulk = @(New-Mutant 1 'Ignored'); $files.approval = @(New-Mutant 2 'CompileError') }
        (Invoke-ShardMerge).Code | Should -Be 0
        Save-Report approval @{ $files.bulk = @(New-Mutant 1 'Killed') }
        (Invoke-ShardMerge).Output | Should -Match 'outside its scope'
        Save-Report approval @{ $files.approval = @(New-Mutant 1 'Pending') }
        (Invoke-ShardMerge).Output | Should -Match 'incomplete'
        Save-Report approval @{ $files.approval = @() } @('Designated.Test','Designated.Test')
        (Invoke-ShardMerge).Output | Should -Match 'different test population'
        Rename-Item -LiteralPath (Join-Path $TestDrive 'prod07-mutation-approval/mutation-report.json') -NewName 'missing.json'
        (Invoke-ShardMerge).Code | Should -Be 1
    }

    It 'uses the latest eligible immutable report for each shard and retains earlier successful shards' {
        foreach ($shard in $files.Keys) {
            Save-Report "$shard-attempt-1" @{ $files[$shard] = @(New-Mutant 1 'Killed') }
        }
        Save-Report 'bulk-attempt-2' @{ $files.bulk = @(New-Mutant 1 'Timeout') }
        Save-Report 'bulk-attempt-3' @{ $files.bulk = @(New-Mutant 1 'Pending') }
        (Invoke-ShardMerge @('--through-attempt', '2')).Code | Should -Be 0
        Get-Content $summary -Raw | Should -Match 'prod07-mutation-bulk-attempt-2'
        Get-Content $summary -Raw | Should -Match 'prod07-mutation-approval-attempt-1'
        Get-Content $summary -Raw | Should -Not -Match 'prod07-mutation-bulk-attempt-3'
        (Invoke-ShardMerge @('--through-attempt', '3')).Output | Should -Match 'incomplete'
    }

    It 'accepts a single configured shard extracted directly by the artifact action' {
        $configPath = Join-Path $TestDrive 'single.json'
        Copy-Item -LiteralPath $master -Destination $configPath
        $settings = (Get-Content $configPath -Raw | ConvertFrom-Json -AsHashtable)['stryker-config']
        ConvertTo-Json -InputObject @{ all = $settings.mutate } -Depth 4 |
            Set-Content -LiteralPath (Join-Path $TestDrive 'stryker-shards.json')
        Save-Report all @{ $files.bulk = @(New-Mutant 1 'Killed') }
        Copy-Item -LiteralPath (Join-Path $TestDrive 'prod07-mutation-all/mutation-report.json') -Destination $TestDrive
        'prod07-mutation-all-attempt-2' | Set-Content -LiteralPath (Join-Path $TestDrive 'artifact-name.txt')
        (Invoke-ShardTool @('merge', $configPath, $TestDrive, $summary, '--through-attempt', '2')).Code | Should -Be 0
        Get-Content $summary -Raw | Should -Match 'prod07-mutation-all-attempt-2'
    }

    It 'detects duplicate variant identity and compares baseline outputs without relying on native IDs' {
        Save-Report bulk @{ $files.bulk = @((New-Mutant 1 'Killed'), (New-Mutant 1 'Killed')) }
        (Invoke-ShardMerge).Output | Should -Match 'repeats a native mutant'
        Save-Report bulk @{ $files.bulk = @(New-Mutant 1 'Killed') }
        Save-Report approval @{ $files.approval = @(New-Mutant 1 'Timeout') }
        Save-Report unsharded @{ $files.bulk = @(New-Mutant 1 'Timeout'); $files.approval = @(New-Mutant 1 'Killed') } -ProjectRoot 'C:/reproduction/Products.Api'
        $baseline = Join-Path $TestDrive 'prod07-mutation-unsharded/mutation-report.json'
        (Invoke-ShardMerge @('--baseline', $baseline)).Code | Should -Be 0
        Get-Content $summary -Raw | Should -Match '0 missing, 0 added'
        Get-Content $summary -Raw | Should -Match 'New timeouts'
        Get-Content $summary -Raw | Should -Match 'Previous timeouts no longer reported'
        Save-Report unsharded @{ $files.bulk = @(New-Mutant 2 'Killed') }
        (Invoke-ShardMerge @('--baseline', $baseline)).Code | Should -Be 1
        Get-Content $summary -Raw | Should -Match '1 missing, 2 added'
    }
}
