BeforeAll {
    Import-Module "$PSScriptRoot/../scripts/AzureStackTool.psm1" -Force
    $preview = Get-Content "$PSScriptRoot/fixtures/preview.json" -Raw | ConvertFrom-Json -AsHashtable
    $plan = @(ConvertTo-StackChangeSummary $preview)
}

Describe 'Stack preview' {
    It 'classifies changes independently and retains nested identity' {
        $plan.PlannedAction -join ',' | Should -Be 'Create,Modify,Delete,Detach,Unchanged,Uncertain'
        $plan[0].ResourceType | Should -Be 'Microsoft.Web/sites/slots'
        $plan[0].ResourceId | Should -Not -Be $plan[1].ResourceId
    }
    It 'accepts an explicit empty change set' {
        @(ConvertTo-StackChangeSummary @{ changes = @{ resourceChanges = @() } }).Count | Should -Be 0
    }
    It 'rejects an unrecognized response' {
        { ConvertTo-StackChangeSummary @{ error = 'failed' } } | Should -Throw
    }
    It 'keeps a deployment-time ARM ID expression as an uncertain preview row' {
        $expression = "[extensionResourceId('/subscriptions/s/resourceGroups/a', 'Microsoft.Authorization/roleAssignments', reference('identity').principalId)]"
        $rows = @(ConvertTo-StackChangeSummary @{ changes = @{ resourceChanges = @(@{
            id = $expression; type = 'Microsoft.Authorization/roleAssignments'; changeType = 'unsupported'; changeCertainty = 'definite'
        }) } })
        $rows[0].PlannedAction | Should -Be 'Uncertain'
        $rows[0].ResourceId | Should -Be $expression
        (Compare-StackDeployment $rows @{}).Result | Should -Be 'Not Verified'
    }
}

Describe 'Reconciliation' {
    It 'uses full IDs and distinguishes failed, verified, missing and unexpected outcomes' {
        $evidence = @{}
        $evidence[$plan[0].ResourceId.ToUpperInvariant()] = @{ Failed = $true }
        $evidence[$plan[1].ResourceId] = @{ Live = @{ properties = @{ enabled = $true } } }
        $evidence[$plan[2].ResourceId] = @{ Deleted = $true }
        $evidence[$plan[3].ResourceId] = @{ Detached = $true }
        $evidence['/subscriptions/s/resourceGroups/c'] = @{ Deleted = $true }
        $rows = @(Compare-StackDeployment $plan $evidence)
        $rows.Result -join ',' | Should -Be 'Failed,Match,Match,Match,Not Verified,Not Verified,Unexpected'
    }
    It 'treats successful writes without property evidence as inconclusive' {
        $evidence = @{}
        $evidence[$plan[1].ResourceId] = @{ Written = $true }
        (Compare-StackDeployment @($plan[1]) $evidence).Result | Should -Be 'Not Verified'
    }
    It 'reports a conflicting readable property' {
        $evidence = @{}
        $evidence[$plan[1].ResourceId] = @{ Live = @{ properties = @{ enabled = $false } } }
        (Compare-StackDeployment @($plan[1]) $evidence).Result | Should -Be 'Mismatch'
    }

    It 'verifies converged managed resources despite provider defaults or a Created response' {
        $evidence = @{}
        $evidence[$plan[1].ResourceId] = @{
            Managed = $true; PostAction = 'Unchanged'; PostCertainty = 'definite'
            Live = @{ properties = @{ enabled = $false } }
        }
        $evidence[$plan[4].ResourceId] = @{
            Managed = $true; PostAction = 'Unchanged'; PostCertainty = 'definite'; Created = $true
        }
        $rows = @(Compare-StackDeployment @($plan[1], $plan[4]) $evidence)
        $rows.Result -join ',' | Should -Be 'Match,Match'
        $rows.Actual -join ',' | Should -Be 'Managed with no residual change,Managed with no residual change'
    }

    It 'does not accept convergence evidence for a detached, unmanaged, or uncertain resource' {
        $id = $plan[1].ResourceId
        $evidence = @{}
        $evidence[$id] = @{ Managed = $true; PostAction = 'Unchanged'; PostCertainty = 'definite'; Detached = $true }
        (Compare-StackDeployment @($plan[1]) $evidence).Result | Should -Be 'Mismatch'
        $evidence[$id] = @{ PostAction = 'Unchanged'; PostCertainty = 'definite' }
        (Compare-StackDeployment @($plan[1]) $evidence).Result | Should -Be 'Not Verified'
        $evidence[$id] = @{ Managed = $true; PostAction = 'Unchanged'; PostCertainty = 'potential' }
        (Compare-StackDeployment @($plan[1]) $evidence).Result | Should -Be 'Not Verified'
    }
}

Describe 'Workflow' {
    BeforeEach {
        $template = New-Item "$TestDrive/template.bicep" -ItemType File -Force
        $settings = @{
            Scope = 'group'; ResourceGroup = 'rg'; StackName = 'stack'; Subscription = '00000000-0000-0000-0000-000000000000'
            TemplateFile = $template.FullName; OutputDirectory = $TestDrive; VerificationAttempts = 1
        }
        Mock Invoke-AzNative -ModuleName AzureStackTool {
            @{ ExitCode = 0; Stdout = '{"properties":{"provisioningState":"succeeded","changes":{"resourceChanges":[]}}}'; Stderr = '' }
        }
    }
    It 'writes the native preview and skips deployment in preview mode' {
        $report = Invoke-StackWorkflow @settings -WhatIfOnly
        $report.ExitCode | Should -Be 0
        Test-Path (Join-Path $report.OutputDirectory 'what-if.json') | Should -BeTrue
        Should -Invoke Invoke-AzNative -ModuleName AzureStackTool -Exactly 1 -ParameterFilter {
            $Arguments[0] -eq 'stack-whatif' -and $Arguments -contains '--no-pretty-print'
        }
    }
    It 'returns exit 2 on malformed preview JSON' {
        Mock Invoke-AzNative -ModuleName AzureStackTool { @{ ExitCode = 0; Stdout = '<bad>'; Stderr = '' } }
        (Invoke-StackWorkflow @settings -WhatIfOnly).ExitCode | Should -Be 2
    }
    It 'returns exit 2 on CLI preview failure' {
        Mock Invoke-AzNative -ModuleName AzureStackTool { @{ ExitCode = 9; Stdout = ''; Stderr = 'authorization failed' } }
        (Invoke-StackWorkflow @settings -WhatIfOnly).ExitCode | Should -Be 2
    }
    It 'returns exit 4 if a reviewed fingerprint differs' {
        (Invoke-StackWorkflow @settings -ApprovedPlanHash ('a' * 64)).ExitCode | Should -Be 4
        Should -Invoke Invoke-AzNative -ModuleName AzureStackTool -Exactly 0 -ParameterFilter { $Arguments[0] -eq 'stack' }
    }
    It 'refreshes an interactively approved preview and blocks a changed plan' {
        $previewReport = Invoke-StackWorkflow @settings -WhatIfOnly
        Mock Read-Host -ModuleName AzureStackTool { $previewReport.PlanHash }
        Mock Invoke-AzNative -ModuleName AzureStackTool {
            @{ ExitCode = 0; Stdout = '{"changes":{"resourceChanges":[{"id":"/subscriptions/s/resourceGroups/a","changeType":"detach"}]}}'; Stderr = '' }
        } -ParameterFilter { @($Arguments -like 'approve-*').Count -gt 0 }
        $report = Invoke-StackWorkflow @settings
        $report.ExitCode | Should -Be 4
        $report.Error | Should -Match 'changed while waiting'
        Should -Invoke Invoke-AzNative -ModuleName AzureStackTool -Exactly 0 -ParameterFilter { $Arguments[0] -eq 'stack' }
    }
    It 'returns exit 3 and reconciles even if stack create fails' {
        $previewReport = Invoke-StackWorkflow @settings -WhatIfOnly
        Mock Invoke-AzNative -ModuleName AzureStackTool { @{ ExitCode = 7; Stdout = ''; Stderr = 'partial failure' } } -ParameterFilter {
            $Arguments[0] -eq 'stack' -and $Arguments[2] -eq 'create'
        }
        $report = Invoke-StackWorkflow @settings -ApprovedPlanHash $previewReport.PlanHash
        $report.ExitCode | Should -Be 3
        $report.Deployment.ExitCode | Should -Be 7
    }
    It 'suppresses Azure CLI confirmation text when updating an approved stack' {
        Mock Invoke-AzNative -ModuleName AzureStackTool {
            $json = '{"provisioningState":"Succeeded"}'
            if ($Arguments -notcontains '--yes') {
                $json = "The Deployment stack already exists.`n$json"
            }
            @{ ExitCode = 0; Stdout = $json; Stderr = '' }
        } -ParameterFilter { $Arguments[0] -eq 'stack' -and $Arguments[2] -eq 'create' }

        $previewReport = Invoke-StackWorkflow @settings -WhatIfOnly
        $report = Invoke-StackWorkflow @settings -ApprovedPlanHash $previewReport.PlanHash

        $report.Status | Should -Be 'Reconciled'
        $report.Deployment.Error | Should -BeNullOrEmpty
    }

    It 'completes an update when the stack retains the resource and Azure reports no residual change' {
        Mock Invoke-AzNative -ModuleName AzureStackTool {
            @{ ExitCode = 0; Stdout = '{"changes":{"resourceChanges":[{"id":"/subscriptions/s/resourceGroups/rg/providers/Microsoft.Web/sites/app","changeType":"modify","changeCertainty":"definite"}]}}'; Stderr = '' }
        } -ParameterFilter { $Arguments[0] -eq 'stack-whatif' -and @($Arguments -like 'preview-*').Count -gt 0 }
        Mock Invoke-AzNative -ModuleName AzureStackTool {
            @{ ExitCode = 0; Stdout = '{"changes":{"resourceChanges":[{"id":"/subscriptions/s/resourceGroups/rg/providers/Microsoft.Web/sites/app","changeType":"noChange","changeCertainty":"definite"}]}}'; Stderr = '' }
        } -ParameterFilter { $Arguments[0] -eq 'stack-whatif' -and @($Arguments -like 'verify-*').Count -gt 0 }
        Mock Invoke-AzNative -ModuleName AzureStackTool {
            @{ ExitCode = 0; Stdout = '{"provisioningState":"Succeeded","resources":[{"id":"/subscriptions/s/resourceGroups/rg/providers/Microsoft.Web/sites/app","status":"managed"}]}'; Stderr = '' }
        } -ParameterFilter { $Arguments[0] -eq 'stack' -and $Arguments[2] -eq 'create' }

        $previewReport = Invoke-StackWorkflow @settings -WhatIfOnly
        $report = Invoke-StackWorkflow @settings -ApprovedPlanHash $previewReport.PlanHash
        $report.ExitCode | Should -Be 0
        $report.Status | Should -Be 'Reconciled'
        $report.Reconciliation.Actual | Should -Be 'Managed with no residual change'
        Should -Invoke Invoke-AzNative -ModuleName AzureStackTool -Exactly 0 -ParameterFilter { $Arguments[0] -eq 'resource' }
    }
    It 'lists correlated operations and reconciles a partial deployment' {
        $before = Get-Content "$PSScriptRoot/fixtures/preview.json" -Raw
        $partial = Get-Content "$PSScriptRoot/fixtures/partial-deployment.json" -Raw
        Mock Invoke-AzNative -ModuleName AzureStackTool { @{ ExitCode = 0; Stdout = $before; Stderr = '' } } -ParameterFilter {
            $Arguments[0] -eq 'stack-whatif'
        }
        Mock Invoke-AzNative -ModuleName AzureStackTool { @{ ExitCode = 7; Stdout = $partial; Stderr = 'partial failure' } } -ParameterFilter {
            $Arguments[0] -eq 'stack'
        }
        Mock Invoke-AzNative -ModuleName AzureStackTool {
            @{ ExitCode = 0; Stdout = '[{"operationId":"created-slot","properties":{"provisioningState":"Succeeded","provisioningOperation":"Create","statusCode":"Created","targetResource":{"id":"/subscriptions/s/resourceGroups/a/providers/Microsoft.Web/sites/orders/slots/staging","resourceType":"Microsoft.Web/sites/slots"}}}]'; Stderr = '' }
        } -ParameterFilter { $Arguments[0] -eq 'deployment' }
        $previewReport = Invoke-StackWorkflow @settings -WhatIfOnly
        (Invoke-StackWorkflow @settings -ApprovedPlanHash $previewReport.PlanHash).ExitCode | Should -Be 4
        $report = Invoke-StackWorkflow @settings -ApprovedPlanHash $previewReport.PlanHash -AllowUnmanage -Markdown
        $report.ExitCode | Should -Be 3
        $report.OperationIds | Should -Contain 'created-slot'
        $report.Reconciliation.Result -join ',' | Should -Be 'Match,Failed,Match,Match,Not Verified,Not Verified'
        Test-Path (Join-Path $report.OutputDirectory 'summary.md') | Should -BeTrue
        Should -Invoke Invoke-AzNative -ModuleName AzureStackTool -Exactly 1 -ParameterFilter {
            ($Arguments[0..3] -join ' ') -eq 'deployment operation group list' -and $Arguments -contains 'orders'
        }
    }
    It 'uses the subscription stack commands and returns exit 5 for inconclusive changes' {
        $settings.Scope = 'sub'
        $settings.Remove('ResourceGroup')
        $settings.Location = 'swedencentral'
        Mock Invoke-AzNative -ModuleName AzureStackTool {
            @{ ExitCode = 0; Stdout = '{"changes":{"resourceChanges":[{"id":"/subscriptions/s/resourceGroups/a","changeType":"modify"}]}}'; Stderr = '' }
        } -ParameterFilter { $Arguments[0] -eq 'stack-whatif' }
        Mock Invoke-AzNative -ModuleName AzureStackTool {
            @{ ExitCode = 0; Stdout = '{"provisioningState":"Succeeded"}'; Stderr = '' }
        } -ParameterFilter { $Arguments[0] -eq 'stack' }
        $previewReport = Invoke-StackWorkflow @settings -WhatIfOnly
        $report = Invoke-StackWorkflow @settings -ApprovedPlanHash $previewReport.PlanHash
        $report.ExitCode | Should -Be 5
        $report.Reconciliation.Result | Should -Be 'Not Verified'
        Should -Invoke Invoke-AzNative -ModuleName AzureStackTool -Exactly 1 -ParameterFilter {
            ($Arguments[0..2] -join ' ') -eq 'stack sub create' -and $Arguments -contains 'swedencentral'
        }
        Should -Invoke Invoke-AzNative -ModuleName AzureStackTool -Exactly 3 -ParameterFilter {
            ($Arguments[0..2] -join ' ') -eq 'stack-whatif sub create'
        }
    }
}
