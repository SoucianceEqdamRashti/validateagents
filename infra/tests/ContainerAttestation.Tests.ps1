BeforeAll {
    $checker = (Resolve-Path (Join-Path $PSScriptRoot '../Test-ContainerAttestation.ps1')).Path
}

Describe 'Docker release evidence' {
    BeforeEach {
        $inputs = @{
            Path = Join-Path $TestDrive 'container-attestation.json'
            Commit = 'a' * 40
            CiRunId = '123'
            TriggerAttempt = 3
            PackageArtifactId = '987'
            PackageAttempt = 1
            ContainerAttempt = 2
        }
        $attestation = @{
            commit = $inputs.Commit
            ciRunId = $inputs.CiRunId
            ciArtifactId = $inputs.PackageArtifactId
            ciRunAttempt = [string]$inputs.PackageAttempt
            containerRunAttempt = [string]$inputs.ContainerAttempt
            dockerVerification = 'success'
            packageSha256 = 'f' * 64
        }
        function Save-Attestation($Value) {
            ConvertTo-Json -InputObject $Value -Depth 4 | Set-Content -LiteralPath $inputs.Path
        }
    }

    It 'allows a Docker retry to attest the same ZIP from an earlier package attempt' {
        Save-Attestation $attestation
        & $checker @inputs | Should -Be ('f' * 64)
    }

    It 'requires Docker to test the newest selected package and attest the same commit and CI run' {
        foreach ($field in 'commit', 'ciRunId', 'ciArtifactId', 'ciRunAttempt', 'containerRunAttempt') {
            $wrong = $attestation.Clone()
            $wrong[$field] = '2'
            if ($field -eq 'containerRunAttempt') { $wrong[$field] = '3' }
            Save-Attestation $wrong
            { & $checker @inputs } | Should -Throw "*Invalid field $field*"
        }
    }

    It 'rejects a manifest, an array and a malformed digest as release evidence' {
        $attestation.Remove('dockerVerification')
        Save-Attestation $attestation
        { & $checker @inputs } | Should -Throw '*Invalid field dockerVerification*'
        $attestation.dockerVerification = 'success'
        Save-Attestation @($attestation)
        { & $checker @inputs } | Should -Throw '*must be a JSON object*'
        $attestation.packageSha256 = @('f' * 64)
        Save-Attestation $attestation
        { & $checker @inputs } | Should -Throw '*verified ZIP digest*'
    }

    It 'rejects evidence produced before the selected package or after the triggering run attempt' {
        Save-Attestation $attestation
        $inputs.PackageAttempt = 3
        { & $checker @inputs } | Should -Throw '*before or during Docker verification*'
        $inputs.PackageAttempt = 1
        $inputs.TriggerAttempt = 1
        { & $checker @inputs } | Should -Throw '*before or during Docker verification*'
    }
}


Describe 'Release artifact selection' {
    BeforeAll {
        $selector = (Resolve-Path (Join-Path $PSScriptRoot '../Get-CiReleaseArtifacts.ps1')).Path
    }

    BeforeEach {
        $inputs = @{ Path = Join-Path $TestDrive 'release-artifacts.json'; Commit = 'a' * 40
            CiRunId = 123; RepositoryId = 555; TriggerAttempt = 3 }
        $run = @{ id = 123; repository_id = 555; head_repository_id = 555; head_branch = 'main'; head_sha = $inputs.Commit }
        function New-ReleaseArtifact([int]$Id, [string]$Name, [switch]$Expired) {
            @{ id = $Id; name = $Name; digest = 'sha256:' + ('b' * 64); expired = [bool]$Expired; workflow_run = $run }
        }
        $package = New-ReleaseArtifact 10 'products-live-package-1'
        $proof = New-ReleaseArtifact 14 'products-container-attestation-2'
        function Save-ReleaseIndex([array]$Artifacts) {
            ConvertTo-Json -InputObject @(@{ artifacts = $Artifacts }) -Depth 7 | Set-Content -LiteralPath $inputs.Path
        }
    }

    It 'selects the newest eligible package and proof independently across pages and attempts' {
        $future = New-ReleaseArtifact 20 'products-live-package-4'
        $otherRepo = New-ReleaseArtifact 21 'products-live-package-3'
        $otherRepo.workflow_run = $run.Clone()
        $otherRepo.workflow_run.repository_id = 556
        ConvertTo-Json -InputObject @(@{ artifacts = @($package, $future) }, @{ artifacts = @($proof, $otherRepo) }) -Depth 7 |
            Set-Content -LiteralPath $inputs.Path
        $selected = & $selector @inputs
        $selected.Package.Id | Should -Be 10
        $selected.Package.Attempt | Should -Be 1
        $selected.Docker.Id | Should -Be 14
        $selected.Docker.Attempt | Should -Be 2
    }

    It 'refuses a run with missing or ambiguous latest Docker evidence' {
        Save-ReleaseIndex @($package)
        { & $selector @inputs } | Should -Throw '*unique products-container-attestation artifact*'
        $duplicate = New-ReleaseArtifact 15 'products-container-attestation-2'
        Save-ReleaseIndex @($package, $proof, $duplicate)
        { & $selector @inputs } | Should -Throw '*unique products-container-attestation artifact*'
    }

    It 'fails closed for an expired newest package or malformed latest proof without falling back' {
        $expired = New-ReleaseArtifact 18 'products-live-package-3' -Expired
        Save-ReleaseIndex @($package, $proof, $expired)
        { & $selector @inputs } | Should -Throw '*latest products-live-package artifact has expired*'
        $badProof = New-ReleaseArtifact 17 'products-container-attestation-3'
        $badProof.digest = 'malformed'
        Save-ReleaseIndex @($package, $proof, $badProof)
        { & $selector @inputs } | Should -Throw '*latest products-container-attestation artifact has expired or has invalid*'
    }
}
