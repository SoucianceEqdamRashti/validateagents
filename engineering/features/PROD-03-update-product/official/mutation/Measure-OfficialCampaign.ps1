#Requires -Version 7.4
param([Parameter(Mandatory)][ValidateSet('Plan', 'Primary', 'Targeted', 'Reconciled')][string]$Phase)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../../../../..").Path
$feature = 'engineering/features/PROD-03-update-product'
$official = "$feature/official"
$mutation = "$official/mutation"
$runtime = "$official/runtime"
$skills = Join-Path (Split-Path (Split-Path $root -Parent) -Parent) 'codex-local-config/skills'
$gov = "$skills/verification-governance/scripts"
$scripts = "$skills/dotnet-test/skills/code-testing/scripts"
. "$scripts/SupplementalMutationEvidence.ps1"

function ReadData([string]$Relative) {
    Get-Content -LiteralPath (Join-Path $root $Relative) -Raw | ConvertFrom-Json -AsHashtable
}
function GetHash([string]$Relative) {
    (Get-FileHash -LiteralPath (Join-Path $root $Relative)).Hash.ToLowerInvariant()
}
function WriteData([string]$Relative, $Value) {
    ConvertTo-Json -InputObject $Value -Depth 50 | Set-Content -LiteralPath (Join-Path $root $Relative)
}
function GetInputs([string[]]$Paths) {
    $result = [ordered]@{}
    foreach ($path in $Paths | Sort-Object -Unique -CaseSensitive) { $result[$path] = GetHash $path }
    $result
}
function ReadTrxCounters([string]$Path) {
    $result = Select-Xml -LiteralPath (Join-Path $root $Path) -XPath '/*[local-name()="TestRun"]/*[local-name()="ResultSummary"]/*[local-name()="Counters"]'
    if (@($result).Count -ne 1) { throw "TRX lacks a unique terminal counter: $Path" }
    $result.Node
}
function PublishPlan {
    $draft = ReadData "$mutation/plan-draft.json"
    $history = ReadData "$mutation/historical-candidates.json"
    $envRecord = ReadData "$mutation/execution-environment.json"
    $fullSnapshot = ReadData "$runtime/snapshot.json"
    $finalSnapshot = ReadData "$official/final-source-snapshot.json"
    foreach ($key in $finalSnapshot.inputs.Keys) {
        if ($fullSnapshot.inputs[$key] -cne $finalSnapshot.inputs[$key]) { throw "Baseline snapshot differs: $key" }
    }
    if ($fullSnapshot.inputs['Products.Api.Tests/Products.Api.Tests.uniqueid'] -cne $draft.inputs['Products.Api.Tests/Products.Api.Tests.uniqueid']) {
        throw 'Baseline source sidecar differs from mutation pin.'
    }
    foreach ($item in @(@{path="$runtime/full.trx"; total=48}, @{path="$mutation/pilot/green.trx";total=1})) {
        $counters = ReadTrxCounters $item.path
        if ([int]$counters.total -ne $item.total -or [int]$counters.passed -ne $item.total -or [int]$counters.failed -ne 0) {
            throw "GREEN tests were incomplete: $($item.path)"
        }
    }
    $fullCode = [int](Get-Content -LiteralPath (Join-Path $root "$runtime/full.exit-code.txt") -Raw)
    if ($fullCode) { throw 'Full GREEN test command failed.' }
    $focused = ReadData "$mutation/pilot/green-observed.json"
    if ($focused.build.exitCode -or $focused.test.exitCode) { throw 'Campaign-specific GREEN command failed.' }
    $pilot = ReadData "$mutation/pilot/observed.json"
    if ($pilot.exitCode -or $pilot.sidecarSha256 -cne $draft.inputs['Products.Api.Tests/Products.Api.Tests.uniqueid']) {
        throw 'Pilot execution or xUnit assembly identity mismatch.'
    }
    $pilotReport = ReadData "$mutation/pilot/report.json"
    $pilotLog = Get-Content -LiteralPath (Join-Path $root "$mutation/pilot/console.log") -Raw
    $created = [regex]::Matches($pilotLog, '(?m)\][ \t]+([0-9]+)[ \t]+mutants created[ \t\r]*$')
    $allPilot = @($pilotReport.files.Values | ForEach-Object { $_.mutants })
    if ($created.Count -ne 1 -or $allPilot.Count -ne [int]$created[0].Groups[1].Value) {
        throw 'Pilot report does not retain every native generated candidate.'
    }
    $pilotById = @{}
    foreach ($file in $pilotReport.files.Values) { foreach ($candidate in $file.mutants) { $pilotById[$candidate.id] = $candidate } }
    $activePilot = @($allPilot | Where-Object status -CNotIn @('Ignored', 'CompileError'))
    if ($activePilot.Count -ne 3 -or @(('86','124','125') | Where-Object { $pilotById[$_].status -cne 'Killed' }).Count) {
        throw 'Pilot did not detect the expected three candidate IDs exclusively.'
    }
    $identities = @($pilotReport.testFiles.Values | ForEach-Object { $_.tests })
    if ($identities.Count -ne 14 -or @($identities | Where-Object id -CNotMatch '^[a-f0-9]{64}$').Count) {
        throw 'Pilot did not discover the historical 14 tests with native xUnit IDs.'
    }
    $draftCampaigns = $draft.recoveryCandidateIds
    $draft.Remove('recoveryCandidateIds')
    foreach ($campaign in $draft.campaigns | Where-Object kind -CEQ 'recovery') {
        $campaign.candidateIdentities = @(
            foreach ($id in $draftCampaigns[$campaign.id]) {
                $entry = $history[$id]
                $source = [IO.File]::ReadAllText((Join-Path $root $entry.file))
                $candidate = Get-NativeCandidate $entry $entry.sourceSha256 $source
                Get-TextDigest (ConvertTo-Json -InputObject $candidate -Depth 8 -Compress)
            }
        )
    }
    $greenPaths = @($draft.inputs.Keys) + @(
        "$runtime/snapshot.json", "$runtime/full.command.txt", "$runtime/full.exit-code.txt", "$runtime/full.log", "$runtime/full.trx",
        "$mutation/pilot/observed.json", "$mutation/pilot/console.log", "$mutation/pilot/report.json", "$mutation/pilot/selected.stryker.json",
        "$mutation/pilot/green-observed.json", "$mutation/pilot/green.trx", $focused.build.logPath, $focused.test.logPath
    )
    $green = [ordered]@{
        schemaVersion=1; producer='PROD-03 native mutation specialist and .NET test specialist'; phase='implementation-test';
        inputs=GetInputs $greenPaths; assumptions=@(); limitations=@('Full GREEN verifies application behavior. The campaign-specific GREEN additionally copies the frozen xUnit assembly identity used for stable native and literal selection.');
        blockers=@(); status='passed'; toolVersions=$envRecord.versions;
        commands=@(
            @{command=(Get-Content -LiteralPath (Join-Path $root "$runtime/full.command.txt") -Raw).Trim();exitCode=$fullCode;logPath="$runtime/full.log"},
            @{command=$focused.build.command;exitCode=$focused.build.exitCode;logPath=$focused.build.logPath},
            @{command=$focused.test.command;exitCode=$focused.test.exitCode;logPath=$focused.test.logPath},
            @{command=$pilot.command;exitCode=$pilot.exitCode;logPath="$mutation/pilot/console.log"}
        );
        gates=@(@{id='REQUIRED-TESTS';status='passed';reason='48 full native xUnit MTP PostgreSQL tests, one campaign identity smoke test, and three pilot detectors passed the exact verification setup.'})
    }
    WriteData $draft.greenEvidence $green
    $draft.inputs[$draft.greenEvidence] = GetHash $draft.greenEvidence
    WriteData "$mutation/plan.json" $draft
    $ready = & "$scripts/Measure-StrykerMutation.ps1" -ProjectRoot $root -PlanPath "$mutation/plan.json" -PlanOnly
    WriteData "$mutation/plan-validation.json" $ready
    $ready
}

function PublishExecution($Plan, [string]$Campaign) {
    $location = "$mutation/$Campaign"
    $binding = @{reportPath="$location/report.json";executionPath="$location/execution.json"}
    if (Test-Path -LiteralPath (Join-Path $root $binding.executionPath) -PathType Leaf) { return $binding }
    $observed = ReadData "$location/observed.json"
    $versions = (ReadData "$mutation/execution-environment.json").versions
    $configuration = @($Plan.campaigns | Where-Object id -CEQ $Campaign)[0].configuration
    if ($observed.configurationSha256 -cne $Plan.inputs[$configuration] -or
        $observed.sidecarSha256 -cne $Plan.inputs['Products.Api.Tests/Products.Api.Tests.uniqueid']) {
        throw "The actual Stryker configuration or xUnit identity differs from the frozen campaign: $Campaign"
    }
    $paths = @($Plan.inputs.Keys) + @("$mutation/plan.json", "$location/report.json", "$location/console.log", "$location/observed.json",
        "$mutation/bootstrap-native.py", "$mutation/$Campaign-bootstrap.json")
    if (Test-Path -LiteralPath (Join-Path $root "$mutation/$Campaign-bootstrap-restore.log") -PathType Leaf) {
        $paths += "$mutation/$Campaign-bootstrap-restore.log"
    }
    if ($Campaign -cne 'primary') { $paths += @("$mutation/primary/report.json", "$mutation/primary/execution.json") }
    if ($observed.exitCode -ne 0) { throw "Stryker run failed: $Campaign" }
    $evidence = [ordered]@{
        schemaVersion=1; producer='PROD-03 native mutation specialist'; phase='implementation-mutation';
        inputs=GetInputs $paths; assumptions=@(); limitations=@('The execution envelope records raw Stryker output. Scoring and evidence dispositions use the installed aggregate.');
        blockers=@(); status='pending'; toolVersions=$versions;
        commands=@(@{command=$observed.command;exitCode=$observed.exitCode;logPath="$location/console.log"});
        gates=@(@{id='NATIVE-EXECUTION';status='passed';reason='The native CLI completed using the pinned test suite and PostgreSQL boundary.'});
    }
    WriteData "$location/execution.json" $evidence
    $binding
}

function PublishInventoryReconciliation($Result) {
    $history = ReadData "$mutation/historical-candidates.json"
    $historical = @{}
    foreach ($id in $history.Keys) {
        $entry = $history[$id]
        $source = [IO.File]::ReadAllText((Join-Path $root $entry.file))
        $candidate = Get-NativeCandidate $entry $entry.sourceSha256 $source
        $identity = Get-TextDigest (ConvertTo-Json -InputObject $candidate -Depth 8 -Compress)
        $historical[$identity] = $id
    }
    $matched = [Collections.Generic.List[object]]::new()
    $added = [Collections.Generic.List[object]]::new()
    foreach ($row in $Result.mutants | Where-Object candidateIdentity) {
        if ($historical.ContainsKey($row.candidateIdentity)) {
            $matched.Add([ordered]@{historicalId=$historical[$row.candidateIdentity];currentId=$row.id;candidateIdentity=$row.candidateIdentity})
            $historical.Remove($row.candidateIdentity)
        } else { $added.Add($row) }
    }
    $removed = @($historical.Keys | ForEach-Object { @{historicalId=$historical[$_];candidateIdentity=$_} })
    WriteData "$mutation/inventory-reconciliation.json" ([ordered]@{
        historicalCount=$history.Count; currentCount=($matched.Count+$added.Count); matchedCount=$matched.Count;
        matchBasis='Canonical file, source digest, UTF-16 location, original, replacement and operator';
        exactParity=($added.Count -eq 0 -and $removed.Count -eq 0); matched=$matched; added=$added; removed=$removed
    })
}

if ($Phase -ceq 'Plan') { PublishPlan; return }
$plan = ReadData "$mutation/plan.json"
$primary = PublishExecution $plan 'primary'
$arguments = @{ProjectRoot=$root;PlanPath="$mutation/plan.json";CampaignId='primary';ReportPath=$primary.reportPath;ExecutionPath=$primary.executionPath}
if ($Phase -ceq 'Primary') {
    $result = & "$scripts/Measure-StrykerMutation.ps1" @arguments
    WriteData "$mutation/primary/measurement.json" $result
    PublishInventoryReconciliation $result
    $result | Select-Object status, nativeScore, nativeCandidateCounts, criticalObligations, elapsedSeconds
    return
}
$recovery = @{}
$campaignEvidence = @{primary=$primary}
foreach ($campaign in $plan.campaigns | Where-Object kind -CEQ 'recovery') {
    $entry = PublishExecution $plan $campaign.id
    $recovery[$campaign.id] = $entry
    $campaignEvidence[$campaign.id] = $entry
}
if ($Phase -ceq 'Targeted') {
    $result = & "$scripts/Measure-StrykerMutation.ps1" @arguments -RecoveryEvidence $recovery
    WriteData "$mutation/targeted-measurement.json" $result
    $aggregate = & "$scripts/Measure-MutationCampaigns.ps1" -ProjectRoot $root -PlanPath "$mutation/plan.json" -CampaignEvidence $campaignEvidence
    WriteData "$mutation/campaign-acceptance-native-only.json" $aggregate
    $result | Select-Object status, nativeScore, targetedKilled, criticalObligations
    return
}
$review = "$mutation/review.json"
$campaignEvidence['primary'] = $primary + @{reviewPath=$review}
$result = & "$scripts/Measure-StrykerMutation.ps1" @arguments -RecoveryEvidence $recovery -ReviewPath $review
WriteData "$mutation/unified-measurement.json" $result
$aggregate = & "$scripts/Measure-MutationCampaigns.ps1" -ProjectRoot $root -PlanPath "$mutation/plan.json" -CampaignEvidence $campaignEvidence
WriteData "$mutation/campaign-acceptance.json" $aggregate
$aggregate | Select-Object status, scope
