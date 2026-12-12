BeforeAll {
    . (Join-Path $PSScriptRoot '../Test-AvmFirst.ps1')
    $root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
    $storage = 'Microsoft.Storage,storageAccounts,avm/res/storage/storage-account,Available'
    $workbook = 'Microsoft.Insights,workbooks,avm/res/insights/workbook,Proposed'
    $header = 'ProviderNamespace,ResourceType,ModuleName,ModuleStatus'
    function New-Resource([string]$Type, [switch]$Existing) {
        @{ type = $Type; isExisting = [bool]$Existing; range = @{ start = @{ line = 7 } } }
    }
}

Describe 'AVM-first verification' {
    BeforeEach {
        $modules = ConvertFrom-AvmCatalog ((@($header, $storage, $workbook)) -join [char]10)
    }

    It 'checks unreferenced modules and checks entrypoints when reused as modules' {
        $graphs = [ordered]@{
            'infra/main.bicep' = @(New-Resource 'Microsoft.Storage/storageAccounts')
            'infra/experimental/storage.bicep' = @(New-Resource 'microsoft.storage/StorageAccounts')
            'infra/wrapper.bicep' = @(@{ type = '<module>'; relativePath = './main.bicep' })
        }
        $local = @(Get-LocalModules $root $graphs @('infra/main.bicep'))
        $findings = @(Find-AvmViolations $root $graphs $local $modules)
        $findings.Count | Should -Be 2
        $findings[0] | Should -Match '^infra/experimental/storage.bicep:8: AVM-001'
        $findings[1] | Should -Match '^infra/main.bicep:8: AVM-001.*br/public:avm/res/storage/storage-account:<version>'
    }

    It 'allows external modules, existing resources, unpublished candidates and entrypoint resources' {
        $graphs = [ordered]@{
            'infra/main.bicep' = @(New-Resource 'Microsoft.Storage/storageAccounts')
            'infra/wrapper.bicep' = @(
                @{ type = '<module>'; relativePath = 'br/public:avm/res/storage/storage-account:0.21.1' }
                (New-Resource 'Microsoft.Storage/storageAccounts' -Existing)
                (New-Resource 'Microsoft.Insights/workbooks')
            )
        }
        $local = @(Get-LocalModules $root $graphs @('infra/main.bicep'))
        @(Find-AvmViolations $root $graphs $local $modules).Count | Should -Be 0
    }

    It 'includes orphaned published modules and excludes deprecated modules' {
        $catalog = (@($header, $storage.Replace('Available','Orphaned'), $workbook.Replace('Proposed','Deprecated'))) -join [char]10
        $published = ConvertFrom-AvmCatalog $catalog
        $published.ContainsKey('microsoft.storage/storageaccounts') | Should -BeTrue
        $published.ContainsKey('microsoft.insights/workbooks') | Should -BeFalse
    }

    It 'fails on empty, malformed or unfamiliar catalogs' {
        foreach ($content in '<html>Unavailable</html>', ("$header" + [char]10 + "$workbook"),
            ("$header" + [char]10 + $storage.Replace('Available','Other'))) {
            { ConvertFrom-AvmCatalog $content } | Should -Throw
        }
    }

    It 'qualifies relative ARM child types and rejects dynamic types' {
        $resource = @{ type = 'Microsoft.Storage/storageAccounts'; resources = @(
            @{ type = 'blobServices'; resources = @(@{ type = 'containers' }) }
        ) }
        (Get-ArmResourceTypes @($resource)) -join ',' | Should -Be (
            'Microsoft.Storage/storageAccounts,Microsoft.Storage/storageAccounts/blobServices,Microsoft.Storage/storageAccounts/blobServices/containers'
        )
        { Get-ArmResourceTypes @(@{ type = "[parameters('resourceType')]" }) } | Should -Throw
    }
}
