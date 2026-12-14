BeforeAll {
    $healthScript = Join-Path $PSScriptRoot '../Verify-ReleaseTelemetry.ps1'
    $scope = '/subscriptions/aaaa0a0a-bb1b-cc2c-dd3d-eeeeee4e4e4e/resourceGroups/rg-products-live/providers'
    $appResourceId = "$scope/Microsoft.Web/sites/app-products-dev-live"
    $insightsId = "$scope/Microsoft.Insights/components/appi-products-dev-live"
    $workbookId = "$scope/Microsoft.Insights/workbooks/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"
    $workspaceId = "$scope/Microsoft.OperationalInsights/workspaces/products"
    $workspaceCustomerId = '00000000-0000-0000-0000-000000000001'
    $commit = 'a' * 40
    $columns = 'HostHealthProbes', 'HostVersionProbes', 'AppVersionProbes', 'HostErrors', 'ApplicationErrors', 'UnexpectedHttpResponses'

    function az {
        $global:LASTEXITCODE = 0
        'mock-token'
    }
}

Describe 'Azure release health verification' {
    BeforeEach {
        $started = [DateTimeOffset]::UtcNow.AddMinutes(-3)
        $inputs = @{
            AppUrl = 'https://app-products-dev-live.azurewebsites.net'
            WorkbookResourceId = $workbookId
            AppResourceId = $appResourceId
            InsightsResourceId = $insightsId
            DeploymentStarted = $started
            ExpectedCommit = $commit
            ObservationSeconds = 1
            IngestionGraceSeconds = 1
            RetryDelaySeconds = 1
            MaxAttempts = 2
        }
        $queryState = @{
            Calls = [System.Collections.Generic.List[object]]::new()
            Probes = [System.Collections.Generic.List[object]]::new()
            Rows = [System.Collections.Generic.List[object]]::new()
            SleepCount = 0
        }

        Mock Start-Sleep { $queryState.SleepCount++ }
        Mock Invoke-WebRequest {
            $queryState.Probes.Add(@{
                Uri = [uri]$Uri
                UserAgent = $UserAgent
                Trace = $Headers['traceparent']
                PriorWaits = $queryState.SleepCount
            })
            if ([uri]::new("$Uri").AbsolutePath -eq '/health') {
                return @{ StatusCode = 200; Content = 'Healthy' }
            }
            @{ StatusCode = 200; Content = (@{ commitSha = $commit } | ConvertTo-Json -Compress) }
        }
        Mock Invoke-RestMethod {
            @{ properties = @{ sourceId = $workspaceId } }
        } -ParameterFilter { $Uri -like '*/workbooks/*' }
        Mock Invoke-RestMethod {
            @{ properties = @{ customerId = $workspaceCustomerId } }
        } -ParameterFilter { $Uri -like '*management.azure.com*/workspaces/*' }
        Mock Invoke-RestMethod {
            $queryState.Calls.Add(($Body | ConvertFrom-Json))
            $row = if ($queryState.Rows.Count) {
                $queryState.Rows[[Math]::Min($queryState.Calls.Count - 1, $queryState.Rows.Count - 1)]
            } else {
                @(1, 1, 1, 0, 0, 0)
            }
            @{
                tables = @(@{
                    name = 'PrimaryResult'
                    columns = @($columns | ForEach-Object { @{ name = $_; type = 'long' } })
                    rows = @(, $row)
                })
            }
        } -ParameterFilter { $Uri -like 'https://api.loganalytics.io/*' }
    }

    It 'queries the release from deployment start and retries telemetry ingestion within the same window' {
        $queryState.Rows.Add(@(0, 0, 0, 0, 0, 0))
        $queryState.Rows.Add(@(1, 1, 1, 0, 0, 0))

        & $healthScript @inputs

        Should -Invoke Start-Sleep -Exactly -Times 3
        Should -Invoke Invoke-WebRequest -Exactly -Times 2 -ParameterFilter {
            $MaximumRedirection -eq 0 -and !$Headers.ContainsKey('X-API-Key')
        }
        @($queryState.Probes.PriorWaits | Sort-Object -Unique) | Should -Be 1
        $queryState.Calls.Count | Should -Be 2
        $queryState.Calls[0].timespan | Should -BeExactly $queryState.Calls[1].timespan
        [DateTimeOffset]($queryState.Calls[0].timespan -split '/')[0] | Should -Be $started
        $queryState.Calls[0].query | Should -Match ([regex]::Escape($appResourceId))
        $queryState.Calls[0].query | Should -Match ([regex]::Escape($insightsId))
        $queryState.Calls[0].query | Should -Match ([regex]::Escape($queryState.Probes[0].UserAgent))
        $queryState.Calls[0].query | Should -Match ([regex]::Escape(($queryState.Probes[1].Trace -split '-')[1]))
    }

    It 'counts host startup records, application exceptions and server errors without counting routine client responses' {
        & $healthScript @inputs

        $query = $queryState.Calls[0].query
        foreach ($table in 'AppServiceConsoleLogs', 'AppServicePlatformLogs', 'AppServiceHTTPLogs', 'AppExceptions', 'AppTraces', 'AppRequests') {
            $query | Should -Match $table
        }
        $query | Should -Match 'host failed to start'
        $query | Should -Match 'SeverityLevel\s*>=\s*3'
        $query | Should -Match 'between\s*\(500\s*\.\.\s*599\)'
        $query | Should -Not -Match 'Success\s*==\s*false'
    }

    It 'fails on <Reason> even if some probe telemetry has not arrived' -ForEach @(
        @{ Reason = 'host startup errors'; Row = @(0, 0, 0, 1, 0, 0); Summary = 'host=1' }
        @{ Reason = 'application exceptions or errors'; Row = @(0, 0, 0, 0, 2, 0); Summary = 'application=2' }
        @{ Reason = 'unexpected HTTP responses'; Row = @(0, 0, 0, 0, 0, 3); Summary = 'HTTP=3' }
    ) {
        $queryState.Rows.Add($Row)
        { & $healthScript @inputs } | Should -Throw "*$Summary*"
        $queryState.Calls.Count | Should -Be 1
    }

    It 'does not treat a quiet error stream as success without both host and application probe evidence' -ForEach @(
        @{ Row = @(1, 1, 0, 0, 0, 0) }
        @{ Row = @(0, 0, 1, 0, 0, 0) }
    ) {
        $queryState.Rows.Add($Row)
        { & $healthScript @inputs } | Should -Throw '*telemetry*missing*'
        $queryState.Calls.Count | Should -Be 2
    }

    It 'fails when <Path> returns unexpected HTTP <Status>' -ForEach @(
        @{ Path = '/health'; Status = 503 }
        @{ Path = '/version'; Status = 302 }
    ) {
        $queryState.FailurePath = $Path
        $queryState.FailureStatus = $Status
        Mock Invoke-WebRequest { @{ StatusCode = $queryState.FailureStatus; Content = '' } } -ParameterFilter {
            ([uri]$Uri).AbsolutePath -eq $queryState.FailurePath
        }
        { & $healthScript @inputs } | Should -Throw "*$Path*HTTP $Status*"
        $queryState.Calls.Count | Should -Be 0
    }

    It 'fails if the health probe returns an unexpected body' {
        Mock Invoke-WebRequest { @{ StatusCode = 200; Content = 'Unhealthy' } } -ParameterFilter { $Uri -like '*/health' }
        { & $healthScript @inputs } | Should -Throw '*/health*Healthy*'
        $queryState.Calls.Count | Should -Be 0
    }

    It 'fails if the version probe returns a different revision' {
        Mock Invoke-WebRequest { @{ StatusCode = 200; Content = '{"commitSha":"previous"}' } } -ParameterFilter { $Uri -like '*/version' }
        { & $healthScript @inputs } | Should -Throw '*/version*expected commit*'
        $queryState.Calls.Count | Should -Be 0
    }

    It 'fails closed on a malformed count or partial query result' -ForEach @(
        @{ Partial = $true }
        @{ Partial = $false }
    ) {
        $queryState.Partial = $Partial
        Mock Invoke-RestMethod {
            $reply = @{
                tables = @(@{
                    name = 'PrimaryResult'
                    columns = @($columns | ForEach-Object { @{ name = $_; type = 'long' } })
                    rows = if ($queryState.Partial) { @(, @(1, 1, 1, 0, 0, 0)) } else { @(, @(1, 1, 1, 0, 0, $null)) }
                })
            }
            if ($queryState.Partial) { $reply.error = @{ code = 'PartialError' } }
            $reply
        } -ParameterFilter { $Uri -like 'https://api.loganalytics.io/*' }

        { & $healthScript @inputs } | Should -Throw '*invalid or incomplete*'
    }

    It 'retries a transient query timeout and fails if the attempt budget is exhausted' {
        Mock Invoke-RestMethod {
            throw [System.TimeoutException]::new('Log query timed out.')
        } -ParameterFilter { $Uri -like 'https://api.loganalytics.io/*' }

        { & $healthScript @inputs } | Should -Throw '*telemetry*missing*'
        Should -Invoke Invoke-RestMethod -Exactly -Times 2 -ParameterFilter { $Uri -like 'https://api.loganalytics.io/*' }
    }

    It 'rejects cleartext URLs before network access' {
        $inputs.AppUrl = 'http://app-products-dev-live.azurewebsites.net'
        { & $healthScript @inputs } | Should -Throw '*HTTPS*'
        Should -Invoke Invoke-RestMethod -Exactly -Times 0
        Should -Invoke Invoke-WebRequest -Exactly -Times 0
    }

    It 'rejects a future deployment window before network access' {
        $inputs.DeploymentStarted = [DateTimeOffset]::UtcNow.AddHours(1)
        { & $healthScript @inputs } | Should -Throw '*DeploymentStarted*'
        Should -Invoke Invoke-RestMethod -Exactly -Times 0
        Should -Invoke Invoke-WebRequest -Exactly -Times 0
    }
}
