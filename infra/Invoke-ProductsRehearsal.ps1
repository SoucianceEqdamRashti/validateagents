#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Deploy','VerifyDatabase','Dispose')][string]$Phase,
    [Parameter(Mandatory)][string]$Directory,
    [switch]$Recover
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -cne 'true') { throw 'Run the Azure rehearsal through the trusted GitHub Actions workflow.' }
if ($env:APP_NAME -cnotmatch '^app-products-dev-[a-z0-9]+$' -or
    $env:AZURE_GROUP -notmatch '^[A-Za-z0-9_.()-]+$' -or $env:AZURE_SUBSCRIPTION -notmatch '^[a-f0-9-]{36}$' -or
    $env:REHEARSAL_GROUP -notmatch '^rg-products-rehearsal-[a-z0-9-]+$' -or $env:REHEARSAL_GROUP -ieq $env:AZURE_GROUP -or
    $env:RECOVERY_ACCOUNT -cnotmatch '^[a-z0-9]{3,24}$' -or $env:RECOVERY_CONTAINER -cnotmatch '^[a-z0-9-]{3,63}$' -or
    $env:PR -notmatch '^[1-9][0-9]*$' -or $env:HEAD -cnotmatch '^[a-f0-9]{40}$' -or $env:BASE -cnotmatch '^[a-f0-9]{40}$' -or
    $env:GITHUB_RUN_ID -notmatch '^[1-9][0-9]*$' -or $env:GITHUB_RUN_ATTEMPT -notmatch '^[1-9][0-9]*$') {
    throw 'The rehearsal requires a designated dev app and an exact draft revision.'
}
$runId = $env:GITHUB_RUN_ID
$attempt = $env:GITHUB_RUN_ATTEMPT
if ($Recover) {
    if ($env:REHEARSAL_RUN -notmatch '^[1-9][0-9]*$' -or $env:REHEARSAL_ATTEMPT -notmatch '^[1-9][0-9]*$') {
        throw 'Recovery must identify the original workflow attempt.'
    }
    $runId = $env:REHEARSAL_RUN
    $attempt = $env:REHEARSAL_ATTEMPT
}
$runName = "pr-$env:PR-$runId-$attempt"
if ($runName.Length -gt 35) { throw 'The rehearsal resource identifier is too long.' }
$db = "products_$($runName.Replace('-', '_'))"
$server = $env:APP_NAME.Replace('app-', 'psql-')
$access = "aci-$runName-access"
$migration = "aci-$runName-migration"
$identity = "id-$runName-migration"
$appScope = "/subscriptions/$env:AZURE_SUBSCRIPTION/resourceGroups/$env:AZURE_GROUP"
$scope = "/subscriptions/$env:AZURE_SUBSCRIPTION/resourceGroups/$env:REHEARSAL_GROUP"
$stack = "products-rehearsal-$runName"
$slot = "$appScope/providers/Microsoft.Web/sites/$env:APP_NAME/slots/preview"
$endpoint = "https://$env:APP_NAME-preview.azurewebsites.net"
$groupArgs = @('--subscription', $env:AZURE_SUBSCRIPTION, '--resource-group', $env:REHEARSAL_GROUP)
$appGroupArgs = @('--subscription', $env:AZURE_SUBSCRIPTION, '--resource-group', $env:AZURE_GROUP)
$slotArgs = $appGroupArgs + @('--name', $env:APP_NAME, '--slot', 'preview')
$expected = @(
    "$appScope/providers/Microsoft.DBforPostgreSQL/flexibleServers/$server/databases/$db"
    "$scope/providers/Microsoft.ManagedIdentity/userAssignedIdentities/$identity"
    "$scope/providers/Microsoft.ContainerInstance/containerGroups/$access"
    "$scope/providers/Microsoft.ContainerInstance/containerGroups/$migration"
)
$statePath = Join-Path $Directory 'rehearsal-state.json'
$backup = Join-Path $Directory 'recovery.zip'
$storageCheck = Join-Path $Directory 'storage-verified'
$restorationCheck = Join-Path $Directory 'restoration-verified'
$disposalCheck = Join-Path $Directory 'disposal-verified'
$probeFile = Join-Path $Directory 'probe.key'
$blobArgs = @('--account-name', $env:RECOVERY_ACCOUNT, '--container-name', $env:RECOVERY_CONTAINER, '--auth-mode', 'login')
$connectionSetting = 'ConnectionStrings__Products'
$probeSetting = 'Authentication__ApiKey__KeyHashes__0'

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
        throw 'The draft head or base changed. Start a fresh rehearsal.'
    }
}

function Save-RecoveryState {
    Invoke-Azure storage blob upload @blobArgs --name "$runName/state.json" --file $statePath --overwrite true --output none
}

function Get-SlotCommit([switch]$VersionOnly) {
    if (!$VersionOnly) {
        $health = Invoke-WebRequest "$endpoint/health" -MaximumRedirection 0 -TimeoutSec 10
        if ($health.StatusCode -ne 200 -or $health.Content -cne 'Healthy') { throw 'The preview slot is not healthy.' }
    }
    $version = Invoke-RestMethod "$endpoint/version" -MaximumRedirection 0 -TimeoutSec 10
    if ($version.commitSha -cnotmatch '^[a-f0-9]{40}$') {
        throw 'The preview slot does not identify its build.'
    }
    $version.commitSha
}

function Wait-SlotCommit([string]$Commit, [switch]$VersionOnly) {
    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(6)
    do {
        try { if ((Get-SlotCommit -VersionOnly:$VersionOnly) -ceq $Commit) { return } } catch {}
        Start-Sleep -Seconds 5
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    throw 'Preview slot did not become healthy at the expected revision.'
}

function Get-SlotSetting([string]$Name) {
    $setting = Invoke-Azure webapp config appsettings list @slotArgs --output json |
        ConvertFrom-Json | Where-Object name -CEQ $Name
    if ($null -eq $setting -or @($setting).Count -ne 1 -or !$setting.slotSetting) {
        throw "The dev preview requires the sticky slot setting $Name."
    }
    $setting.value
}

function Set-PreviewSettings([string]$Connection, [string]$ProbeDigest) {
    Invoke-Azure webapp config appsettings set @slotArgs --settings "$connectionSetting=$Connection" "$probeSetting=$ProbeDigest" --output none
    if ((Get-SlotSetting $connectionSetting) -cne $Connection -or (Get-SlotSetting $probeSetting) -cne $ProbeDigest) {
        throw 'The preview database binding and probe digest could not be verified.'
    }
}

function Publish-Preview([string]$Archive) {
    Invoke-Azure webapp deployment source config-zip @slotArgs --src $Archive --timeout 180 --output none
    Invoke-Azure webapp restart @slotArgs --output none
}

function Wait-Helper([string]$Name, [string]$Marker, [switch]$ForCleanup) {
    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(5)
    do {
        $helper = Invoke-Azure container show @groupArgs --name $Name --output json | ConvertFrom-Json
        if ($helper.tags.Rehearsal -cne $runName) { throw 'The container is outside this rehearsal.' }
        $containerState = $helper.containers[0].instanceView.currentState.state
        if ($containerState -eq 'Terminated') {
            throw "Rehearsal helper $Name stopped before it reported success."
        }
        if ($containerState -eq 'Running') {
            $log = Invoke-Azure container logs @groupArgs --name $Name --container-name postgres-client --output tsv
            if ($log -ccontains $Marker) { return }
            if ($ForCleanup -and $log -ccontains 'REHEARSAL_CLEANUP_AVAILABLE' -and
                ($log -ccontains 'REHEARSAL_CLEANUP_READY' -or $log -ccontains 'REHEARSAL_HELPER_FAILED')) { return }
            if ($log -ccontains 'REHEARSAL_HELPER_FAILED') { throw "Rehearsal helper $Name reported a database preparation failure." }
        }
        Start-Sleep -Seconds 5
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    throw "Rehearsal helper $Name did not produce its ready marker."
}

function Start-CleanupHelper {
    $helper = Invoke-Azure container show @groupArgs --name $access --output json | ConvertFrom-Json
    if ($helper.id -ine $expected[2] -or $helper.tags.Rehearsal -cne $runName) {
        throw 'Refusing to restart a cleanup helper outside this rehearsal.'
    }
    if ($helper.instanceView.state -eq 'Stopped' -or $helper.containers[0].instanceView.currentState.state -eq 'Terminated') {
        Invoke-Azure container start @groupArgs --name $access --output none
    }
    Wait-Helper $access 'REHEARSAL_ACCESS_READY' -ForCleanup
}

function Invoke-HelperCheck([string]$Name, [string]$Command, [string]$Marker) {
    $helper = Invoke-Azure container show @groupArgs --name $Name --output json | ConvertFrom-Json
    if ($helper.id -notin $expected -or $helper.tags.Rehearsal -cne $runName) {
        throw 'Refusing to run a database check outside this rehearsal.'
    }
    $execArgs = @('container', 'exec') + $groupArgs + @('--name', $Name, '--container-name', 'postgres-client', '--exec-command', $Command)
    if ($IsLinux) {
        # A GitHub-hosted job has no terminal for the interactive Azure CLI exec client.
        $commandLine = (@('az') + $execArgs + @('--only-show-errors') | ForEach-Object { "'$_'" }) -join ' '
        $result = & script --quiet --return --command $commandLine /dev/null
        if ($LASTEXITCODE) { throw 'Azure container exec could not run the database check.' }
    } else {
        $result = Invoke-Azure @execArgs
    }
    if (($result -join ([char]10)) -notmatch "(?m)^$Marker\s*$") { throw "Missing $Marker result." }
}

function Get-RehearsalStack {
    Invoke-Azure stack group list @groupArgs --output json | ConvertFrom-Json |
        Where-Object id -IEQ "$scope/providers/Microsoft.Resources/deploymentStacks/$stack"
}

function Assert-StackResources($Stack, [switch]$Complete) {
    $resources = @($Stack.resources ?? $Stack.properties.resources)
    if (@($resources | Where-Object { !$_.id -or $_.id -notin $expected }).Count -or
        ($Complete -and $resources.Count -ne $expected.Count)) {
        throw 'Stack membership contains missing or unexpected resources.'
    }
}

$baselineConnection = "Host=$server.postgres.database.azure.com;Database=products_preview;Username=$env:APP_NAME-preview;SSL Mode=VerifyFull"
$branchConnection = $baselineConnection.Replace('Database=products_preview;', "Database=$db;")

if ($Recover) {
    if ($Phase -ne 'Dispose') { throw 'Recovery can only restore and dispose a rehearsal.' }
    New-Item -ItemType Directory -Path $Directory -Force | Out-Null
    Invoke-Azure storage blob download @blobArgs --name "$runName/state.json" --file $statePath --output none
    Invoke-Azure storage blob download @blobArgs --name "$runName/recovery.zip" --file $backup --output none
}

if ($Phase -eq 'Deploy') {
    Assert-Draft
    if (Get-RehearsalStack) { throw 'The rehearsal stack name is already in use.' }
    $resolved = Invoke-Azure rest --method get --url "https://management.azure.com${slot}?api-version=2024-11-01" |
        ConvertFrom-Json
    if ($resolved.id -ine $slot -or $resolved.properties.defaultHostName -cne "$env:APP_NAME-preview.azurewebsites.net" -or
        (Get-SlotSetting $connectionSetting) -cne $baselineConnection) { throw 'Unexpected Azure slot or existing database binding.' }
    $databaseServer = Invoke-Azure postgres flexible-server show @appGroupArgs --name $server --output json | ConvertFrom-Json
    if ($databaseServer.network.publicNetworkAccess -ne 'Disabled') { throw 'The rehearsal requires private dev PostgreSQL.' }

    $bundle = Join-Path $Directory 'products.zip'
    $baselineSql = Join-Path $Directory 'baseline.sql'
    $candidateSql = Join-Path $Directory 'candidate.sql'
    foreach ($asset in @{
        'products.zip' = $env:PACKAGE_DIGEST
        'baseline.sql' = $env:BASELINE_DIGEST
        'candidate.sql' = $env:CANDIDATE_DIGEST
    }.GetEnumerator()) {
        if ($asset.Value -cnotmatch '^[a-f0-9]{64}$' -or
            (Get-FileHash -LiteralPath (Join-Path $Directory $asset.Key)).Hash -ine $asset.Value) {
            throw "Verified package or SQL digest mismatch for $($asset.Key)."
        }
    }

    $baselineCommit = Get-SlotCommit
    $baselineProbe = Get-SlotSetting $probeSetting
    if ($baselineProbe -cnotmatch '^[a-f0-9]{64}$') { throw 'The existing preview probe digest is invalid.' }
    $probeKey = [Convert]::ToHexStringLower([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    Write-Output "::add-mask::$probeKey"
    $probeDigest = [Convert]::ToHexStringLower([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($probeKey)))
    $container = Invoke-Azure storage container show --account-name $env:RECOVERY_ACCOUNT --name $env:RECOVERY_CONTAINER `
        --auth-mode login --output json | ConvertFrom-Json
    if ($container.properties.publicAccess -or $container.publicAccess) { throw 'The preview backup container must be private.' }
    $outstanding = Invoke-Azure storage blob list @blobArgs --query '[].name' --output json | ConvertFrom-Json
    if (@($outstanding | Where-Object { $_ -cmatch '^pr-\d+-\d+-\d+/state\.json$' }).Count) {
        throw 'A previous migration rehearsal still has recovery state. Complete recovery before starting another run.'
    }
    $token = Invoke-Azure account get-access-token --subscription $env:AZURE_SUBSCRIPTION --query accessToken --output tsv
    try {
        Invoke-WebRequest -Uri "https://$env:APP_NAME-preview.scm.azurewebsites.net/api/zip/site/wwwroot/" -OutFile $backup `
            -Headers @{ Authorization = "Bearer $token" } -MaximumRedirection 0 -TimeoutSec 90
    } finally { Remove-Variable token }
    $archive = [IO.Compression.ZipFile]::OpenRead($backup)
    try {
        if (!$archive.GetEntry('Products.Api.dll') -or !$archive.GetEntry('Products.Api.runtimeconfig.json')) {
            throw 'The recovery ZIP does not contain a published Products API at its root.'
        }
    } finally { $archive.Dispose() }
    if ((Get-SlotCommit) -cne $baselineCommit) { throw 'The slot changed while capturing its recovery package.' }

    $cases = ConvertFrom-Json -InputObject $env:PREVIEW_CASES
    $fixtureId = 0
    $deletions = foreach ($case in $cases) {
        $fixtureId++
        $version = 1
        foreach ($step in $case.steps) {
            if ($step.status -ge 200 -and $step.status -lt 300) {
                if ($step.action -ceq 'update') { $version++ }
                if ($step.action -ceq 'delete') { @{ id = $fixtureId; version = $version } }
            }
        }
    }
    $parameters = @{
        runName = $runName
        serverName = $server
        appResourceGroupName = $env:AZURE_GROUP
        subnetId = "$appScope/providers/Microsoft.Network/virtualNetworks/vnet-products-dev/subnets/database-bootstrap"
        bootstrapIdentityName = 'id-products-bootstrap-dev'
        previewRole = "$env:APP_NAME-preview"
        baselineSql = [Convert]::ToBase64String([IO.File]::ReadAllBytes($baselineSql))
        candidateSql = [Convert]::ToBase64String([IO.File]::ReadAllBytes($candidateSql))
        expectedDeletes = if ($null -eq $deletions) { '[]' } else { ConvertTo-Json -InputObject @($deletions) -Compress }
        location = $databaseServer.location
    }
    $parameterPath = Join-Path $Directory 'rehearsal.parameters.json'
    @{
        '$schema' = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'
        contentVersion = '1.0.0.0'
        parameters = @{} + $parameters
    } | ForEach-Object {
        foreach ($name in $parameters.Keys) { $_.parameters[$name] = @{ value = $parameters[$name] } }
        $_
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $parameterPath

    Import-Module (Join-Path $PSScriptRoot '../azure-stack-tool/scripts/AzureStackTool.psm1') -Force
    $stackInputs = @{
        Scope = 'group'; Subscription = $env:AZURE_SUBSCRIPTION; ResourceGroup = $env:REHEARSAL_GROUP
        StackName = $stack; TemplateFile = (Join-Path $PSScriptRoot 'rehearsal/main.bicep')
        ParameterFile = $parameterPath; ActionOnUnmanage = 'deleteResources'; OutputDirectory = (Join-Path $Directory 'stack')
    }
    $plan = Invoke-StackWorkflow @stackInputs -WhatIfOnly
    if ($plan.ExitCode -ne 0 -or @($plan.Plan).Count -ne $expected.Count -or
        @($plan.Plan | Where-Object { $_.PlannedAction -ne 'Create' -or $_.ResourceId -notin $expected }).Count) {
        throw 'The stack preview must create exactly the four run-owned resources.'
    }
    @{
        stack = $stack; head = $env:HEAD; base = $env:BASE; baselineCommit = $baselineCommit
        backupDigest = (Get-FileHash -LiteralPath $backup).Hash
        baselineProbe = $baselineProbe; probeDigest = $probeDigest
        planHash = $plan.PlanHash.ToLowerInvariant(); slotTouched = $false; slotRestored = $false
    } | ConvertTo-Json | Set-Content -LiteralPath $statePath
    Assert-Draft
    Invoke-Azure storage blob upload @blobArgs --name "$runName/recovery.zip" --file $backup --overwrite false --output none
    Save-RecoveryState
    $deployment = Invoke-StackWorkflow @stackInputs -ApprovedPlanHash $plan.PlanHash -AllowUnmanage
    if ($deployment.ExitCode -ne 0) { throw 'The run-owned rehearsal stack did not reconcile.' }
    Assert-StackResources (Get-RehearsalStack) -Complete
    Wait-Helper $access 'REHEARSAL_ACCESS_READY'
    Wait-Helper $migration 'REHEARSAL_MIGRATION_READY'

    Assert-Draft
    if ((Get-SlotCommit) -cne $baselineCommit -or (Get-SlotSetting $connectionSetting) -cne $baselineConnection -or
        (Get-SlotSetting $probeSetting) -cne $baselineProbe) {
        throw 'The preview slot changed before deployment.'
    }
    $state = Get-Content -Raw -LiteralPath $statePath | ConvertFrom-Json -AsHashtable
    $state.slotTouched = $true
    $state | ConvertTo-Json | Set-Content -LiteralPath $statePath
    Save-RecoveryState
    Set-PreviewSettings $branchConnection $probeDigest
    Publish-Preview $bundle
    Wait-SlotCommit $env:HEAD
    New-Item -ItemType File -Path $probeFile | Out-Null
    if ($IsLinux) { [IO.File]::SetUnixFileMode($probeFile, 'UserRead,UserWrite') }
    Set-Content -LiteralPath $probeFile -Value $probeKey -NoNewline
    "endpoint=$endpoint" >> $env:GITHUB_OUTPUT
    return
}

if (!(Test-Path -LiteralPath $statePath -PathType Leaf)) {
    if ($Phase -eq 'Dispose') { return }
    throw 'Missing rehearsal state.'
}
$state = Get-Content -Raw -LiteralPath $statePath | ConvertFrom-Json -AsHashtable
if ($state.stack -cne $stack -or $state.head -cne $env:HEAD -or $state.base -cne $env:BASE) {
    throw 'The rehearsal state does not belong to this workflow attempt.'
}

if ($Phase -eq 'VerifyDatabase') {
    Assert-Draft
    if (!$state.slotTouched -or (Get-SlotSetting $connectionSetting) -cne $branchConnection -or
        (Get-SlotSetting $probeSetting) -cne $state.probeDigest -or (Get-SlotCommit) -cne $env:HEAD) {
        throw 'The verified candidate is not on its isolated database.'
    }
    Invoke-HelperCheck $migration '/tmp/rehearsal-verify' 'REHEARSAL_DATABASE_VERIFIED'
    New-Item -ItemType File -Path $storageCheck -Force | Out-Null
    return
}

if (Test-Path -LiteralPath $probeFile -PathType Leaf) { Remove-Item -LiteralPath $probeFile }

if ($state.slotTouched -and !$state.slotRestored) {
    if ((Get-FileHash -LiteralPath $backup).Hash -cne $state.backupDigest) {
        throw 'Recovery ZIP changed. Retaining the temporary database.'
    }
    $setting = Get-SlotSetting $connectionSetting
    if ($setting -cne $branchConnection -and $setting -cne $baselineConnection) {
        throw 'The slot database binding changed unexpectedly. Retaining the temporary database.'
    }
    if ($state.baselineProbe -cnotmatch '^[a-f0-9]{64}$' -or $state.probeDigest -cnotmatch '^[a-f0-9]{64}$' -or
        (Get-SlotSetting $probeSetting) -cnotin @($state.baselineProbe, $state.probeDigest)) {
        throw 'The slot probe digest changed unexpectedly. Retaining the temporary database.'
    }
    if ($Recover -and $setting -ceq $baselineConnection -and
        (Get-SlotCommit -VersionOnly) -cnotin @($state.baselineCommit, $state.head)) {
        throw 'A newer build is running in the preview slot.'
    }
    Publish-Preview $backup
    # Keep the draft package away from the persistent preview database even when redeploy restarts the slot.
    Wait-SlotCommit $state.baselineCommit -VersionOnly
    Set-PreviewSettings $baselineConnection $state.baselineProbe
    Wait-SlotCommit $state.baselineCommit
    if ((Get-SlotSetting $connectionSetting) -cne $baselineConnection -or (Get-SlotSetting $probeSetting) -cne $state.baselineProbe) {
        throw 'The original preview settings did not recover.'
    }
    $state.slotRestored = $true
    $state | ConvertTo-Json | Set-Content -LiteralPath $statePath
    Save-RecoveryState
} else {
    if ((Get-SlotSetting $connectionSetting) -cne $baselineConnection) { throw 'The preview slot does not have its ordinary database binding.' }
    [void](Get-SlotCommit)
}
New-Item -ItemType File -Path $restorationCheck -Force | Out-Null

$current = Get-RehearsalStack
if ($current) {
    Assert-StackResources $current
    $resources = @($current.resources ?? $current.properties.resources)
    if ($expected[2] -in $resources.id) {
        Start-CleanupHelper
        Invoke-HelperCheck $access '/tmp/rehearsal-cleanup' 'REHEARSAL_ROLES_REMOVED'
    } elseif ($expected[0] -in $resources.id -and $expected[1] -in $resources.id) {
        throw 'Unable to verify PostgreSQL role cleanup. Retaining the rehearsal stack for recovery.'
    }
    Invoke-Azure stack group delete @groupArgs --name $stack --action-on-unmanage deleteResources --yes --output none
}
$databases = Invoke-Azure postgres flexible-server db list @appGroupArgs --server-name $server --output json | ConvertFrom-Json
$remaining = Invoke-Azure resource list @groupArgs --output json | ConvertFrom-Json
if ((Get-RehearsalStack) -or $db -in $databases.name -or @($remaining | Where-Object id -In $expected).Count) {
    throw 'Some rehearsal resources remain after stack cleanup.'
}
Invoke-Azure storage blob delete-batch --account-name $env:RECOVERY_ACCOUNT --source $env:RECOVERY_CONTAINER `
    --auth-mode login --pattern "$runName/*" --output none
New-Item -ItemType File -Path $disposalCheck -Force | Out-Null
