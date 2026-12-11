#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Deploy','VerifyDatabase','Cleanup')][string]$Phase,
    [Parameter(Mandatory)][string]$Directory
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -cne 'true') { throw 'Run verification through the trusted GitHub Actions workflow.' }
if ($env:PREVIEW_SCOPE -cnotin @('feature', 'migration')) { throw 'Expected an application feature or migration preview.' }
$migration = $env:PREVIEW_SCOPE -ceq 'migration'
if ($env:APP_NAME -cnotmatch '^app-products-dev-[a-z0-9]+$' -or
    $env:AZURE_GROUP -notmatch '^[A-Za-z0-9_.()-]+$' -or $env:AZURE_SUBSCRIPTION -notmatch '^[a-f0-9-]{36}$' -or
    $env:REHEARSAL_GROUP -cnotmatch '^rg-products-rehearsal-[a-z0-9-]+$' -or $env:REHEARSAL_GROUP -ieq $env:AZURE_GROUP -or
    $env:VERIFICATION_SERVER -cnotmatch '^psql-products-verification-[a-z0-9-]+$' -or
    $env:PR -notmatch '^[1-9][0-9]*$' -or $env:HEAD -cnotmatch '^[a-f0-9]{40}$' -or $env:BASE -cnotmatch '^[a-f0-9]{40}$' -or
    $env:GITHUB_RUN_ID -notmatch '^[1-9][0-9]*$' -or $env:GITHUB_RUN_ATTEMPT -notmatch '^[1-9][0-9]*$') {
    throw 'The verification run requires a dedicated PostgreSQL server, dev preview slot, and exact draft revision.'
}
$runName = "pr-$env:PR-$env:GITHUB_RUN_ID-$env:GITHUB_RUN_ATTEMPT"
if ($runName.Length -gt 35) { throw 'The verification resource identifier is too long.' }

$appScope = "/subscriptions/$env:AZURE_SUBSCRIPTION/resourceGroups/$env:AZURE_GROUP"
$scope = "/subscriptions/$env:AZURE_SUBSCRIPTION/resourceGroups/$env:REHEARSAL_GROUP"
$slot = "$appScope/providers/Microsoft.Web/sites/$env:APP_NAME/slots/preview"
$endpoint = "https://$env:APP_NAME-preview.azurewebsites.net"
$verificationHost = "$env:VERIFICATION_SERVER.postgres.database.azure.com"
$connection = "Host=$verificationHost;Database=products_verification;Username=$env:APP_NAME-preview;SSL Mode=VerifyFull"
$connectionSetting = 'ConnectionStrings__Products'
$probeSetting = 'Authentication__ApiKey__KeyHashes__0'
$groupArgs = @('--subscription', $env:AZURE_SUBSCRIPTION, '--resource-group', $env:REHEARSAL_GROUP)
$slotArgs = @('--subscription', $env:AZURE_SUBSCRIPTION, '--resource-group', $env:AZURE_GROUP, '--name', $env:APP_NAME, '--slot', 'preview')
$helper = "aci-$runName-verification"
$helperId = "$scope/providers/Microsoft.ContainerInstance/containerGroups/$helper"
$stack = "products-verification-$runName"
$stackId = "$scope/providers/Microsoft.Resources/deploymentStacks/$stack"
$statePath = Join-Path $Directory 'rehearsal-state.json'

function Invoke-Azure {
    param([Parameter(ValueFromRemainingArguments)][string[]]$Arguments)
    $result = & az @Arguments --only-show-errors
    if ($LASTEXITCODE -ne 0) { throw "Azure operation failed ($($Arguments[0..1] -join ' '))." }
    $result
}

function Assert-Draft {
    $request = gh api "repos/$env:GITHUB_REPOSITORY/pulls/$env:PR" | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $request.state -cne 'open' -or !$request.draft -or
        $request.base.ref -cne 'main' -or $request.head.repo.full_name -cne $env:GITHUB_REPOSITORY -or
        $request.head.sha -cne $env:HEAD -or $request.base.sha -cne $env:BASE) {
        throw 'The draft head or base changed. Start a fresh verification run.'
    }
    $currentMain = gh api "repos/$env:GITHUB_REPOSITORY/git/ref/heads/main" --jq .object.sha
    if ($LASTEXITCODE -ne 0 -or $currentMain -cne $env:BASE) {
        throw 'Main moved after preview admission. Start a fresh verification run.'
    }
}

function Get-SlotSetting([string]$Name) {
    $setting = Invoke-Azure webapp config appsettings list @slotArgs --output json |
        ConvertFrom-Json | Where-Object name -CEQ $Name
    if ($null -eq $setting -or @($setting).Count -ne 1 -or !$setting.slotSetting) {
        throw "The preview slot requires sticky setting $Name."
    }
    $setting.value
}

function Get-VerifiedPreviewSlot {
    if ((Get-SlotSetting $connectionSetting) -cne $connection) {
        throw 'The preview slot is not bound to the dedicated verification database. Apply the reviewed slot configuration before running verification.'
    }
    $slotResource = Invoke-Azure rest --method get --url "https://management.azure.com${slot}?api-version=2024-11-01" --output json |
        ConvertFrom-Json
    if ($slotResource.id -ine $slot -or $slotResource.properties.defaultHostName -cne "$env:APP_NAME-preview.azurewebsites.net" -or
        $slotResource.identity.type -ne 'SystemAssigned' -or
        $slotResource.identity.principalId -notmatch '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$') {
        throw 'The dedicated preview slot must use only its system-assigned identity.'
    }
    $cutoverPrincipal = $slotResource.tags.ProductsPreviewCutoverPrincipalId
    if ($cutoverPrincipal -notmatch '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$') {
        throw 'Verify the old preview login is disabled and record the preview slot identity in the ProductsPreviewCutoverPrincipalId slot tag.'
    }
    if ($slotResource.identity.principalId -ine $cutoverPrincipal) {
        throw 'The current preview slot identity does not match the recorded cutover. Verify the replacement identity before updating the record.'
    }
    $slotResource
}

function Stop-VerificationSlot {
    Invoke-Azure webapp stop @slotArgs --output none
    for ($attempt = 0; $attempt -lt 12; $attempt++) {
        $status = Invoke-Azure rest --method get --url "https://management.azure.com${slot}?api-version=2024-11-01" --output json |
            ConvertFrom-Json
        if ($status.id -ine $slot) { throw 'Azure returned a different slot.' }
        if ($status.properties.state -eq 'Stopped') { return }
        Start-Sleep -Seconds 5
    }
    throw 'The preview slot did not stop. The verification database cannot be reset.'
}

function Get-RunStack {
    Invoke-Azure stack group list @groupArgs --output json | ConvertFrom-Json | Where-Object id -IEQ $stackId
}

function Assert-RunStack($Stack, [switch]$Complete) {
    $resources = @($Stack.resources ?? $Stack.properties.resources).Where({ $null -ne $_ })
    if (@($resources | Where-Object { !$_.id -or $_.id -ine $helperId }).Count -or
        ($Complete -and $resources.Count -ne 1)) {
        throw 'The run stack can manage only its verification helper.'
    }
}

function Assert-RunHelper($Container) {
    if ($Container.id -ine $helperId -or $Container.tags.Rehearsal -cne $runName) {
        throw 'The SQL helper is outside this verification run.'
    }
}

function Publish-VerifiedPreview {
    Assert-Draft
    $null = Get-VerifiedPreviewSlot
    $probeKey = [Convert]::ToHexStringLower([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    Write-Output "::add-mask::$probeKey"
    $probeDigest = [Convert]::ToHexStringLower([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($probeKey)))
    $probePath = Join-Path $Directory 'probe.key'
    [IO.File]::WriteAllText($probePath, $probeKey)
    if ($IsLinux) { [IO.File]::SetUnixFileMode($probePath, 'UserRead,UserWrite') }
    Invoke-Azure webapp config appsettings set @slotArgs --settings "$probeSetting=$probeDigest" --output none
    if ((Get-SlotSetting $probeSetting) -cne $probeDigest) { throw 'The verification probe digest was not applied.' }
    $null = Get-VerifiedPreviewSlot
    Invoke-Azure webapp start @slotArgs --output none
    Invoke-Azure webapp deployment source config-zip @slotArgs --src (Join-Path $Directory 'products.zip') --timeout 180 --output none

    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(6)
    do {
        $ready = $false
        try {
            $health = Invoke-WebRequest "$endpoint/health" -MaximumRedirection 0 -TimeoutSec 10
            $version = Invoke-RestMethod "$endpoint/version" -MaximumRedirection 0 -TimeoutSec 10
            $ready = $health.StatusCode -eq 200 -and $health.Content -ceq 'Healthy' -and $version.commitSha -ceq $env:HEAD
        } catch { }
        if ($ready) {
            Assert-Draft
            $null = Get-VerifiedPreviewSlot
            "endpoint=$endpoint" >> $env:GITHUB_OUTPUT
            return
        }
        Start-Sleep -Seconds 5
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    throw 'The verification slot did not become healthy at the tested revision.'
}

if ($Phase -eq 'Deploy') {
    Assert-Draft
    $slotResource = Get-VerifiedPreviewSlot
    $previousStacks = Invoke-Azure stack group list @groupArgs --output json | ConvertFrom-Json
    $previousHelpers = Invoke-Azure container list @groupArgs --output json | ConvertFrom-Json
    if (@($previousStacks | Where-Object name -CMatch '^products-(verification|rehearsal)-pr-\d+-\d+-\d+$').Count -or
        @($previousHelpers | Where-Object name -CMatch '^aci-pr-\d+-\d+-\d+-(verification|access|migration)$').Count) {
        throw 'A previous verification helper or stack still exists. Verify its ownership and remove it before resetting the database.'
    }
    $server = Invoke-Azure postgres flexible-server show @groupArgs --name $env:VERIFICATION_SERVER --output json | ConvertFrom-Json
    $serverId = "$scope/providers/Microsoft.DBforPostgreSQL/flexibleServers/$env:VERIFICATION_SERVER"
    if ($server.id -ine $serverId -or $server.fullyQualifiedDomainName -cne $verificationHost -or
        $server.network.publicNetworkAccess -ne 'Disabled') {
        throw 'The verification server identity or private network settings do not match.'
    }

    $verifiedInputs = @{ 'products.zip' = $env:PACKAGE_DIGEST }
    if ($migration) {
        $verifiedInputs['baseline.sql'] = $env:BASELINE_DIGEST
        $verifiedInputs['candidate.sql'] = $env:CANDIDATE_DIGEST
    }

    foreach ($asset in $verifiedInputs.GetEnumerator()) {
        if ($asset.Value -cnotmatch '^[a-f0-9]{64}$' -or
            (Get-FileHash -LiteralPath (Join-Path $Directory $asset.Key)).Hash -ine $asset.Value) {
            throw "Verified package or SQL digest mismatch for $($asset.Key)."
        }
    }
    if ($env:PREVIEW_REBASELINE -ceq 'true' -and (!$migration -or $env:BASELINE_DIGEST -cne $env:CANDIDATE_DIGEST)) {
        throw 'Rebaselining requires identical verified base and candidate SQL.'
    }

    if (!$migration) {
        Assert-Draft
        @{ scope = 'feature'; head = $env:HEAD; base = $env:BASE } |
            ConvertTo-Json | Set-Content -LiteralPath $statePath
        Publish-VerifiedPreview
        return
    }

    $cases = ConvertFrom-Json -InputObject $env:PREVIEW_CASES
    $fixtureId = 0
    $deletions = @(foreach ($case in $cases) {
        $fixtureId++
        $version = 1
        foreach ($step in $case.steps) {
            if ($step.status -ge 200 -and $step.status -lt 300) {
                if ($step.action -ceq 'update') { $version++ }
                if ($step.action -ceq 'delete') { @{ id = $fixtureId; version = $version } }
            }
        }
    })
    $deletionJson = ConvertTo-Json -InputObject $deletions -Compress
    $parameters = @{
        runName = $runName; serverName = $env:VERIFICATION_SERVER; previewRole = "$env:APP_NAME-preview"
        subnetId = "$appScope/providers/Microsoft.Network/virtualNetworks/vnet-products-dev/subnets/database-bootstrap"
        baselineSql = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $Directory 'baseline.sql')))
        candidateSql = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $Directory 'candidate.sql')))
        expectedDeletesBase64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($deletionJson))
        location = $server.location
    }
    $parameters.previewPrincipalId = $slotResource.identity.principalId
    $parameterPath = Join-Path $Directory 'verification.parameters.json'
    @{
        '$schema' = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'
        contentVersion = '1.0.0.0'
        parameters = @{}
    } | ForEach-Object {
        foreach ($pair in $parameters.GetEnumerator()) { $_.parameters[$pair.Key] = @{ value = $pair.Value } }
        $_ | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $parameterPath
    }

    Import-Module (Join-Path $PSScriptRoot '../azure-stack-tool/scripts/AzureStackTool.psm1') -Force
    $stackInputs = @{
        Scope = 'group'; Subscription = $env:AZURE_SUBSCRIPTION; ResourceGroup = $env:REHEARSAL_GROUP
        StackName = $stack; TemplateFile = (Join-Path $PSScriptRoot 'rehearsal/main.bicep')
        ParameterFile = $parameterPath; ActionOnUnmanage = 'deleteResources'; OutputDirectory = (Join-Path $Directory 'stack')
    }
    $plan = Invoke-StackWorkflow @stackInputs -WhatIfOnly
    $changes = @($plan.Plan)
    if ($plan.ExitCode -ne 0 -or $changes.Count -ne 1 -or
        $changes[0].ResourceId -ine $helperId -or $changes[0].PlannedAction -ne 'Create') {
        throw 'The stack preview must create exactly the run-owned SQL helper.'
    }

    Assert-Draft
    $null = Get-VerifiedPreviewSlot
    Stop-VerificationSlot
    @{
        stack = $stack; head = $env:HEAD; base = $env:BASE; planHash = $plan.PlanHash.ToLowerInvariant()
    } | ConvertTo-Json | Set-Content -LiteralPath $statePath
    $deployment = Invoke-StackWorkflow @stackInputs -ApprovedPlanHash $plan.PlanHash -AllowUnmanage
    if ($deployment.ExitCode -ne 0) { throw 'The run-owned verification helper stack did not reconcile.' }
    Assert-RunStack (Get-RunStack) -Complete

    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(6)
    do {
        $container = Invoke-Azure container show @groupArgs --name $helper --output json | ConvertFrom-Json
        Assert-RunHelper $container
        $logs = Invoke-Azure container logs @groupArgs --name $helper --container-name postgres-client --output tsv
        if ($logs -ccontains 'VERIFICATION_DATABASE_READY') { break }
        if ($container.containers[0].instanceView.currentState.state -eq 'Terminated') {
            throw 'The verification SQL helper stopped before preparing the database.'
        }
        Start-Sleep -Seconds 5
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    if ($logs -cnotcontains 'VERIFICATION_DATABASE_READY') { throw 'The verification database did not become ready.' }

    Publish-VerifiedPreview
    return
}

if (!(Test-Path -LiteralPath $statePath -PathType Leaf)) {
    if ($Phase -eq 'Cleanup') { return }
    throw 'Missing verification run state.'
}
$state = Get-Content -Raw -LiteralPath $statePath | ConvertFrom-Json
if (!$migration) {
    if ($Phase -cne 'Cleanup' -or $state.scope -cne 'feature' -or $state.head -cne $env:HEAD -or $state.base -cne $env:BASE) {
        throw 'The ordinary preview state does not belong to this cleanup attempt.'
    }
    $probePath = Join-Path $Directory 'probe.key'
    if (Test-Path -LiteralPath $probePath -PathType Leaf) { Remove-Item -LiteralPath $probePath }
    if ($env:PREVIEW_ACCEPTANCE_SUCCEEDED -cne 'true') {
        $null = Get-VerifiedPreviewSlot
        Stop-VerificationSlot
    }
    return
}
if ($state.stack -cne $stack -or $state.head -cne $env:HEAD -or $state.base -cne $env:BASE) {
    throw 'The verification state does not belong to this workflow attempt.'
}

if ($Phase -eq 'VerifyDatabase') {
    Assert-Draft
    $null = Get-VerifiedPreviewSlot
    $container = Invoke-Azure container show @groupArgs --name $helper --output json | ConvertFrom-Json
    Assert-RunHelper $container
    $execArgs = @('container', 'exec') + $groupArgs + @('--name', $helper, '--container-name', 'postgres-client', '--exec-command', '/tmp/verify-database')
    if ($IsLinux) {
        # The Azure CLI exec client expects a terminal on GitHub runners.
        $command = (@('az') + $execArgs + @('--only-show-errors') | ForEach-Object { "'$_'" }) -join ' '
        $result = & script --quiet --return --command $command /dev/null
        if ($LASTEXITCODE) { throw 'The Azure container exec could not verify the database.' }
    } else {
        $result = Invoke-Azure @execArgs
    }
    if (($result -join ([char]10)) -notmatch '(?m)^VERIFICATION_DATABASE_VERIFIED\s*$') { throw 'The verification database assertions did not pass.' }
    New-Item -ItemType File -Path (Join-Path $Directory 'storage-verified') | Out-Null
    return
}

$probePath = Join-Path $Directory 'probe.key'
if (Test-Path -LiteralPath $probePath -PathType Leaf) { Remove-Item -LiteralPath $probePath }
try {
    $current = Get-RunStack
    if ($current) {
        Assert-RunStack $current
        Invoke-Azure stack group delete @groupArgs --name $stack --action-on-unmanage deleteResources --yes --output none
    }
    $remaining = Invoke-Azure container list @groupArgs --output json | ConvertFrom-Json
    if ((Get-RunStack) -or $helperId -in $remaining.id) { throw 'The verification helper was not removed.' }
} catch {
    try { Stop-VerificationSlot } catch { Write-Warning 'The failed verification slot could not be stopped.' }
    throw
}
if (!(Test-Path -LiteralPath (Join-Path $Directory 'storage-verified') -PathType Leaf)) {
    Stop-VerificationSlot
}
New-Item -ItemType File -Path (Join-Path $Directory 'disposal-verified') | Out-Null
