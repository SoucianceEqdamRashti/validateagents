Import-Module (Join-Path $PSScriptRoot '../GitHubFeedback.psm1') -Force

Describe 'Local Codex feedback delivery' {
    InModuleScope GitHubFeedback {
        BeforeEach {
            $script:head = '1' * 40
            $script:base = '2' * 40
            $script:registration = @{
                repository = 'owner/project'; pullRequest = 7L
                branch = 'topic'; baseBranch = 'main'; worktree = $TestDrive
                threadId = 'c03e98f0-79a0-4f4e-9f4e-5659d6e6209a'
                workflows = @('ci.yml'); allowDraftPush = $true; completed = $false
            }
            $script:request = @{ state = 'open'; draft = $true; head = @{ sha = $head }; base = @{ sha = $base } }
            $script:run = @{
                id = 21; run_attempt = 1; path = '.github/workflows/ci.yml'
                status = 'completed'; conclusion = 'failure'; head_sha = $head
                head_repository = @{ full_name = 'owner/project' }; head_branch = 'topic'
                event = 'pull_request'; pull_requests = @()
            }
            $script:feedback = @{
                key = "ci/21/1/$head"; kind = 'ci-failure'; workflow = 'ci.yml'
                head = $head; base = $base; url = 'https://github.com/owner/project/actions/runs/21/attempts/1'
            }
            $script:state = @{ deliveries = @{} }
            $script:path = Join-Path $TestDrive 'ledger.json'
            Mock Get-CurrentPullRequest { $script:request }
            Mock Read-FeedbackRegistration { $script:registration }
            Mock Write-FeedbackRecord {}
            Mock Invoke-CodexQueue { 'Queued message receipt' }
        }

        It 'accepts a failed run for the registered branch and exact current head' {
            Mock Invoke-GitHubJson { @{ workflow_runs = @($script:run) } }
            $items = @(Get-PullRequestFeedback $registration $request @{})
            $items.Count | Should -Be 1
            $items[0].kind | Should -Be 'ci-failure'
            $items[0].head | Should -Be $head
            $items[0].canRepair | Should -BeFalse
        }

        It 'permits repair only when GitHub attests to the exact PR and base' {
            $run.pull_requests = @(@{ number = 7; head = @{ sha = $head }; base = @{ sha = $base } })
            Mock Invoke-GitHubJson { @{ workflow_runs = @($script:run) } }
            @(Get-PullRequestFeedback $registration $request @{})[0].canRepair | Should -BeTrue
        }

        It 'suppresses baseline success and reports success after a prior failure' {
            $run.conclusion = 'success'
            Mock Invoke-GitHubJson { @{ workflow_runs = @($script:run) } }
            @(Get-PullRequestFeedback $registration $request @{}).Count | Should -Be 0
            $prior = @{ failed = @{ state = 'sent'; kind = 'ci-failure'; workflow = 'ci.yml' } }
            @(Get-PullRequestFeedback $registration $request $prior)[0].kind | Should -Be 'ci-success'
        }

        It 'does not use a previous attempt or a different PR base' {
            $run.pull_requests = @(@{ number = 7; head = @{ sha = $head }; base = @{ sha = ('3' * 40) } })
            Mock Invoke-GitHubJson { @{ workflow_runs = @($script:run) } }
            @(Get-PullRequestFeedback $registration $request @{}).Count | Should -Be 0
        }

        It 'only routes actionable reviews from registered authors on the current head' {
            $registration.reviewAuthors = @('reviewer')
            Mock Invoke-GitHubJson { @{ workflow_runs = @() } }
            Mock Invoke-GitHubJson {
                ,@(
                    @{ id = 8; user = @{ login = 'reviewer' }; commit_id = $head; state = 'CHANGES_REQUESTED' }
                    @{ id = 9; user = @{ login = 'someone-else' }; commit_id = $head; state = 'CHANGES_REQUESTED' }
                    @{ id = 10; user = @{ login = 'reviewer' }; commit_id = 'old'; state = 'COMMENTED' }
                )
            } -ParameterFilter { $Endpoint -like '*/reviews?*' }
            $items = @(Get-PullRequestFeedback $registration $request @{})
            $items.Count | Should -Be 1
            $items[0].reviewId | Should -Be 8
        }

        It 'replays the same outcome with one native queue and one recorded receipt' {
            Send-CodexFeedback $registration $feedback $state $path
            $restarted = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
            Send-CodexFeedback $registration $feedback $restarted $path
            $restarted.deliveries[$feedback.key].state | Should -Be 'sent'
            Should -Invoke Invoke-CodexQueue -Exactly 1 -Scope It
        }

        It 'holds an uncertain delivery across restart instead of issuing a second queue request' {
            Mock Invoke-CodexQueue { throw 'Interrupted after pending was persisted' }
            { Send-CodexFeedback $registration $feedback $state $path } | Should -Throw '*interrupted*'
            $restarted = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
            $restarted.deliveries[$feedback.key].state | Should -Be 'pending'
            $binding = Get-RegistrationBinding $registration
            { Invoke-FeedbackReconciliation $registration $binding 'registration.json' $restarted $path } |
                Should -Throw '*pending*'
            Should -Invoke Invoke-CodexQueue -Exactly 1 -Scope It
        }

        It 'drops an outcome when higher-priority PR state changes before dispatch' {
            $script:reads = 0
            Mock Get-CurrentPullRequest {
                $script:reads++
                if ($script:reads -eq 1) { return $script:request }
                @{ state = 'open'; draft = $true; head = @{ sha = ('3' * 40) }; base = @{ sha = $script:base } }
            }
            Mock Get-PullRequestFeedback { $script:feedback }
            $binding = Get-RegistrationBinding $registration
            Invoke-FeedbackReconciliation $registration $binding 'registration.json' $state $path | Should -BeFalse
            Should -Invoke Write-FeedbackRecord -Exactly 1 -ParameterFilter { $Record.outcome -ceq 'stale' }
            Should -Invoke Invoke-CodexQueue -Exactly 0
        }

        It 'stops when the draft closes before dispatch' {
            $script:reads = 0
            Mock Get-CurrentPullRequest {
                $script:reads++
                if ($script:reads -eq 1) { return $script:request }
                @{ state = 'closed'; draft = $true }
            }
            Mock Get-PullRequestFeedback { $script:feedback }
            $binding = Get-RegistrationBinding $registration
            Invoke-FeedbackReconciliation $registration $binding 'registration.json' $state $path | Should -BeTrue
            Should -Invoke Invoke-CodexQueue -Exactly 0
        }
    }
}
