#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$SkillsRoot,
    [string]$ProjectRoot = (Resolve-Path "$PSScriptRoot/../../../..").Path,
    [string]$Plan = "$PSScriptRoot/test-plan.json"
)

$ErrorActionPreference = 'Stop'
$governance = Join-Path $SkillsRoot 'verification-governance/scripts'
$design = Join-Path $SkillsRoot 'model-based-test-design'
$schemas = Join-Path $design 'schemas'
$raw = Get-Content -LiteralPath $Plan -Raw
$record = ConvertFrom-Json -InputObject $raw -AsHashtable
if (-not (Test-Json -Json $raw -SchemaFile "$schemas/test-plan.schema.json")) {
    throw 'The design plan does not satisfy the installed schema.'
}
foreach ($item in $record.obligations) {
    $json = ConvertTo-Json -InputObject $item.record -Depth 20
    if (-not (Test-Json -Json $json -SchemaFile "$schemas/$($item.kind).schema.json")) {
        throw "The obligation $($item.record.id) does not satisfy its installed schema."
    }
}

& "$governance/Test-FeatureContext.ps1" -ProjectRoot $ProjectRoot -RequirementsPath $record.requirementsPath -Inputs $record.inputs
foreach ($relative in $record.inputs.Keys) {
    $file = Join-Path $ProjectRoot $relative
    if ((Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant() -cne $record.inputs[$relative]) {
        throw "Stale plan input $relative"
    }
}

try {
    & "$design/scripts/Measure-TestDesign.ps1" -ProjectRoot $ProjectRoot -Plan $Plan
    return
}
catch {
    $failure = $_
    $diagnostic = & { . "$governance/Common.ps1"; Get-GovernanceDiagnostic $failure }
    if (!$diagnostic -or $diagnostic.code -cnotin @('POLICY_VERSION_UNSUPPORTED', 'POLICY_REQUIRED_SECTION_MISSING', 'POLICY_APPROVAL_REQUIRED')) {
        throw
    }
    $policyBlocker = $diagnostic.code
}

# These counts disclose design progress while the aggregate gate remains blocked.
# The shared combinatorial implementation calculates the denominator independently of the selected assignments.
. "$design/scripts/Combinations.ps1"
Import-Module powershell-yaml
$policyPath = Join-Path $ProjectRoot 'coverage-policy.yaml'
$policy = ConvertFrom-Yaml -Yaml (Get-Content -LiteralPath $policyPath -Raw) -Ordered
$domain = $record.domains[0]
$resolvedPath = Join-Path $ProjectRoot $record.requirementsPath
$resolved = Get-Content -LiteralPath $resolvedPath -Raw | ConvertFrom-Json -AsHashtable
$obligationsById = @{}
$targetsById = @{}
$risks = @('low', 'medium', 'high', 'critical')
$requirementRisks = @{}
foreach ($requirement in $resolved.requirements) {
    $requirementRisks[$requirement.id] = $requirement.risk.level
}
foreach ($target in $record.targets) {
    if ($targetsById.ContainsKey($target.id)) { throw "Duplicate target $($target.id)" }
    $targetsById[$target.id] = $target
}
foreach ($item in $record.obligations) {
    $obligation = $item.record
    if ($obligationsById.ContainsKey($obligation.id)) { throw "Duplicate obligation $($obligation.id)" }
    $obligationsById[$obligation.id] = $item.kind
    $riskIndex = 0
    foreach ($id in $obligation.requirements) {
        if (-not $requirementRisks.ContainsKey($id)) { throw "Unknown requirement $id" }
        $riskIndex = [Math]::Max($riskIndex, [array]::IndexOf($risks, $requirementRisks[$id]))
    }
    if ($obligation.risk -cne $risks[$riskIndex]) { throw "Incorrect risk for $($obligation.id)" }
    foreach ($id in $obligation.targets) {
        if (-not $targetsById.ContainsKey($id)) { throw "Unknown target $id" }
        $incompatible = @($targetsById[$id].requirements | Where-Object { $_ -cnotin $obligation.requirements })
        if ($incompatible.Count) { throw "Incompatible target $id for $($obligation.id)" }
    }
    $profile = $policy.riskProfiles[$obligation.risk]
    if ($item.kind -ceq 'property-obligation' -and $obligation.iterations -lt $profile.propertyBasedIterations) {
        throw "Property iterations below approved policy for $($obligation.id)"
    }
    if ($item.kind -ceq 'mutation-obligation' -and $obligation.minimumScore -lt $profile.mutationScore) {
        throw "Mutation score below approved policy for $($obligation.id)"
    }
}
foreach ($item in $record.obligations | Where-Object kind -CEQ mutation-obligation) {
    foreach ($id in $item.record.detectionObligations) {
        if (-not $obligationsById.ContainsKey($id) -or $obligationsById[$id] -ceq 'mutation-obligation') {
            throw "Unknown or non-executable mutation detector $id"
        }
    }
}
$assigned = @($record.obligations |
    Where-Object { $_.record.domainId -ceq $domain.id } |
    ForEach-Object { $_.record.assignment })
$strength = $policy.riskProfiles.critical.combinatorialStrength
$space = Get-FeasibleSpace $domain $strength
$combinations = Measure-Combinations $space $assigned
$combinations.threshold = $policy.testDesign.feasibleCombinatorialCoverage
$combinations.requestedStrength = $strength
$combinations.effectiveStrength = $space.EffectiveStrength
$combinations.status = if (100 * $combinations.covered -ge $combinations.threshold * $combinations.total) { 'passed' } else { 'unmet' }
$metrics = [ordered]@{}
$coveredIds = @($record.obligations |
    Where-Object kind -CNE mutation-obligation |
    ForEach-Object { $_.record.targets } |
    Select-Object -Unique)
$mapping = [ordered]@{
    requirementsCoverage = 'requirement'
    acceptanceCoverage = 'acceptance'
    invariantObligationCoverage = 'invariant'
    identifiedBoundaryCoverage = 'boundary'
    requiredTransitionCoverage = 'transition'
    counterexampleCoverage = 'counterexample'
}
foreach ($metric in $mapping.Keys) {
    $required = switch ($metric) {
        'requirementsCoverage' { @($resolved.requirements.id) }
        'acceptanceCoverage' { @($resolved.requirements.acceptanceCriteria.id) }
        'invariantObligationCoverage' {
            @($resolved.requirements.formalVerification.propertyIntent |
                Where-Object classification -CEQ 'safety' | ForEach-Object id)
        }
        default {
            @($record.targets | Where-Object { $_.kind -ceq $mapping[$metric] -and -not $_.exclusion } |
                ForEach-Object id)
        }
    }
    $required = @($required)
    if (-not $required.Count) { continue }
    $uncovered = @($required | Where-Object { $_ -cnotin $coveredIds })
    $threshold = switch ($metric) {
        'acceptanceCoverage' { 100 }
        'counterexampleCoverage' { 100 * [int]$policy.testDesign.includeApplicableCounterexamples }
        default { $policy.testDesign[$metric] }
    }
    $covered = $required.Count - $uncovered.Count
    $metrics[$metric] = [ordered]@{
        covered = $covered
        total = $required.Count
        uncovered = $uncovered
        threshold = $threshold
        status = if (100 * $covered -ge $threshold * $required.Count) { 'passed' } else { 'unmet' }
    }
}
$metrics["feasibleCombinatorialCoverage/$($domain.id)"] = $combinations
$report = [ordered]@{
    schemaVersion = 1
    status = 'blocked'
    policySha256 = $record.inputs['coverage-policy.yaml']
    planSha256 = (Get-FileHash -LiteralPath $Plan).Hash.ToLowerInvariant()
    inputs = $record.inputs
    powerShell = $PSVersionTable.PSVersion.ToString()
    metrics = $metrics
    exclusions = @($record.targets | Where-Object exclusion)
    limitations = @(
        "Installed Measure-TestDesign cannot load the approved policy/schema version. $policyBlocker",
        'Independent counts measure plan mappings and finite domain assignments. Acceptance and implementation execution require separate evidence.',
        'Reuse of AUTH operational acceptance requires applicable existing evidence and reviewed disposition.'
    )
}
$json = ConvertTo-Json -InputObject $report -Depth 100
if (-not (Test-Json -Json $json -SchemaFile "$schemas/coverage-report.schema.json")) {
    throw 'The supplemental report does not satisfy the installed schema.'
}
$report
