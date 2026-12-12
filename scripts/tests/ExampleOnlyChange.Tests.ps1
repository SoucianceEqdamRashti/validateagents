BeforeAll {
    $classifier = Join-Path $PSScriptRoot '../Test-ExampleOnlyChange.ps1'
    $example = 'Products.Api/Products.Api.http'
    $releaseScope = Join-Path $PSScriptRoot '../../infra/Find-EquivalentLiveRevision.ps1'
    function Commit-Fixture([string]$Message) {
        git add --all
        if ($LASTEXITCODE) { throw 'Unable to stage fixture files.' }
        git -c user.name='CI test' -c user.email='test@example.invalid' -c commit.gpgsign=false commit --quiet -m $Message
        if ($LASTEXITCODE) { throw 'Unable to commit fixture files.' }
        git rev-parse HEAD
    }
}

Describe 'HTTP examples change classification' {
    BeforeEach {
        $repository = Join-Path $TestDrive ([guid]::NewGuid().ToString())
        New-Item -ItemType Directory -Path $repository | Out-Null
        Push-Location $repository
        git init --quiet
        New-Item -ItemType Directory -Path Products.Api | Out-Null
        Set-Content -LiteralPath $example -Value 'GET http://localhost/health'
        Set-Content -LiteralPath 'Products.Api/Program.cs' -Value '// baseline'
        $base = Commit-Fixture 'Create fixture'
    }

    AfterEach {
        Pop-Location
    }

    It 'accepts an ordinary modification of the example only' {
        Add-Content -LiteralPath $example -Value '# next'
        $head = Commit-Fixture 'Change the example'
        & $classifier -Base $base -Head $head | Should -BeTrue
    }

    It 'compares cumulative changes from the deployed revision' {
        Add-Content -LiteralPath 'Products.Api/Program.cs' -Value '// pending application change'
        $previousMain = Commit-Fixture 'Change API code'
        Add-Content -LiteralPath $example -Value '# next'
        $head = Commit-Fixture 'Change the example'
        & $classifier -Base $previousMain -Head $head | Should -BeTrue
        & $classifier -Base $base -Head $head | Should -BeFalse
    }

    It 'rejects removal, an identical tree and an unknown revision' {
        Remove-Item -LiteralPath $example
        $head = Commit-Fixture 'Remove the example'
        & $classifier -Base $base -Head $head | Should -BeFalse
        & $classifier -Base $base -Head $base | Should -BeFalse
        & $classifier -Base ('f' * 40) -Head $head 2>$null | Should -BeFalse
    }

    It 'keeps the existing live revision when the app is healthy and only examples differ' {
        Add-Content -LiteralPath $example -Value '# next'
        $head = Commit-Fixture 'Change the example'
        Mock Invoke-WebRequest { @{ StatusCode = 200; Content = 'Healthy' } }
        Mock Invoke-RestMethod { @{ commitSha = (git rev-parse HEAD^1) } }

        & $releaseScope -AppUrl 'https://products-test.azurewebsites.net' -Candidate $head |
            Should -Be $base
    }

    It 'keeps publication eligible when the live revision predates a runtime change' {
        Add-Content -LiteralPath 'Products.Api/Program.cs' -Value '// pending application change'
        $null = Commit-Fixture 'Change API code'
        Add-Content -LiteralPath $example -Value '# next'
        $head = Commit-Fixture 'Change the example'
        Mock Invoke-WebRequest { @{ StatusCode = 200; Content = 'Healthy' } }
        Mock Invoke-RestMethod { @{ commitSha = (git rev-parse HEAD^^) } }

        & $releaseScope -AppUrl 'https://products-test.azurewebsites.net' -Candidate $head |
            Should -BeNullOrEmpty
    }

    It 'keeps publication eligible when the live app is unhealthy' {
        Add-Content -LiteralPath $example -Value '# next'
        $head = Commit-Fixture 'Change the example'
        Mock Invoke-WebRequest { @{ StatusCode = 503; Content = 'Unhealthy' } }
        Mock Invoke-RestMethod { @{ commitSha = (git rev-parse HEAD^1) } }

        & $releaseScope -AppUrl 'https://products-test.azurewebsites.net' -Candidate $head |
            Should -BeNullOrEmpty
    }
}
