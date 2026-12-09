BeforeAll {
    $script:resolver = Join-Path $PSScriptRoot '../github-oidc/Get-GitHubSubjectPrefix.ps1'
    $script:repository = 'ExampleEngineering/products-api'
}

Describe 'GitHub OIDC subject prefix' {
    It 'preserves the immutable prefix reported for the target repository' {
        Mock gh {
            $global:LASTEXITCODE = 0
            '{"use_default":true,"use_immutable_subject":true,"sub_claim_prefix":"repo:ExampleEngineering@12345/products-api@67890"}'
        }

        & $resolver -Repository $repository | Should -BeExactly 'repo:ExampleEngineering@12345/products-api@67890'
        Should -Invoke gh -Exactly 1 -ParameterFilter {
            $args -contains 'repos/ExampleEngineering/products-api/actions/oidc/customization/sub'
        }
    }

    It 'preserves a legacy prefix only when GitHub reports the legacy format' {
        Mock gh {
            $global:LASTEXITCODE = 0
            '{"use_default":true,"use_immutable_subject":false,"sub_claim_prefix":"repo:ExampleEngineering/products-api"}'
        }

        & $resolver -Repository $repository | Should -BeExactly 'repo:ExampleEngineering/products-api'
    }

    It 'rejects custom subject claims before deployment' {
        Mock gh {
            $global:LASTEXITCODE = 0
            '{"use_default":false,"sub_claim_prefix":"repo:ExampleEngineering/products-api"}'
        }

        { & $resolver -Repository $repository } | Should -Throw '*default OIDC subject*'
    }

    It 'rejects metadata for a different repository' {
        Mock gh {
            $global:LASTEXITCODE = 0
            '{"use_default":true,"use_immutable_subject":true,"sub_claim_prefix":"repo:OtherOrg@12345/products-api@67890"}'
        }

        { & $resolver -Repository $repository } | Should -Throw '*prefix does not match*'
    }

    It 'rejects a missing prefix without guessing a format' {
        Mock gh {
            $global:LASTEXITCODE = 0
            '{"use_default":true,"use_immutable_subject":false}'
        }

        { & $resolver -Repository $repository } | Should -Throw '*prefix does not match*'
    }

    It 'rejects metadata without a Boolean subject format' {
        Mock gh {
            $global:LASTEXITCODE = 0
            '{"use_default":true,"sub_claim_prefix":"repo:ExampleEngineering/products-api"}'
        }

        { & $resolver -Repository $repository } | Should -Throw '*did not report*subject format*'
    }

    It 'stops when GitHub cannot return the target metadata' {
        Mock gh { $global:LASTEXITCODE = 1 }

        { & $resolver -Repository $repository } | Should -Throw '*Could not read GitHub OIDC metadata*'
    }
}
