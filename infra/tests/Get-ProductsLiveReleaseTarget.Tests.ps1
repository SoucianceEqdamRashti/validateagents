BeforeAll {
    $resolver = Join-Path $PSScriptRoot '../Get-ProductsLiveReleaseTarget.ps1'
    $targetInputs = @{
        Subscription = 'aaaa0a0a-bb1b-cc2c-dd3d-eeeeee4e4e4e'
        ResourceGroup = 'rg-products-live'
        StackName = 'products-live'
        ProbeKey = 'a' * 64
    }
    $scope = "/subscriptions/$($targetInputs.Subscription)/resourceGroups/$($targetInputs.ResourceGroup)/providers"
    $appName = 'app-products-dev-live'
    $appId = "$scope/Microsoft.Web/sites/$appName"
    $insightsId = "$scope/Microsoft.Insights/components/appi-products-dev-live"
    $workbookId = "$scope/Microsoft.Insights/workbooks/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"
    $origin = "https://$appName.azurewebsites.net"
    $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
        [Text.Encoding]::ASCII.GetBytes($targetInputs.ProbeKey))).ToLowerInvariant()
    function az {
        $global:LASTEXITCODE = 0
        switch ($args[0..1] -join ' ') {
            'stack group' { $liveTargetFixture.Stack | ConvertTo-Json -Depth 5 }
            'webapp show' { $liveTargetFixture.App | ConvertTo-Json }
            'webapp config' { ConvertTo-Json -InputObject $liveTargetFixture.Settings }
            default { throw 'Unexpected Azure CLI invocation.' }
        }
    }
}

Describe 'Verify an existing live release target' {
    BeforeEach {
        $liveTargetFixture = @{
            App = @{ id = $appId; defaultHostName = "$appName.azurewebsites.net" }
            Settings = @(@{ name = 'Authentication__ApiKey__KeyHashes__0'; value = $digest })
        }
        $liveTargetFixture.Stack = @{
            id = "$scope/Microsoft.Resources/deploymentStacks/$($targetInputs.StackName)"
            provisioningState = 'succeeded'
            resources = @(
                @{ id = $appId; status = 'managed' }
                @{ id = $workbookId; status = 'managed' }
                @{ id = $insightsId; status = 'managed' }
            )
            outputs = @{
                appName = @{ value = $appName }
                appUrl = @{ value = $origin }
                workbookResourceId = @{ value = $workbookId }
            }
        }
    }

    It 'Resolves the managed app, exact HTTPS origin, workbook and Application Insights component' {
        $result = & $resolver @targetInputs
        $result.AppName | Should -BeExactly $appName
        $result.AppUrl | Should -BeExactly $origin
        $result.WorkbookId | Should -BeExactly $workbookId
        $result.AppResourceId | Should -BeExactly $appId
        $result.InsightsResourceId | Should -BeExactly $insightsId
    }

    It 'Accepts scalar deployment-stack outputs' {
        $liveTargetFixture.Stack.outputs = @{ appName = $appName; appUrl = $origin; workbookResourceId = $workbookId }
        (& $resolver @targetInputs).AppUrl | Should -BeExactly $origin
    }

    It 'Rejects an unmanaged workbook or unsuccessful stack' {
        $liveTargetFixture.Stack.resources[1].status = 'detached'
        { & $resolver @targetInputs } | Should -Throw '*must manage*'
        $liveTargetFixture.Stack.resources[1].status = 'managed'
        $liveTargetFixture.Stack.provisioningState = 'failed'
        { & $resolver @targetInputs } | Should -Throw '*must manage*'
    }

    It 'Rejects an Application Insights component outside the verified stack scope' {
        $liveTargetFixture.Stack.resources[2].id = $insightsId.Replace('/rg-products-live/', '/rg-products-other/')

        { & $resolver @targetInputs } | Should -Throw '*exactly one*Application Insights*'
    }

    It 'Rejects multiple managed Application Insights components in the verified scope' {
        $liveTargetFixture.Stack.resources += @{ id = "$scope/Microsoft.Insights/components/another-component"; status = 'managed' }

        { & $resolver @targetInputs } | Should -Throw '*exactly one*Application Insights*'
    }

    It 'Rejects a different hostname or child site' {
        $liveTargetFixture.Stack.outputs.appUrl.value += '/some-path'
        { & $resolver @targetInputs } | Should -Throw '*HTTPS endpoint*'
        $liveTargetFixture.Stack.outputs.appUrl.value = $origin
        $liveTargetFixture.App.id += '/slots/other'
        { & $resolver @targetInputs } | Should -Throw '*HTTPS endpoint*'
    }

    It 'Rejects a key digest absent from the actual App Service' {
        $liveTargetFixture.Settings = @()
        { & $resolver @targetInputs } | Should -Throw '*digest is missing*'
    }
}
