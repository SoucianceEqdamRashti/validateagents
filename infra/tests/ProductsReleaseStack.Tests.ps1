BeforeAll {
    . "$PSScriptRoot/../ProductsReleaseStack.ps1"
}

Describe 'Products release stack reuse' {
    BeforeEach {
        $subscription = '00000000-0000-0000-0000-000000000001'
        $scope = "/subscriptions/$subscription/resourceGroups/rg-products"
        $stackId = "$scope/providers/Microsoft.Resources/deploymentStacks/products"
        $previewId = "$scope/providers/Microsoft.Resources/deploymentStacksWhatIfResults/preview-00000000000000000000000000000001"
        $deploymentId = "$scope/providers/Microsoft.Resources/deployments/products-previous"
        $appName = 'app-products-test-123'
        $appId = "$scope/providers/Microsoft.Web/sites/$appName"
        $containerName = 'aci-products-bootstrap-test'
        $containerId = "$scope/providers/Microsoft.ContainerInstance/containerGroups/$containerName"
        $workbookId = "$scope/providers/Microsoft.Insights/workbooks/00000000-0000-0000-0000-000000000002"
        $postgresId = "$scope/providers/Microsoft.DBforPostgreSQL/flexibleServers/psql-products-test"
        $ids = @($appId, $containerId, $workbookId, $postgresId)
        $stamp = '2026-12-10T12:00:00Z'
        $plan = @{
            Status = 'PreviewOnly'; ExitCode = 0; StackId = $stackId; PreviewStackId = $stackId; PreviewId = $previewId
            StackLastModified = $stamp; PreviewDiagnostics = @()
            StackChanges = @{
                denySettingsChange = @{ before = @{ mode = 'none' }; after = @{ mode = 'none' }; delta = @() }
                deploymentScopeChange = @{ before = $null; after = $null }
                resourceChanges = @()
            }
            Plan = @(foreach ($id in $ids) {
                @{ PlannedAction = 'Unchanged'; Certainty = 'definite'; ResourceId = $id
                   ManagementStatusChange = @{ before = 'managed'; after = 'managed' }
                   DenyStatusChange = @{ before = 'none'; after = 'none' } }
            })
        }
        $stack = @{
            id = $stackId; provisioningState = 'Succeeded'; systemData = @{ lastModifiedAt = '2026-12-10T11:58:00.500Z' }
            actionOnUnmanage = @{ resources = 'detach'; resourceGroups = 'detach'; managementGroups = 'detach'; resourcesWithoutDeleteSupport = 'fail' }
            denySettings = @{ mode = 'none'; applyToChildScopes = $false }
            resources = @(foreach ($id in $ids) { @{ id = $id; status = 'managed' } })
            deploymentId = $deploymentId
        }
        $deployment = @{
            id = $deploymentId
            properties = @{
                provisioningState = 'Succeeded'; templateHash = '123'
                parameters = @{
                    owner = @{ value = 'Products' }
                    location = @{ value = 'swedencentral' }
                    enabled = @{ value = $false }
                    apiKeyHashes = @{ value = @('first', 'second') }
                }
                outputs = @{
                    appName = @{ value = $appName }
                    appUrl = @{ value = "https://$appName.azurewebsites.net" }
                    databaseBootstrapName = @{ value = $containerName }
                    workbookResourceId = @{ value = $workbookId }
                    postgresHost = @{ value = 'psql-products-test.postgres.database.azure.com' }
                }
            }
        }
        $retained = @{
            id = $previewId
            properties = @{
                provisioningState = 'Succeeded'; deploymentStackResourceId = $stackId
                deploymentStackLastModified = $stamp; diagnostics = @()
                changes = @{
                    resourceChanges = @(foreach ($id in $ids) {
                        @{ id = $id; changeType = 'noChange'; changeCertainty = 'definite' }
                    })
                }
            }
        }
        $template = Join-Path $TestDrive 'products.json'
        $parameters = Join-Path $TestDrive 'parameters.json'
        @{
            metadata = @{ _generator = @{ templateHash = '123' } }
            parameters = @{
                owner = @{ type = 'string' }
                location = @{ type = 'string'; defaultValue = '[resourceGroup().location]' }
                enabled = @{ type = 'bool'; defaultValue = $false }
                apiKeyHashes = @{ type = 'array'; defaultValue = @() }
            }
        } | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $template
        @{ parameters = @{ owner = @{ value = 'Products' }; apiKeyHashes = @{ value = @('first', 'second') } } } |
            ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $parameters
        Mock Read-ProductsAzureJson { throw 'Unexpected Azure request' }
        Mock Read-ProductsAzureJson { $stack } -ParameterFilter { $Arguments[0] -eq 'stack' }
        Mock Read-ProductsAzureJson { $deployment } -ParameterFilter { $Arguments[0] -eq 'rest' }
        Mock Read-ProductsAzureJson { @{ location = 'swedencentral' } } -ParameterFilter { $Arguments[0] -eq 'group' }
        Mock Read-ProductsAzureJson { @{ id = $appId; defaultHostName = "$appName.azurewebsites.net" } } -ParameterFilter { $Arguments[0] -eq 'webapp' }
        Mock Read-ProductsAzureJson { $retained } -ParameterFilter { $Arguments[0] -eq 'stack-whatif' }
    }

    It 'reuses the deployment resolved from the unchanged, provenanced stack' {
        Find-ProductsReusableDeployment $plan $template $parameters | Should -Be $deploymentId
        Should -Invoke Read-ProductsAzureJson -Exactly 5
    }

    It 'declines a first deployment or a <Case> before reading prior outputs' -TestCases @(
        @{ Case = 'first deployment'; Change = { $plan.Plan[0].PlannedAction = 'Create' } }
        @{ Case = 'resource drift'; Change = { $plan.Plan[0].PlannedAction = 'Modify' } }
        @{ Case = 'potential result'; Change = { $plan.Plan[0].Certainty = 'potential' } }
        @{ Case = 'unresolved nested module'; Change = { $plan.PreviewDiagnostics = @(@{ code = 'NestedDeploymentShortCircuited' }) } }
        @{ Case = 'deny change'; Change = { $plan.StackChanges.denySettingsChange.after.mode = 'denyDelete' } }
        @{ Case = 'scope change'; Change = { $plan.StackChanges.deploymentScopeChange.after = '/other' } }
        @{ Case = 'management change'; Change = { $plan.Plan[0].ManagementStatusChange.before = 'notManaged' } }
        @{ Case = 'missing stack identity'; Change = { $plan.PreviewStackId = $null } }
        @{ Case = 'unknown change field'; Change = { $plan.StackChanges.newChange = @{} } }
    ) {
        param($Case, $Change)
        . $Change
        Find-ProductsReusableDeployment $plan $template $parameters | Should -BeNullOrEmpty
        Should -Invoke Read-ProductsAzureJson -Exactly 0
    }

    It 'declines a <Case> even with an unchanged plan' -TestCases @(
        @{ Case = 'stale retained preview'; Change = { $retained.properties.diagnostics = @(@{ code = 'DeploymentStackWhatIfDiagnostic_StaleWhatIf' }) } }
        @{ Case = 'changed native what-if stamp'; Change = { $retained.properties.deploymentStackLastModified = '2026-12-10T12:01:00Z' } }
        @{ Case = 'wrong retained preview'; Change = { $retained.id = "/other$previewId" } }
        @{ Case = 'missing managed resource'; Change = { $stack.resources = @($stack.resources[0], $stack.resources[1]) } }
        @{ Case = 'wrong deployment scope'; Change = { $stack.deploymentId = "/other$deploymentId" } }
        @{ Case = 'failed prior deployment'; Change = { $deployment.properties.provisioningState = 'Failed' } }
        @{ Case = 'changed template'; Change = { $deployment.properties.templateHash = '456' } }
        @{ Case = 'changed explicit parameter'; Change = { $deployment.properties.parameters.apiKeyHashes.value = @('second', 'first') } }
        @{ Case = 'changed previous default'; Change = { $deployment.properties.parameters.enabled.value = $true } }
        @{ Case = 'missing output'; Change = { $deployment.properties.outputs.Remove('workbookResourceId') } }
        @{ Case = 'workbook outside managed resources'; Change = { $deployment.properties.outputs.workbookResourceId.value = "$scope/providers/Microsoft.Insights/workbooks/00000000-0000-0000-0000-000000000099" } }
        @{ Case = 'PostgreSQL outside managed resources'; Change = { $deployment.properties.outputs.postgresHost.value = 'psql-products-other.postgres.database.azure.com' } }
        @{ Case = 'wrong app endpoint'; Change = { $deployment.properties.outputs.appUrl.value = 'https://other.azurewebsites.net' } }
    ) {
        param($Case, $Change)
        . $Change
        Find-ProductsReusableDeployment $plan $template $parameters | Should -BeNullOrEmpty
    }
}
