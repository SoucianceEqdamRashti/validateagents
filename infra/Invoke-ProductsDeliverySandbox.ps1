#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][int]$PullRequest,
    [Parameter(Mandatory)][guid]$Subscription,
    [ValidateSet('swedencentral', 'northeurope', 'westeurope')][string]$StartRegion = 'swedencentral'
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/ProductsSandboxCapacity.ps1"

function Invoke-Azure([string[]]$Arguments) {
    $result = az @Arguments --subscription $Subscription --only-show-errors --output json
    if ($LASTEXITCODE) { throw "Azure command failed: $($Arguments[0..1] -join ' ')." }
    if ($result) { $result -join "`n" | ConvertFrom-Json }
}

function Invoke-GitHub([string[]]$Arguments) {
    $result = gh @Arguments
    if ($LASTEXITCODE) { throw "GitHub command failed: $($Arguments[0..1] -join ' ')." }
    if ($result) { $result -join "`n" | ConvertFrom-Json }
}

$group = 'rg-products-delivery-sandbox'
$environment = 'azure-products-delivery-sandbox'
$stackName = 'products-delivery-sandbox'
$scope = "/subscriptions/$Subscription/resourceGroups/$group"
$environmentEndpoint = "repos/$Repository/environments/$environment"
$lockRef = 'tags/products-delivery-sandbox-lock'
$identityName = 'id-products-delivery-canary'
$prEndpoint = "repos/$Repository/pulls/$PullRequest"
$pr = Invoke-GitHub @('api', $prEndpoint)
$head = $pr.head.sha
$base = $pr.base.sha
$branch = $pr.head.ref
$repo = Invoke-GitHub @('api', "repos/$Repository")

function Assert-Draft {
    $current = Invoke-GitHub @('api', $prEndpoint)
    $main = Invoke-GitHub @('api', "repos/$Repository/git/ref/heads/main")
    if ($current.state -cne 'open' -or !$current.draft -or $branch -ceq 'main' -or
        $current.head.repo.full_name -ne $repo.full_name -or $current.head.ref -cne $branch -or
        $current.head.sha -cne $head -or $current.base.repo.full_name -ne $repo.full_name -or
        $current.base.ref -cne 'main' -or $current.base.sha -cne $base -or $main.object.sha -cne $base) {
        throw 'The rehearsal requires an unchanged same-repository draft against current main.'
    }
}

function Get-Dispatches {
    Invoke-GitHub @('run', 'list', '-R', $Repository, '--workflow', 'ci.yml', '--branch', $branch,
        '--event', 'workflow_dispatch', '--limit', '30', '--json', 'databaseId,headSha,status,conclusion,url')
}

function Get-PilotGroup {
    $resource = Invoke-Azure @('group', 'show', '--name', $group)
    if ($resource.id -ine $scope -or $resource.tags.Purpose -cne 'ProductsDeliveryCanary' -or $resource.tags.CanaryPilot -cne $pilot) {
        throw 'The Azure resource group does not belong to this pilot.'
    }
    $resource
}

function Assert-BranchPolicy {
    $policy = Invoke-GitHub @('api', "$environmentEndpoint/deployment-branch-policies")
    if ($policy.total_count -ne 1 -or $policy.branch_policies[0].name -cne $branch -or
        $policy.branch_policies[0].type -ne 'branch') { throw 'Unexpected sandbox deployment branch policy.' }
}

function Get-FailedDeploymentOperations([string]$Deployment) {
    Invoke-Azure @('deployment', 'operation', 'group', 'list', '--resource-group', $group, '--name', $Deployment) |
        Where-Object { $_.properties.provisioningState -eq 'Failed' }
}

function Test-RegionalCapacityFailure {
    $stack = Invoke-Azure @('stack', 'group', 'show', '--resource-group', $group, '--name', $stackName)
    if ($stack.provisioningState -ne 'Failed' -or $stack.deploymentId -inotlike "$scope/providers/Microsoft.Resources/deployments/$stackName-*") {
        return $false
    }
    $failed = @(Get-FailedDeploymentOperations ($stack.deploymentId -split '/')[-1])
    if (!$failed.Count) { return $false }
    foreach ($operation in $failed) {
        $target = $operation.properties.targetResource
        $name = $target.resourceName
        if ($name -cnotin @('products-plan', 'products-postgres') -or
            $target.id -ine "$scope/providers/Microsoft.Resources/deployments/$name") { return $false }
        $deployment = Invoke-Azure @('deployment', 'group', 'show', '--resource-group', $group, '--name', $name)
        if ($deployment.properties.provisioningState -ne 'Failed' -or
            !(Test-ProductsSandboxCapacityFailure $name $deployment.properties.error)) { return $false }
    }
    return $true
}

function Assert-ReleaseReport([long]$RunId) {
    $parent = [IO.Path]::GetTempPath()
    $scratch = Join-Path $parent ('products-sandbox-evidence-' + [guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $scratch
    try {
        gh run download $RunId -R $Repository -n products-release-test-results -D $scratch
        if ($LASTEXITCODE) { throw 'Could not download the exact release report.' }
        $report = Get-Content -LiteralPath (Join-Path $scratch 'live-checks.json') -Raw | ConvertFrom-Json
        if ($report.expectedCommit -cne $head -or $report.canaryBaseSha -cne $base -or
            $report.canaryDraft -ne $PullRequest -or $report.ciRunId -ne $RunId -or $report.ciTriggerAttempt -ne 1 -or
            $report.ciArtifactAttempt -ne 1 -or $report.ciArtifactId -cnotmatch '^[0-9]+$' -or
            $report.packageSha256 -cnotmatch '^[a-f0-9]{64}$' -or !$report.apiReadyAt) {
            throw 'The release report does not bind package and readiness to the admitted draft.'
        }
        foreach ($check in 'verifyCiPackage', 'stackReconciliation', 'databaseBootstrap', 'publishAndReadiness',
            'verifyPublishedCommit', 'canaryAnonymousAccess') {
            if ($report.$check -cne 'success') { throw "The release report did not verify $check." }
        }
        $package = Invoke-GitHub @('api', "repos/$Repository/actions/artifacts/$($report.ciArtifactId)")
        if ($package.workflow_run.id -ne $RunId -or $package.workflow_run.head_sha -cne $head -or
            $package.name -cne 'products-live-package-1') { throw 'The GitHub package does not match the report.' }
        $uri = [Uri]$report.endpoint
        if ($uri.Scheme -cne 'https' -or $uri.Host -cnotmatch '^app-products-test-[a-z0-9-]+\.azurewebsites\.net$') {
            throw 'The report does not identify a sandbox endpoint.'
        }
        $health = Invoke-RestMethod -Uri "$($report.endpoint)/health" -MaximumRedirection 0 -TimeoutSec 15
        $version = Invoke-RestMethod -Uri "$($report.endpoint)/version" -MaximumRedirection 0 -TimeoutSec 15
        if ($health -cne 'Healthy' -or $version.commitSha -cne $head) { throw 'Sandbox health or API revision did not verify.' }
    } finally {
        $target = (Resolve-Path -LiteralPath $scratch).Path
        if ([IO.Path]::GetDirectoryName($target) -ieq (Get-Item -LiteralPath $parent).FullName.TrimEnd('/','\') -and
            [IO.Path]::GetFileName($target) -cmatch '^products-sandbox-evidence-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $target -Recurse
        }
    }
}

Assert-Draft
$required = @(Invoke-GitHub @('pr', 'checks', "$PullRequest", '-R', $Repository, '--required', '--json', 'name,state'))
if (!$required.Count -or @($required | Where-Object state -ne 'SUCCESS').Count) { throw 'Required PR checks must pass.' }
$ci = @(Invoke-GitHub @('run', 'list', '-R', $Repository, '--workflow', 'ci.yml', '--branch', $branch,
    '--event', 'pull_request', '--limit', '30', '--json', 'headSha,conclusion') | Where-Object headSha -CEQ $head)
if ($ci.Count -ne 1 -or $ci[0].conclusion -cne 'success') { throw 'Exact-head Main CI must pass.' }
$pilot = [guid]::NewGuid().ToString('N').Substring(0, 12)
$deadline = [DateTimeOffset]::UtcNow.AddHours(3)
$secureKey = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).ToLowerInvariant()
$digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($secureKey))).ToLowerInvariant()
$regions = @(Get-ProductsSandboxRegions $StartRegion)
$environmentOwned = $false
$groupOwned = $false
gh api --method POST "repos/$Repository/git/refs" -f "ref=refs/$lockRef" -f "sha=$head" --silent
if ($LASTEXITCODE) { throw 'Could not acquire the repository-wide sandbox lock. Check for an active rehearsal.' }
try {
    if ((Invoke-Azure @('group', 'exists', '--name', $group)) -or
        $environment -in (Invoke-GitHub @('api', '--paginate', '--slurp', "repos/$Repository/environments?per_page=100")).environments.name) {
        throw 'The sandbox must be absent before starting a regional rehearsal.'
    }
    $environmentOwned = $true
    @{ deployment_branch_policy = @{ protected_branches = $false; custom_branch_policies = $true } } |
        ConvertTo-Json -Compress | gh api --method PUT $environmentEndpoint --input - --silent
    if ($LASTEXITCODE) { throw 'Could not create the sandbox environment.' }
    gh api --method POST "$environmentEndpoint/deployment-branch-policies" -f "name=$branch" -f type=branch --silent
    if ($LASTEXITCODE) { throw 'Could not restrict the sandbox environment.' }
    Assert-BranchPolicy
    $secureKey | gh secret set PRODUCTS_TELEMETRY_API_KEY -R $Repository --env $environment
    if ($LASTEXITCODE) { throw 'Could not set the sandbox probe credential.' }
    $secureKey = $null

    foreach ($region in $regions) {
        Assert-Draft
        if ([DateTimeOffset]::UtcNow -ge $deadline -or @(Get-Dispatches | Where-Object status -ne 'completed').Count -or
            (Invoke-Azure @('group', 'exists', '--name', $group))) { throw 'Sandbox admission failed.' }
        Write-Host "Pilot $pilot in $region for $head against $base. Deadline $($deadline.ToString('o'))."
        $groupOwned = $true
        $null = Invoke-Azure @('group', 'create', '--name', $group, '--location', $region,
            '--tags', 'Purpose=ProductsDeliveryCanary', "CanaryPilot=$pilot")
        $dispatchUnconfirmed = $false
        try {
            if ((Get-PilotGroup).location -cne $region) { throw 'The sandbox was created in an unexpected region.' }
            $identityInputs = @('--resource-group', $group, '--name', 'products-delivery-access', '--template-file',
                "$PSScriptRoot/github-oidc/main.bicep", '--parameters', "identityName=$identityName", "githubOwner=$($repo.owner.login)",
                "githubOwnerId=$($repo.owner.id)", "githubRepository=$($repo.name)", "githubRepositoryId=$($repo.id)", "githubEnvironment=$environment")
            $preview = Invoke-Azure (@('deployment', 'group', 'what-if', '--no-pretty-print', '--result-format', 'ResourceIdOnly') + $identityInputs)
            $previewBody = $preview.properties ?? $preview
            $changes = @($previewBody.changes | Where-Object { $null -ne $_ })
            $identityId = "$scope/providers/Microsoft.ManagedIdentity/userAssignedIdentities/$identityName"
            $roleChanges = @($changes | Where-Object resourceId -Like "$scope/providers/Microsoft.Authorization/roleAssignments/*")
            if (($preview.status ?? $previewBody.provisioningState) -ne 'Succeeded' -or $preview.error -or
                $previewBody.diagnostics.Count -or $identityId -notin $changes.resourceId -or
                "$identityId/federatedIdentityCredentials/github-release" -notin $changes.resourceId -or $roleChanges.Count -ne 2 -or
                @($changes | Where-Object { $_.changeType -notin 'Create', 'Deploy', 'NoChange' -or
                    $_.resourceId -inotlike "$scope/*" }).Count) { throw 'The identity preview is incomplete or outside the sandbox.' }
            $deployment = Invoke-Azure (@('deployment', 'group', 'create') + $identityInputs)
            $outputs = $deployment.properties.outputs
            if ($deployment.properties.provisioningState -ne 'Succeeded' -or $outputs.subscriptionId.value -ine $Subscription -or
                !$outputs.clientId.value -or !$outputs.tenantId.value) { throw 'The scoped identity deployment did not verify.' }
            $variables = @{
                AZURE_CLIENT_ID = $outputs.clientId.value; AZURE_TENANT_ID = $outputs.tenantId.value; AZURE_SUBSCRIPTION_ID = "$Subscription"
                AZURE_RESOURCE_GROUP = $group; AZURE_STACK_NAME = $stackName; PRODUCTS_ENVIRONMENT = 'test'
                PRODUCTS_OWNER = 'Products'; PRODUCTS_COST_CENTER = 'delivery-canary'; PRODUCTS_API_KEY_HASHES = (ConvertTo-Json -InputObject @($digest) -Compress)
            }
            foreach ($variable in $variables.GetEnumerator()) {
                gh variable set $variable.Key -R $Repository --env $environment --body $variable.Value
                if ($LASTEXITCODE) { throw "Could not set sandbox variable $($variable.Key)." }
            }
            Assert-BranchPolicy
            Assert-Draft
            $dispatchUnconfirmed = $true
            $dispatch = gh workflow run ci.yml -R $Repository --ref $branch -f "canary_pr=$PullRequest"
            if ($LASTEXITCODE) { throw 'Could not dispatch the sandbox workflow.' }
            $pattern = '^https://github\.com/' + [regex]::Escape($repo.full_name) + '/actions/runs/(?<id>[0-9]+)$'
            $runUrl = ($dispatch -join "`n").Trim()
            if ($runUrl -notmatch $pattern) { throw 'GitHub did not return the exact canary dispatch URL.' }
            $runId = [long]$Matches.id
            Write-Host "Verifying $runUrl in $region."
            do {
                Start-Sleep -Seconds 30
                $result = Invoke-GitHub @('api', "repos/$Repository/actions/runs/$runId")
            } until ($result.status -eq 'completed' -or [DateTimeOffset]::UtcNow -ge $deadline)
            if ($result.status -ne 'completed' -or $result.head_sha -cne $head -or $result.run_attempt -ne 1 -or
                $result.event -cne 'workflow_dispatch' -or $result.path -cne '.github/workflows/ci.yml') {
                throw 'Canary completion could not be verified at the exact revision and attempt.'
            }
            $dispatchUnconfirmed = $false
            $jobs = Invoke-GitHub @('api', "repos/$Repository/actions/runs/$runId/attempts/1/jobs")
            $release = @($jobs.jobs | Where-Object name -like '*/ release')
            if ($result.conclusion -eq 'success') {
                $telemetry = @($jobs.jobs | Where-Object name -like '*/ Verify live workbook telemetry')
                if ($release.Count -ne 1 -or $release[0].conclusion -ne 'success' -or
                    $telemetry.Count -ne 1 -or $telemetry[0].conclusion -ne 'success') { throw 'Release and workbook success did not verify.' }
                Assert-ReleaseReport $runId
                Assert-Draft
                [pscustomobject]@{ Region = $region; Run = $runUrl; Head = $head; Base = $base }
                return
            }
            $stackStep = @($release.steps | Where-Object name -eq 'Check and reconcile the Azure application stack')
            if ($result.conclusion -ne 'failure' -or $release.Count -ne 1 -or $stackStep.Count -ne 1 -or
                $stackStep[0].conclusion -ne 'failure' -or !(Test-RegionalCapacityFailure)) {
                throw "The canary did not pass with evidence for regional capacity fallback. See $runUrl."
            }
            Write-Host "Azure reported qualifying App Service or PostgreSQL capacity failure in $region."
        } finally {
            if ($dispatchUnconfirmed -or @(Get-Dispatches | Where-Object status -ne 'completed').Count) {
                throw "Sandbox $pilot still has an unresolved or active canary. Verify it before cleanup."
            }
            $null = Get-PilotGroup
            Invoke-Azure @('group', 'delete', '--name', $group, '--yes') | Out-Null
            if (Invoke-Azure @('group', 'exists', '--name', $group)) { throw "Azure sandbox $pilot is still present." }
            $groupOwned = $false
        }
    }
    throw 'Regional capacity was unavailable in all eligible sandbox regions.'
} finally {
    if ($environmentOwned -and !(Invoke-Azure @('group', 'exists', '--name', $group))) {
        Assert-BranchPolicy
        gh api --method DELETE $environmentEndpoint --silent
        if ($LASTEXITCODE) { throw 'Could not remove the temporary GitHub environment.' }
        $remaining = Invoke-GitHub @('api', '--paginate', '--slurp', "repos/$Repository/environments?per_page=100")
        if ($environment -in $remaining.environments.name) { throw 'The temporary GitHub environment still exists.' }
        $environmentOwned = $false
        Write-Host "Verified removal of Azure sandbox $pilot and its GitHub environment."
    }
    if (!$groupOwned -and !$environmentOwned) {
        $lock = Invoke-GitHub @('api', "repos/$Repository/git/ref/$lockRef")
        if ($lock.object.sha -cne $head) { throw 'The sandbox lock changed while this pilot was active.' }
        gh api --method DELETE "repos/$Repository/git/refs/$lockRef" --silent
        if ($LASTEXITCODE) { throw 'Could not remove the sandbox lock.' }
    }
}
