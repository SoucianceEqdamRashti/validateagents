#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Base,
    [Parameter(Mandatory)][string]$Head,
    [string]$Repository = (Split-Path -Parent $PSScriptRoot)
)
$ErrorActionPreference = 'Stop'
$identifier = '\A[A-Z][A-Z0-9-]{2,63}\z'

function Read-GitText([string[]]$Arguments) {
    $result = & git -C $Repository @Arguments
    if ($LASTEXITCODE) { throw "Git could not read the verified container candidate (exit $LASTEXITCODE)." }
    $result -join [Environment]::NewLine
}

function Test-Step($Step, [string]$Action, [int]$Status) {
    $Step -is [System.Collections.IDictionary] -and $Step.Count -eq 2 -and
        $Step.action -is [string] -and $Step.action -ceq $Action -and $Step.status -is [long] -and $Step.status -eq $Status
}

function Assert-Case($Case) {
    if ($Case -isnot [System.Collections.IDictionary] -or
        ($Case.Keys | Where-Object { $_ -cnotin 'id', 'requirement', 'steps', 'kind' }) -or
        $Case.id -isnot [string] -or $Case.id -cnotmatch $identifier -or
        $Case.requirement -isnot [string] -or $Case.requirement -cnotmatch $identifier -or
        $Case.steps -isnot [array] -or $Case.steps.Count -notin 2..12) {
        throw 'Invalid container acceptance case.'
    }
    $steps = $Case.steps
    if ($Case.Contains('kind')) {
        if ($Case.kind -is [string] -and $Case.kind -ceq 'keyed-create') {
            if ($steps.Count -ne 6 -or !(Test-Step $steps[0] create 201) -or !(Test-Step $steps[1] read 200) -or
                !(Test-Step $steps[2] replay 201) -or !(Test-Step $steps[3] conflict 409) -or
                !(Test-Step $steps[4] anonymous-replay 401) -or !(Test-Step $steps[5] read 200)) {
                throw 'Keyed create smoke must create, read, replay, check conflict and anonymous rejection, and read again.'
            }
            return
        }
        if ($Case.kind -isnot [string] -or $Case.kind -cne 'approval' -or $steps.Count -ne 4 -or !(Test-Step $steps[0] create 202) -or
            !(Test-Step $steps[1] read 404) -or !(Test-Step $steps[2] approve 200) -or !(Test-Step $steps[3] read 200)) {
            throw 'Approval smoke must create, check invisibility, approve and read the product.'
        }
        return
    }

    if (!(Test-Step $steps[0] create 201) -or !(Test-Step $steps[1] read 200)) {
        throw 'Create and read the authenticated fixture before any other operation.'
    }
    foreach ($step in $steps | Select-Object -Skip 2) {
        if ($step -isnot [System.Collections.IDictionary] -or
            ($step.Keys | Where-Object { $_ -cnotin 'action', 'status', 'anonymous', 'precondition' }) -or
            $step.action -isnot [string] -or $step.action -cnotin 'read', 'head', 'update', 'delete' -or $step.status -isnot [long] -or
            ($step.status -notin 200..299 -and $step.status -notin 400..499) -or
            ($step.Contains('anonymous') -and $step.anonymous -isnot [bool]) -or
            ($step.Contains('precondition') -and
                ($step.action -cnotin 'update', 'delete' -or $step.precondition -isnot [string] -or $step.precondition -cnotin 'current', 'stale'))) {
            throw 'Unsupported container acceptance request.'
        }
    }
}

if ($Base -cnotmatch '\A[0-9a-f]{40}\z' -or $Head -cnotmatch '\A[0-9a-f]{40}\z') {
    throw 'Container acceptance requires exact Git revisions.'
}
$standing = @(
    'engineering/PREVIEW-01-standing-preview/acceptance.json',
    'engineering/PROD-08-product-approval-workflow/acceptance.json'
)
$changed = (Read-GitText @('diff', '--name-only', '-z', '--no-renames', '--diff-filter=AM', "$Base...$Head")) -split '\x00'
$paths = @($standing + @($changed | Where-Object { $_ -cmatch '^engineering/[^/]+/acceptance\.json$' }) |
    Sort-Object -CaseSensitive -Unique)
$ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$cases = @(foreach ($path in $paths) {
    $raw = Read-GitText @('show', "${Head}:$path")
    if ([Text.Encoding]::UTF8.GetByteCount($raw) -gt 16384) { throw 'Container acceptance manifest exceeds the size limit.' }
    $manifest = ConvertFrom-Json -InputObject $raw -AsHashtable -NoEnumerate
    if ($manifest -isnot [array] -or $manifest.Count -notin 1..12) {
        throw 'Provide 1 to 12 container acceptance cases per manifest.'
    }
    $requirementsPath = $path.Replace('/acceptance.json', '/requirements.md')
    $requirements = Read-GitText @('show', "${Head}:$requirementsPath")
    foreach ($case in $manifest) {
        Assert-Case $case
        if (!$ids.Add($case.id)) { throw "Repeated container case $($case.id)." }
        $pattern = '(?m)^##\s+' + [regex]::Escape($case.requirement) + '(?:\s|$)'
        if ($requirements -cnotmatch $pattern) { throw "Unknown requirement $($case.requirement) in $path." }
        $case
    }
})
if ($cases.Count -notin 1..12) { throw 'Provide 1 to 12 total container acceptance cases.' }
ConvertTo-Json -InputObject $cases -Depth 10 -Compress
