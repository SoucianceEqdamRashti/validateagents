BeforeAll {
    $selector = (Resolve-Path (Join-Path $PSScriptRoot '../Get-ContainerAcceptance.ps1')).Path
    $repo = Join-Path $TestDrive 'container-inventory'
    New-Item -ItemType Directory -Path $repo | Out-Null
    & git -C $repo init --quiet
    $standing = 'PREVIEW-01-standing-preview', 'PROD-08-product-approval-workflow'
    function Write-Manifest([string]$Feature, [hashtable]$Case) {
        $path = Join-Path $repo "engineering/$Feature"
        New-Item -ItemType Directory -Path $path -Force | Out-Null
        ConvertTo-Json -InputObject @($Case) -Depth 10 | Set-Content (Join-Path $path 'acceptance.json')
        '## TEST-REQUIREMENT' | Set-Content (Join-Path $path 'requirements.md')
    }
    function Save-ManifestCommit {
        & git -C $repo add engineering
        & git -C $repo -c user.name='CI fixtures' -c user.email='fixtures@example.invalid' commit --quiet -m 'Save acceptance fixtures'
        if ($LASTEXITCODE) { throw 'Could not commit temporary acceptance fixtures.' }
        & git -C $repo rev-parse HEAD
    }
    $crud = @(@{ action = 'create'; status = 201 }, @{ action = 'read'; status = 200 })
    $approval = @(@{ action = 'create'; status = 202 }, @{ action = 'read'; status = 404 },
        @{ action = 'approve'; status = 200 }, @{ action = 'read'; status = 200 })
    Write-Manifest $standing[0] @{ id = 'BASE-CRUD'; requirement = 'TEST-REQUIREMENT'; steps = $crud }
    Write-Manifest $standing[1] @{ id = 'BASE-APPROVAL'; requirement = 'TEST-REQUIREMENT'; kind = 'approval'; steps = $approval }
    $base = Save-ManifestCommit
    Write-Manifest 'CHANGED' @{ id = 'CHANGED-CRUD'; requirement = 'TEST-REQUIREMENT'; steps = $crud }
    $head = Save-ManifestCommit
    foreach ($case in @(
        @{ id = 'BAD-HTTP'; requirement = 'TEST-REQUIREMENT'; steps = $crud + @(@{ action = 'read'; status = 200; url = 'https://example.invalid' }) }
        @{ id = 'BAD-APPROVAL'; requirement = 'TEST-REQUIREMENT'; kind = 'approval'; steps = $approval[0..1] + $approval[3] }
        @{ id = 'BAD-REQUIREMENT'; requirement = 'NOT-REGISTERED'; steps = $crud }
    )) {
        Write-Manifest 'CHANGED' $case
        Set-Variable -Name $case.id -Value (Save-ManifestCommit)
    }
}

AfterAll {
    # Git marks loose objects read-only on Windows. Restore their attributes so
    # Pester can dispose its own disposable repository.
    Get-ChildItem -LiteralPath (Join-Path $repo '.git') -Recurse -File -Force |
        Where-Object IsReadOnly | ForEach-Object { $_.IsReadOnly = $false }
}

Describe 'Container acceptance manifest selection' {
    It 'keeps the standing cases and includes a changed manifest with exact revisions' {
        $cases = & $selector -Repository $repo -Base $base -Head $head | ConvertFrom-Json
        ($cases.id | Sort-Object) -join ',' | Should -Be 'BASE-APPROVAL,BASE-CRUD,CHANGED-CRUD'
    }

    It 'rejects arbitrary request routing and unknown requirement references' {
        { & $selector -Repository $repo -Base $base -Head ${BAD-HTTP} } | Should -Throw '*Unsupported container acceptance request*'
        { & $selector -Repository $repo -Base $base -Head ${BAD-REQUIREMENT} } | Should -Throw '*Unknown requirement*'
    }

    It 'requires the complete covered approval flow' {
        { & $selector -Repository $repo -Base $base -Head ${BAD-APPROVAL} } | Should -Throw '*Approval smoke must create*'
    }
}
