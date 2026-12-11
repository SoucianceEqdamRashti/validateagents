#Requires -Version 7.0

function Read-ProductsAzureJson {
    param([string[]]$Arguments)

    $PSNativeCommandUseErrorActionPreference = $false
    $json = az @Arguments --only-show-errors --output json
    if ($LASTEXITCODE -ne 0) { return }
    ConvertFrom-Json -InputObject ($json -join "`n") -AsHashtable
}

function Test-ProductsUnchangedAdjustment($Change) {
    if ($null -eq $Change) { return $true }
    if ($Change -isnot [System.Collections.IDictionary] -or
        !$Change.Contains('before') -or !$Change.Contains('after') -or
        @($Change.Keys | Where-Object { $_ -notin 'before', 'after', 'delta' }).Count -or
        @($Change.delta | Where-Object { $null -ne $_ -and $_.changeType -ne 'noEffect' }).Count) {
        return $false
    }
    (ConvertTo-Json -InputObject $Change.before -Depth 20 -Compress) -ceq
        (ConvertTo-Json -InputObject $Change.after -Depth 20 -Compress)
}

function Find-ProductsReusableDeployment {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]$Plan,
        [Parameter(Mandatory)][string]$TemplateFile,
        [Parameter(Mandatory)][string]$ParameterFile
    )

    if ($Plan.Status -ne 'PreviewOnly' -or $Plan.ExitCode -ne 0 -or !$Plan.Plan.Count -or
        !$Plan.StackLastModified -or $Plan.PreviewStackId -ine $Plan.StackId -or
        @($Plan.PreviewDiagnostics | Where-Object { $null -ne $_ }).Count -or
        !(Test-ProductsUnchangedAdjustment $Plan.StackChanges.denySettingsChange) -or
        !(Test-ProductsUnchangedAdjustment $Plan.StackChanges.deploymentScopeChange) -or
        @($Plan.StackChanges.Keys | Where-Object { $_ -notin 'denySettingsChange', 'deploymentScopeChange', 'resourceChanges' }).Count) {
        Write-Verbose 'Stack reuse requires a definitive preview of the current stack and unchanged policies.'
        return
    }
    foreach ($row in $Plan.Plan) {
        if ($row.PlannedAction -ne 'Unchanged' -or $row.Certainty -ne 'definite' -or
            @($row.Delta | Where-Object { $null -ne $_ -and $_.changeType -ne 'noEffect' }).Count -or
            !(Test-ProductsUnchangedAdjustment $row.ManagementStatusChange) -or
            !(Test-ProductsUnchangedAdjustment $row.DenyStatusChange)) {
            Write-Verbose 'Stack reuse requires every resource and its management and deny state to be unchanged.'
            return
        }
    }
    if ($Plan.StackId -notmatch '^(?<scope>/subscriptions/(?<sub>[a-f0-9-]{36})/resourceGroups/(?<rg>[\w.()-]+))/providers/Microsoft.Resources/deploymentStacks/(?<stack>[\w.-]+)$') {
        Write-Verbose 'Stack reuse requires a valid resource group stack ID.'
        return
    }
    $scope = $Matches.scope
    $subscription = $Matches.sub
    $group = $Matches.rg
    $stackName = $Matches.stack
    if ($Plan.PreviewId -notmatch "^$([regex]::Escape($scope))/providers/Microsoft.Resources/deploymentStacksWhatIfResults/preview-[a-f0-9]{32}$") {
        Write-Verbose 'Stack reuse requires the exact retained what-if in the stack resource group.'
        return
    }
    $stack = Read-ProductsAzureJson @('stack', 'group', 'show', '--subscription', $subscription,
        '--resource-group', $group, '--name', $stackName)
    if ($stack.id -ine $Plan.StackId -or $stack.provisioningState -ne 'Succeeded' -or
        ($stack.deploymentScope -and $stack.deploymentScope -ine $scope) -or
        $stack.actionOnUnmanage.resources -ne 'detach' -or $stack.actionOnUnmanage.resourceGroups -ne 'detach' -or
        $stack.actionOnUnmanage.managementGroups -ne 'detach' -or
        $stack.actionOnUnmanage.resourcesWithoutDeleteSupport -ne 'fail' -or
        $stack.denySettings.mode -ne 'none' -or $stack.denySettings.applyToChildScopes -ne $false -or
        $stack.denySettings.excludedActions.Count -or $stack.denySettings.excludedPrincipals.Count -or
        @($stack.resources | Where-Object status -NE 'managed').Count) {
        Write-Verbose 'The current stack identity, version, policy, or state could not be verified.'
        return
    }
    $managed = @($stack.resources.id | Sort-Object -Unique)
    $planned = @($Plan.Plan.ResourceId | Sort-Object -Unique)
    if ($managed.Count -ne $stack.resources.Count -or $planned.Count -ne $Plan.Plan.Count -or
        $managed.Count -ne $planned.Count -or
        @($planned | Where-Object { !$_ -or $_ -notin $managed }).Count) {
        Write-Verbose 'The preview resource set differs from current stack membership.'
        return
    }
    $deploymentId = $stack.deploymentId
    if ($deploymentId -notmatch "^$([regex]::Escape($scope))/providers/Microsoft.Resources/deployments/[\w.()-]+$") {
        Write-Verbose 'The stack does not point to a deployment in its resource group.'
        return
    }
    $deployment = Read-ProductsAzureJson @('rest', '--method', 'get', '--url',
        "https://management.azure.com${deploymentId}?api-version=2022-09-01")
    $deployed = $deployment.properties
    $template = Get-Content -LiteralPath $TemplateFile -Raw | ConvertFrom-Json -AsHashtable
    $inputs = (Get-Content -LiteralPath $ParameterFile -Raw | ConvertFrom-Json -AsHashtable).parameters
    $templateHash = [string]$template.metadata._generator.templateHash
    if ($deployment.id -ine $deploymentId -or $deployed.provisioningState -ne 'Succeeded' -or
        !$templateHash -or $templateHash -cne [string]$deployed.templateHash -or
        $template.parameters.Count -ne $deployed.parameters.Count -or
        @($inputs.Keys | Where-Object { !$template.parameters.Contains($_) }).Count) {
        Write-Verbose 'The prior deployment identity, state, template, or parameter set differs.'
        return
    }
    foreach ($name in $template.parameters.Keys) {
        $prior = $deployed.parameters[$name]
        if (!$prior -or !$prior.Contains('value')) { return }
        if ($inputs.Contains($name)) {
            if (!$inputs[$name].Contains('value')) { return }
            $expected = $inputs[$name].value
        } else {
            if (!$template.parameters[$name].Contains('defaultValue')) { return }
            $expected = $template.parameters[$name].defaultValue
            if ($name -ceq 'location' -and $expected -ceq '[resourceGroup().location]') {
                $expected = (Read-ProductsAzureJson @('group', 'show', '--subscription', $subscription, '--name', $group)).location
                if (!$expected) { return }
            } elseif ($expected -is [string] -and $expected.StartsWith('[')) {
                return
            }
        }
        if ((ConvertTo-Json -InputObject $expected -Depth 20 -Compress) -cne
            (ConvertTo-Json -InputObject $prior.value -Depth 20 -Compress)) {
            Write-Verbose 'The effective deployment parameters differ.'
            return
        }
    }
    $output = $deployed.outputs
    if ($output.appName.value -cnotmatch '^app-products-[a-z0-9-]+$' -or
        $output.databaseBootstrapName.value -cnotmatch '^aci-products-bootstrap-[a-z0-9-]+$' -or
        "$scope/providers/Microsoft.Web/sites/$($output.appName.value)" -notin $managed -or
        "$scope/providers/Microsoft.ContainerInstance/containerGroups/$($output.databaseBootstrapName.value)" -notin $managed -or
        $output.workbookResourceId.value -notmatch "^$([regex]::Escape($scope))/providers/Microsoft.Insights/workbooks/[a-f0-9-]{36}$" -or
        $output.workbookResourceId.value -notin $managed) {
        Write-Verbose 'The prior deployment outputs do not identify the managed Products resources.'
        return
    }
    if ($output.postgresHost.value -cnotmatch '^(psql-products-[a-z0-9-]+)\.postgres\.database\.azure\.com$' -or
        "$scope/providers/Microsoft.DBforPostgreSQL/flexibleServers/$($Matches[1])" -notin $managed) {
        Write-Verbose 'The prior PostgreSQL output does not match a managed server.'
        return
    }
    $app = Read-ProductsAzureJson @('webapp', 'show', '--subscription', $subscription,
        '--resource-group', $group, '--name', $output.appName.value)
    if (!$app.defaultHostName -or $app.id -ine "$scope/providers/Microsoft.Web/sites/$($output.appName.value)" -or
        $output.appUrl.value -cne "https://$($app.defaultHostName)") {
        Write-Verbose 'The prior endpoint does not match the managed App Service default hostname.'
        return
    }
    # Azure emits a stale diagnostic on a retained result when the stack has changed.
    # Its what-if stamp and the live stack's systemData stamp describe different events.
    $currentPreview = Read-ProductsAzureJson @('stack-whatif', 'group', 'show', '--subscription', $subscription,
        '--id', $Plan.PreviewId, '--no-pretty-print')
    $current = $currentPreview.properties ?? $currentPreview
    if ($currentPreview.id -ine $Plan.PreviewId -or $current.provisioningState -ne 'Succeeded' -or
        $current.deploymentStackResourceId -ine $Plan.StackId -or !$current.deploymentStackLastModified -or
        ([DateTimeOffset]$current.deploymentStackLastModified) -ne ([DateTimeOffset]$Plan.StackLastModified) -or
        $current.error -or @($current.diagnostics | Where-Object { $null -ne $_ }).Count -or
        $current.changes.resourceChanges.Count -ne $planned.Count -or
        @($current.changes.resourceChanges.id | Sort-Object -Unique).Count -ne $planned.Count -or
        @($current.changes.resourceChanges | Where-Object {
            $_.id -notin $planned -or $_.changeType -ne 'noChange' -or $_.changeCertainty -ne 'definite'
        }).Count) {
        Write-Verbose 'The retained what-if has become stale or could not be reverified.'
        return
    }
    $deploymentId
}
