BeforeAll {
    $classifier = Join-Path $PSScriptRoot '../Test-ExampleOnlyChange.ps1'
    $example = 'Products.Api/Products.Api.http'
    $releaseInputs = Join-Path $PSScriptRoot '../../infra/Test-LiveReleaseInputChange.ps1'
    $releaseScope = Join-Path $PSScriptRoot '../../infra/Find-EquivalentLiveRevision.ps1'
    function Commit-Fixture([string]$Message) {
        git add --all
        if ($LASTEXITCODE) { throw 'Unable to stage fixture files.' }
        git -c user.name='CI test' -c user.email='test@example.invalid' -c commit.gpgsign=false commit --quiet -m $Message
        if ($LASTEXITCODE) { throw 'Unable to commit fixture files.' }
        git rev-parse HEAD
    }
}

Describe 'Products verification and live release scope' {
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

    It 'qualifies changes to <path> for Azure publication' -ForEach @(
        @{ path = 'Products.Api/Products/Shared/Product.cs' }
        @{ path = 'Products.Api/appsettings.json' }
        @{ path = 'Directory.Build.props' }
        @{ path = 'infra/modules/app.bicep' }
        @{ path = 'infra/products.live.bicepparam' }
        @{ path = 'infra/workbook-queries.json' }
        @{ path = 'infra/bootstrap.sh' }
        @{ path = 'azure-stack-tool/scripts/AzureStackTool.psm1' }
    ) {
        New-Item -ItemType Directory -Force -Path (Split-Path (Join-Path $repository $path)) | Out-Null
        Set-Content -LiteralPath $path -Value 'Changed release input'
        $head = Commit-Fixture 'Change a release input'

        & $releaseInputs -Base $base -Head $head | Should -BeTrue
    }

    It 'does not qualify changes to <path> for Azure publication' -ForEach @(
        @{ path = 'README.md' }
        @{ path = 'Products.Api/README.md' }
        @{ path = 'Products.Api/Products.Api.http' }
        @{ path = 'Products.Api.Tests/ProductTests.cs' }
        @{ path = '.github/workflows/ci.yml' }
        @{ path = '.github/workflows/release.yml' }
        @{ path = 'infra/Verify-ReleaseTelemetry.ps1' }
        @{ path = 'infra/Get-ProductsLiveReleaseTarget.ps1' }
        @{ path = 'infra/tests/fixture.json' }
        @{ path = 'infra/bicep-docs-values.json' }
        @{ path = 'infra/products.live.snapshot.json' }
        @{ path = 'infra/verification/main.bicep' }
        @{ path = 'infra/rehearsal/main.bicep' }
        @{ path = 'infra/github-oidc/preview-access.bicep' }
        @{ path = 'infra/github-oidc/bootstrap.preview.bicepparam' }
        @{ path = 'azure-stack-tool/tests/Stack.Tests.ps1' }
        @{ path = 'infra/Find-EquivalentLiveRevision.ps1' }
    ) {
        New-Item -ItemType Directory -Force -Path (Split-Path (Join-Path $repository $path)) | Out-Null
        Set-Content -LiteralPath $path -Value 'Changed verification or documentation'
        $head = Commit-Fixture 'Change a non-release input'

        & $releaseInputs -Base $base -Head $head | Should -BeFalse
    }

    It 'qualifies a rename out of the application because it removes runtime source' {
        Move-Item -LiteralPath 'Products.Api/Program.cs' -Destination 'FormerProgram.cs'
        $head = Commit-Fixture 'Remove runtime source from the API project'

        & $releaseInputs -Base $base -Head $head | Should -BeTrue
    }

    It 'keeps the live revision when only non-release files changed cumulatively' {
        Set-Content -LiteralPath 'README.md' -Value '# Project docs'
        $null = Commit-Fixture 'Update the root README'
        Add-Content -LiteralPath $example -Value '# next'
        $head = Commit-Fixture 'Change HTTP examples'
        Mock Invoke-RestMethod { @{ commitSha = (git rev-parse HEAD^^) } }

        & $releaseScope -AppUrl 'https://products-test.region.azurewebsites.net' -Candidate $head |
            Should -Be $base
    }

    It 'keeps publication eligible when the live revision predates a runtime change' {
        Add-Content -LiteralPath 'Products.Api/Program.cs' -Value '// pending application change'
        $null = Commit-Fixture 'Change API code'
        Add-Content -LiteralPath $example -Value '# next'
        $head = Commit-Fixture 'Change the example'
        Mock Invoke-RestMethod { @{ commitSha = (git rev-parse HEAD^^) } }

        & $releaseScope -AppUrl 'https://products-test.azurewebsites.net' -Candidate $head |
            Should -BeNullOrEmpty
    }

    It 'qualifies a direct runtime change without querying the deployed version' {
        Add-Content -LiteralPath 'Products.Api/Program.cs' -Value '// application change'
        $head = Commit-Fixture 'Change API code'
        Mock Invoke-RestMethod { throw 'The endpoint is unavailable.' }

        & $releaseScope -AppUrl 'https://products-test.azurewebsites.net' -Candidate $head |
            Should -BeNullOrEmpty
        Should -Invoke Invoke-RestMethod -Times 0 -Exactly
    }

    It 'blocks publication on a docs-only merge when the live endpoint is unavailable' {
        Add-Content -LiteralPath $example -Value '# next'
        $head = Commit-Fixture 'Change the example'
        Mock Invoke-RestMethod { throw 'The endpoint is unavailable.' }

        { & $releaseScope -AppUrl 'https://products-test.azurewebsites.net' -Candidate $head } |
            Should -Throw '*requires evidence of a release-input change*'
    }

    It 'blocks publication on a docs-only merge when the live SHA is unknown' {
        Add-Content -LiteralPath $example -Value '# next'
        $head = Commit-Fixture 'Change the example'
        Mock Invoke-RestMethod { @{ commitSha = 'unknown' } }

        { & $releaseScope -AppUrl 'https://products-test.azurewebsites.net' -Candidate $head } |
            Should -Throw '*deployed revision is unavailable*'
    }

    It 'blocks publication on a docs-only merge when the live SHA is not in candidate history' {
        Add-Content -LiteralPath $example -Value '# next'
        $head = Commit-Fixture 'Change the example'
        Mock Invoke-RestMethod { @{ commitSha = 'f' * 40 } }

        { & $releaseScope -AppUrl 'https://products-test.azurewebsites.net' -Candidate $head 2>$null } |
            Should -Throw '*known ancestor of the candidate*'
    }
}
