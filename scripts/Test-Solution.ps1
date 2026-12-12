#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Checkout = (Split-Path -Parent $PSScriptRoot),
    [Parameter(Mandatory)][string]$ResultsDirectory,
    [switch]$NoBuild,
    [switch]$Coverage,
    [string]$GitHubOutput
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if ($GitHubOutput) { $GitHubOutput = [IO.Path]::GetFullPath($GitHubOutput) }
$results = (New-Item -ItemType Directory -Force -Path $ResultsDirectory).FullName
$api = 'Products.Api.Tests/Products.Api.Tests.csproj'
$architecture = 'Products.Architecture.Tests/Products.Architecture.Tests.csproj'
$required = @{ $api = 'api.trx'; $architecture = 'architecture.trx' }
$solution = [xml](Get-Content -LiteralPath (Join-Path $Checkout 'Products.slnx') -Raw)
$projects = @($solution.SelectNodes('//Project[@Path]') | ForEach-Object {
    $_.GetAttribute('Path').Replace('\', '/')
} | Where-Object { $_.EndsWith('.Tests.csproj', [StringComparison]::Ordinal) })
foreach ($path in $required.Keys) {
    if ($path -cnotin $projects) { throw "Required test project missing from the solution: $path" }
}
$reports = foreach ($project in $projects) {
    if ($required.ContainsKey($project)) { $required[$project] }
    else { [IO.Path]::GetFileNameWithoutExtension($project) + '.trx' }
}
if (@($reports | Sort-Object -Unique).Count -ne $projects.Count) {
    throw 'Solution test projects must have distinct TRX report names.'
}
$failed = $false
Push-Location -LiteralPath $Checkout
try {
    for ($index = 0; $index -lt $projects.Count; $index++) {
        $project = $projects[$index]
        $report = Join-Path $results $reports[$index]
        if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report }
        $arguments = @('test', $project, '--configuration', 'Release', '--logger',
            "trx;LogFileName=$($reports[$index])", '--results-directory', $results)
        if ($NoBuild) { $arguments += '--no-build' }
        if ($Coverage -and $project -ceq $api) {
            $arguments += @('--settings', 'Products.Api.Tests/coverage.runsettings', '--collect', 'XPlat Code Coverage')
        }
        & dotnet @arguments
        $passed = $false
        if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $report -PathType Leaf)) {
            try {
                $trx = [xml](Get-Content -LiteralPath $report -Raw)
                $counters = $trx.SelectSingleNode('/*[local-name()="TestRun"]/*[local-name()="ResultSummary"]/*[local-name()="Counters"]')
                $passed = $null -ne $counters -and [int]$counters.GetAttribute('executed') -gt 0
            } catch {
                Write-Warning "Could not read the native TRX report for $project."
            }
        }
        if ($project -ceq $api -and $GitHubOutput) {
            $outcome = if ($passed) { 'success' } else { 'failure' }
            Add-Content -LiteralPath $GitHubOutput -Value "api-result=$outcome" -Encoding utf8
        }
        if (!$passed) {
            Write-Warning "$project failed or did not produce a TRX with executed tests."
            $failed = $true
        }
    }
} finally {
    Pop-Location
}
if ($failed) { exit 1 }
