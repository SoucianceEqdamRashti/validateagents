#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][long]$RepositoryId,
    [Parameter(Mandatory)][long]$CurrentRun,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$Head,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$Base,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$Candidate,
    [Parameter(Mandatory)][string]$Scratch
)

$ErrorActionPreference = 'Stop'
function Get-GitHubData([string]$Route) {
    $json = & gh api "repos/$Repository/$Route"
    if ($LASTEXITCODE) { throw 'GitHub Actions evidence is unavailable.' }
    $json | ConvertFrom-Json
}

$runs = (Get-GitHubData "actions/workflows/ci.yml/runs?event=pull_request&head_sha=$Head&per_page=6").workflow_runs
foreach ($run in $runs) {
    if ($run.id -ge $CurrentRun -or $run.run_attempt -ne 1 -or $run.head_sha -cne $Head -or
        $run.event -cne 'pull_request' -or $run.path -cne '.github/workflows/ci.yml' -or
        $run.repository.id -ne $RepositoryId -or $run.head_repository.id -ne $RepositoryId -or
        $run.status -cne 'completed' -or $run.conclusion -cne 'failure') { continue }

    $jobs = (Get-GitHubData "actions/runs/$($run.id)/attempts/1/jobs?per_page=30").jobs
    $build = @($jobs | Where-Object name -CEQ 'Fast API checks')
    $docker = @($jobs | Where-Object name -CEQ 'container-verification / Verify the API and PostgreSQL in containers')
    $gate = @($jobs | Where-Object name -CEQ 'Build and test the API')
    if ($build.Count -ne 1 -or $build[0].conclusion -cne 'success' -or
        $docker.Count -ne 1 -or $docker[0].conclusion -cne 'success' -or
        $gate.Count -ne 1 -or $gate[0].conclusion -cne 'failure') { continue }
    $failures = @($gate[0].steps | Where-Object conclusion -CEQ 'failure')
    if ($failures.Count -ne 1 -or $failures[0].name -cne 'Defer merge qualification for drafts') { continue }

    $inventory = (Get-GitHubData "actions/runs/$($run.id)/artifacts?per_page=30").artifacts
    $package = @($inventory | Where-Object name -CEQ 'products-candidate-package-1')
    $proof = @($inventory | Where-Object name -CEQ 'products-container-attestation-1')
    if ($package.Count -ne 1 -or $proof.Count -ne 1 -or $package[0].expired -or $proof[0].expired -or
        $package[0].workflow_run.id -ne $run.id -or $proof[0].workflow_run.id -ne $run.id) { continue }

    $path = Join-Path $Scratch ([string]$run.id)
    & gh run download $run.id --repo $Repository --name $package[0].name --name $proof[0].name --dir $path | Out-Null
    if ($LASTEXITCODE) { continue }

    try {
        $manifestPath = Join-Path $path 'products-candidate-package-1/manifest.json'
        $proofPath = Join-Path $path 'products-container-attestation-1/container-attestation.json'
        $zip = Join-Path $path 'products-candidate-package-1/products.zip'
        $sql = Join-Path $path 'products-candidate-package-1/candidate.sql'
        $digest = & "$PSScriptRoot/../infra/Test-ContainerAttestation.ps1" -Path $proofPath -Commit $Candidate -CiRunId $run.id `
            -TriggerAttempt 1 -PackageArtifactId $package[0].id -PackageAttempt 1 -ContainerAttempt 1
        $manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
        $attestation = Get-Content -Raw -LiteralPath $proofPath | ConvertFrom-Json
        if ($attestation.baseCommit -cne $Base -or $manifest.commit -cne $Candidate -or
            $manifest.ciRunId -cne [string]$run.id -or $manifest.ciRunAttempt -cne '1' -or
            $manifest.packageSha256 -cne $digest -or $attestation.candidateSqlSha256 -cne $manifest.candidateSqlSha256 -or
            (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant() -cne $digest -or
            (Get-FileHash -LiteralPath $sql -Algorithm SHA256).Hash.ToLowerInvariant() -cne $manifest.candidateSqlSha256) { continue }

        return @{ RunId = $run.id; PackageId = $package[0].id; Digest = $digest }
    } catch {
        Write-Warning 'Prior draft evidence could not be verified. Fresh checks will run if no exact evidence is available.'
    }
}
