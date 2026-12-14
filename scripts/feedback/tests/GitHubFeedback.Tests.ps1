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

        It 'ignores only the deliberate draft qualification failure' {
            Mock Invoke-GitHubJson { @{ workflow_runs = @($script:run) } }
            $script:failedJobs = @(
                @{ name = 'Build and test the API'; conclusion = 'failure'; steps = @(
                    @{ name = 'Defer merge qualification for drafts'; conclusion = 'failure' }
                ) }
            )
            Mock Invoke-GitHubJson { @{ jobs = $script:failedJobs } } -ParameterFilter { $Endpoint -like '*/attempts/1/jobs?*' }
            @(Get-PullRequestFeedback $registration $request @{}).Count | Should -Be 0

            $script:failedJobs += @{ name = 'Validate infrastructure and documentation'; conclusion = 'failure' }
            @(Get-PullRequestFeedback $registration $request @{})[0].kind | Should -Be 'ci-failure'
        }

        It 'waits when GitHub has not indexed any runs for a new head' {
            Mock Invoke-GitHubJson { ,@(@{ total_count = 0; workflow_runs = @() }) }
            @(Get-PullRequestFeedback $registration $request @{}).Count | Should -Be 0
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

        It 'keeps delivering CI outcomes when the reviews endpoint returns an empty page' {
            $registration.reviewAuthors = @('reviewer')
            Mock Invoke-GitHubJson { @{ workflow_runs = @($script:run) } }
            Mock Invoke-GitHubJson {
                '[[]]' | ConvertFrom-Json -AsHashtable -NoEnumerate
            } -ParameterFilter { $Endpoint -like '*/reviews?*' }
            $items = @(Get-PullRequestFeedback $registration $request @{})
            $items.Count | Should -Be 1
            $items[0].kind | Should -Be 'ci-failure'
        }

        It 'only routes actionable reviews from registered authors on the current head' {
            $registration.reviewAuthors = @('reviewer')
            Mock Invoke-GitHubJson { @{ workflow_runs = @() } }
            Mock Invoke-GitHubJson {
                $pages = @(
                    ,@(
                        @{ id = 8; user = @{ login = 'reviewer' }; commit_id = $head; state = 'CHANGES_REQUESTED' }
                        @{ id = 9; user = @{ login = 'someone-else' }; commit_id = $head; state = 'CHANGES_REQUESTED' }
                    )
                    ,@(
                        @{ id = 10; user = @{ login = 'reviewer' }; commit_id = 'old'; state = 'COMMENTED' }
                        @{ id = 11; user = @{ login = 'reviewer' }; commit_id = $head; state = 'COMMENTED' }
                    )
                )
                ,$pages
            } -ParameterFilter { $Endpoint -like '*/reviews?*' }
            $items = @(Get-PullRequestFeedback $registration $request @{})
            $items.Count | Should -Be 2
            $items[0].reviewId | Should -Be 8
            $items[1].reviewId | Should -Be 11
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

        It 'waits read-only through review when Azure release feedback is registered' {
            $registration.watchAzureRelease = $true
            $request.draft = $false
            Mock Get-PullRequestFeedback { throw 'A ready PR is outside draft feedback scope' }
            $binding = Get-RegistrationBinding $registration
            Invoke-FeedbackReconciliation $registration $binding 'registration.json' $state $path | Should -BeFalse
            Should -Invoke Invoke-CodexQueue -Exactly 0
        }

        It 'identifies a failed Azure stack step from the exact automatic release attempt' {
            $run.path = '.github/workflows/release.yml'
            $run.head_branch = 'main'
            $run.event = 'workflow_run'
            $run.run_attempt = 2
            Mock Invoke-GitHubJson { ,@(@{ workflow_runs = @($script:run) }) }
            Mock Invoke-GitHubJson {
                ,@(@{ jobs = @(@{
                    name = 'release'; conclusion = 'failure'
                    steps = @(@{ name = 'Check and reconcile the Azure application stack'; conclusion = 'failure' })
                }) })
            } -ParameterFilter { $Endpoint -like '*/attempts/2/jobs?*' }
            Mock Get-AzureReleaseReport { @{ expectedCommit = $script:head; canaryDraft = '' } }
            $item = Get-AzureReleaseFeedback $registration $head
            $item.kind | Should -Be 'azure-release-failure'
            $item.stage | Should -Be 'azure-stack'
            $item.url | Should -Be 'https://github.com/owner/project/actions/runs/21/attempts/2'
            Should -Invoke Invoke-GitHubJson -Exactly 1 -ParameterFilter { $Endpoint -like '*/attempts/2/jobs?*' }
        }

        It 'ignores a branch-dispatched Azure canary and waits for the newest automatic run' {
            $run.path = '.github/workflows/release.yml'
            $run.head_branch = 'main'
            $script:canary = $run.Clone()
            $canary.id = 23
            $canary.event = 'workflow_dispatch'
            $run.event = 'workflow_run'
            $script:latest = $run.Clone()
            $latest.id = 22
            $latest.status = 'in_progress'
            Mock Invoke-GitHubJson { ,@(@{ workflow_runs = @($script:canary, $script:latest, $script:run) }) }
            @(Get-AzureReleaseFeedback $registration $head).Count | Should -Be 0
        }

        It 'does not report a green workflow when Azure deployment and telemetry were skipped' {
            $run.path = '.github/workflows/release.yml'
            $run.head_branch = 'main'
            $run.event = 'workflow_run'
            $run.conclusion = 'success'
            Mock Invoke-GitHubJson { ,@(@{ workflow_runs = @($script:run) }) }
            Mock Invoke-GitHubJson {
                ,@(@{ jobs = @(@{ name = 'Verify live workbook telemetry'; conclusion = 'skipped' }) })
            } -ParameterFilter { $Endpoint -like '*/attempts/*/jobs?*' }
            Mock Get-AzureReleaseReport { throw 'Skipped attempts do not have positive Azure evidence' }
            @(Get-AzureReleaseFeedback $registration $head).Count | Should -Be 0
        }

        It 'skips a newer failed wrapper whose report targets another commit' {
            $run.path = '.github/workflows/release.yml'
            $run.head_branch = 'main'
            $run.event = 'workflow_run'
            $script:wrapper = $run.Clone()
            $wrapper.id = 22
            Mock Invoke-GitHubJson { ,@(@{ workflow_runs = @($script:wrapper, $script:run) }) }
            Mock Invoke-GitHubJson { ,@(@{ jobs = @() }) } -ParameterFilter { $Endpoint -like '*/attempts/*/jobs?*' }
            Mock Get-AzureReleaseReport { @{ expectedCommit = $script:head } }
            Mock Get-AzureReleaseReport { @{ expectedCommit = ('4' * 40) } } -ParameterFilter { $RunId -eq 22 }
            (Get-AzureReleaseFeedback $registration $head).runId | Should -Be 21
            Should -Invoke Write-FeedbackRecord -Exactly 1 -ParameterFilter { $Record.outcome -ceq 'unbound-release' }
        }

        It 'verifies a telemetry-only retry with the exact report retained by that run' {
            $run.path = '.github/workflows/release.yml'
            $run.head_branch = 'main'
            $run.event = 'workflow_run'
            $run.conclusion = 'success'
            $run.run_attempt = 2
            Mock Invoke-GitHubJson { ,@(@{ workflow_runs = @($script:run) }) }
            Mock Invoke-GitHubJson {
                ,@(@{ jobs = @(@{
                    name = 'Verify live workbook telemetry'; conclusion = 'success'
                    steps = @(
                        @{ name = 'Confirm the deployed commit still serves traffic'; conclusion = 'success' }
                        @{ name = 'Verify fresh API and PostgreSQL workbook telemetry'; conclusion = 'success' }
                    )
                }) })
            } -ParameterFilter { $Endpoint -like '*/attempts/2/jobs?*' }
            $script:releaseReport = @{
                expectedCommit = $head; publishAndReadiness = 'success'; verifyPublishedCommit = 'success'
                stackReconciliation = 'success'; canaryDraft = ''
            }
            Mock Get-AzureReleaseReport { $script:releaseReport }
            (Get-AzureReleaseFeedback $registration $head).kind | Should -Be 'azure-release-success'
            $releaseReport.verifyLiveTarget = 'failure'
            @(Get-AzureReleaseFeedback $registration $head).Count | Should -Be 0
            $releaseReport.verifyLiveTarget = 'success'
            $releaseReport.Remove('stackReconciliation')
            (Get-AzureReleaseFeedback $registration $head).kind | Should -Be 'azure-release-success'
            $releaseReport.expectedCommit = '7' * 40
            @(Get-AzureReleaseFeedback $registration $head).Count | Should -Be 0
        }

        It 'verifies the renamed Azure release health job after both live checks succeed' {
            $run.path = '.github/workflows/release.yml'
            $run.head_branch = 'main'
            $run.event = 'workflow_run'
            $run.conclusion = 'success'
            Mock Invoke-GitHubJson { ,@(@{ workflow_runs = @($script:run) }) }
            Mock Invoke-GitHubJson {
                ,@(@{ jobs = @(@{
                    name = 'Verify live Azure release health'; conclusion = 'success'
                    steps = @(
                        @{ name = 'Confirm the deployed commit still serves traffic'; conclusion = 'success' }
                        @{ name = 'Check startup, application logs and HTTP responses'; conclusion = 'success' }
                    )
                }) })
            } -ParameterFilter { $Endpoint -like '*/attempts/*/jobs?*' }
            Mock Get-AzureReleaseReport {
                @{ expectedCommit = $script:head; publishAndReadiness = 'success'
                    verifyPublishedCommit = 'success'; verifyLiveTarget = 'success' }
            }

            (Get-AzureReleaseFeedback $registration $head).kind | Should -Be 'azure-release-success'
        }

        It 'does not accept the previous workbook step as evidence for the renamed release health job' {
            $run.path = '.github/workflows/release.yml'
            $run.head_branch = 'main'
            $run.event = 'workflow_run'
            $run.conclusion = 'success'
            Mock Invoke-GitHubJson { ,@(@{ workflow_runs = @($script:run) }) }
            Mock Invoke-GitHubJson {
                ,@(@{ jobs = @(@{
                    name = 'Verify live Azure release health'; conclusion = 'success'
                    steps = @(
                        @{ name = 'Confirm the deployed commit still serves traffic'; conclusion = 'success' }
                        @{ name = 'Verify fresh API and PostgreSQL workbook telemetry'; conclusion = 'success' }
                    )
                }) })
            } -ParameterFilter { $Endpoint -like '*/attempts/*/jobs?*' }
            Mock Get-AzureReleaseReport { throw 'Mismatched job and step names do not prove Azure release health' }

            @(Get-AzureReleaseFeedback $registration $head).Count | Should -Be 0
        }

        It 'attributes a failed Azure release health check to telemetry' {
            $run.path = '.github/workflows/release.yml'
            $run.head_branch = 'main'
            $run.event = 'workflow_run'
            $run.conclusion = 'failure'
            Mock Invoke-GitHubJson { ,@(@{ workflow_runs = @($script:run) }) }
            Mock Invoke-GitHubJson {
                ,@(@{ jobs = @(@{
                    name = 'Verify live Azure release health'; conclusion = 'failure'
                    steps = @(@{ name = 'Check startup, application logs and HTTP responses'; conclusion = 'failure' })
                }) })
            } -ParameterFilter { $Endpoint -like '*/attempts/*/jobs?*' }
            Mock Get-AzureReleaseReport { @{ expectedCommit = $script:head } }

            $item = Get-AzureReleaseFeedback $registration $head
            $item.kind | Should -Be 'azure-release-failure'
            $item.stage | Should -Be 'telemetry'
        }

        It 'keeps the existing ledger identity when Azure feedback remains disabled' {
            $before = Get-RegistrationBinding $registration
            $registration.watchAzureRelease = $false
            (Get-RegistrationBinding $registration) | Should -BeExactly $before
        }

        It 'does not dispatch release feedback after main advances' {
            $script:request.merged_at = '2026-12-10T00:00:00Z'
            $script:request.merge_commit_sha = $head
            $script:reads = 0
            Mock Get-GitHubObject {
                $script:reads++
                if ($script:reads -eq 1) { return @{ object = @{ sha = $script:head } } }
                @{ object = @{ sha = ('4' * 40) } }
            }
            Mock Get-AzureReleaseFeedback { $script:feedback }
            $binding = Get-RegistrationBinding $registration
            Read-MergedRelease $registration $binding 'registration.json' $state $path | Should -BeTrue
            Should -Invoke Write-FeedbackRecord -Exactly 1 -ParameterFilter { $Record.outcome -ceq 'superseded-release' }
            Should -Invoke Invoke-CodexQueue -Exactly 0
        }

        It 'routes Azure evidence with no mutation authority even when draft repairs were enabled' {
            $feedback.kind = 'azure-release-failure'
            $feedback.stage = 'telemetry'
            $feedback.runId = 21
            $feedback.attempt = 2
            Send-CodexFeedback $registration $feedback $state $path
            Should -Invoke Invoke-CodexQueue -Exactly 1 -ParameterFilter {
                $Message -like '*attempt 2, stage telemetry*' -and
                $Message -like '*products-release-test-results*' -and
                $Message -like '*no authority to retry a workflow, deploy, edit, or mutate Azure*'
            }
        }
    }
}
