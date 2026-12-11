BeforeAll {
    $scriptPath = Join-Path $PSScriptRoot '../Verify-ReleaseTelemetry.ps1'
    $workspaceId = '/subscriptions/sub/resourceGroups/rg/providers/Microsoft.OperationalInsights/workspaces/products'
    $workbookId = '/subscriptions/sub/resourceGroups/rg/providers/Microsoft.Insights/workbooks/products'
    $postgresId = '/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg/providers/Microsoft.DBforPostgreSQL/flexibleServers/psql-products-test'
    $paneTitles = 'API requests and failures', 'PostgreSQL CPU, memory and storage', 'PostgreSQL active and failed connections'
    function az {
        $global:LASTEXITCODE = 0
        'mock-token'
    }
}

Describe 'Post-release workbook telemetry' {
    BeforeEach {
        $previousProbeKey = $env:PRODUCTS_TELEMETRY_API_KEY
        $env:PRODUCTS_TELEMETRY_API_KEY = 'a' * 64
        $queryState = @{ Calls = 0; Starts = [System.Collections.Generic.List[string]]::new() }
        Mock Start-Sleep {}
        Mock Invoke-WebRequest { @{ StatusCode = 404 } }
        Mock Invoke-RestMethod {
            $items = foreach ($title in $paneTitles) {
                @{ content = @{ title = $title; query = $title; crossComponentResources = @($workspaceId) } }
            }
            @{ properties = @{ sourceId = $workspaceId; serializedData = (@{ items = @($items) } | ConvertTo-Json -Depth 5) } }
        } -ParameterFilter { $Uri -like '*/workbooks/*' }
        Mock Invoke-RestMethod {
            @{ properties = @{ customerId = '00000000-0000-0000-0000-000000000001' } }
        } -ParameterFilter { $Uri -like '*management.azure.com*/workspaces/*' }
        Mock Invoke-RestMethod {
            $queryState.Calls++
            $queryState.Starts.Add((($Body | ConvertFrom-Json).timespan -split '/')[0])
            if ($queryState.Calls -le 3) { return @{ tables = @(@{ rows = @() }) } }
            @{ tables = @(@{ rows = @(@('observed')) }) }
        } -ParameterFilter { $Uri -like 'https://api.loganalytics.io/*' }
    }

    AfterEach {
        $env:PRODUCTS_TELEMETRY_API_KEY = $previousProbeKey
    }

    It 'retries empty panes and uses a fixed freshness start for every query' {
        & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId -MaxAttempts 2 -RetryDelaySeconds 1
        Should -Invoke Invoke-WebRequest -Exactly 1 -ParameterFilter {
            "$Uri" -eq 'https://products.example/api/products/-1' -and $Headers -and
                $Headers['X-API-Key'] -ceq ('a' * 64) -and $MaximumRedirection -eq 0
        }
        Should -Invoke Start-Sleep -Exactly 1
        Should -Invoke Invoke-RestMethod -Exactly 6 -ParameterFilter { $Uri -like 'https://api.loganalytics.io/*' }
        $queryState.Calls | Should -Be 6
        @($queryState.Starts | Sort-Object -Unique).Count | Should -Be 1
        ([DateTimeOffset]$queryState.Starts[0]) | Should -BeGreaterThan ([DateTimeOffset]::UtcNow.AddMinutes(-1))
    }

    It 'fails when an expected pane remains empty' {
        { & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId -MaxAttempts 1 } |
            Should -Throw '*No fresh telemetry*'
    }

    It 'records fresh native metrics alongside workbook results after ignoring pre-probe samples' {
        $queryState.NativeRanges = [System.Collections.Generic.List[string]]::new()
        Mock Invoke-RestMethod {
            $queryState.NativeRanges.Add([Uri]::UnescapeDataString((([Uri]$Uri).Query -split 'timespan=', 2)[1]))
            $now = [DateTimeOffset]::UtcNow
            $seen = if ($queryState.NativeRanges.Count -eq 1) { $now.AddSeconds(-30).ToString('o') } else { $now.AddSeconds(1).ToString('o') }
            @{ value = @(
                @{ name = @{ value = 'cpu_percent' }; timeseries = @(@{ data = @(@{ timeStamp = $seen; average = 0 }) }) }
                @{ name = @{ value = 'active_connections' }; timeseries = @(@{ data = @(@{ timeStamp = $seen; average = 1 }) }) }
            ) }
        } -ParameterFilter { $Uri -like '*/providers/Microsoft.Insights/metrics?*' }
        $result = & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId -PostgresResourceId $postgresId -MaxAttempts 2 6>&1
        ($result -join " ") | Should -Match 'Fresh native PostgreSQL metrics first observed'
        ($result -join " ") | Should -Match 'Fresh API and PostgreSQL telemetry verified'
        Should -Invoke Invoke-RestMethod -Exactly 2 -ParameterFilter {
            $Uri -like '*/providers/Microsoft.Insights/metrics?*' -and $TimeoutSec -eq 5
        }
        $initialRange = $queryState.NativeRanges[0]
        $initialRange | Should -Match '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z/\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$'
        $nativeFrom, $nativeTo = $initialRange.Split('/')
        (([DateTimeOffset]$nativeTo) - ([DateTimeOffset]$nativeFrom)).TotalSeconds | Should -BeGreaterOrEqual 60
        (([DateTimeOffset]$queryState.Starts[0]) - ([DateTimeOffset]$nativeFrom)).TotalSeconds | Should -BeGreaterOrEqual 60
        $queryState.Calls | Should -Be 6
    }

    It 'cannot satisfy the workbook gate with native metrics' {
        Mock Invoke-RestMethod {
            $seen = [DateTimeOffset]::UtcNow.AddSeconds(1).ToString('o')
            @{ value = @(
                @{ name = @{ value = 'cpu_percent' }; timeseries = @(@{ data = @(@{ timeStamp = $seen; average = 1 }) }) }
                @{ name = @{ value = 'active_connections' }; timeseries = @(@{ data = @(@{ timeStamp = $seen; average = 1 }) }) }
            ) }
        } -ParameterFilter { $Uri -like '*/providers/Microsoft.Insights/metrics?*' }
        { & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId -PostgresResourceId $postgresId -MaxAttempts 1 } |
            Should -Throw '*No fresh telemetry*'
    }

    It 'keeps workbook evidence when the advisory native API is unavailable' {
        Mock Invoke-RestMethod { throw 'native metric read failed' } -ParameterFilter { $Uri -like '*/providers/Microsoft.Insights/metrics?*' }
        { & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId -PostgresResourceId $postgresId -MaxAttempts 2 -RetryDelaySeconds 1 } |
            Should -Not -Throw
        Should -Invoke Invoke-RestMethod -Exactly 1 -ParameterFilter { $Uri -like '*/providers/Microsoft.Insights/metrics?*' }
        $queryState.Calls | Should -Be 6
    }

    It 'waits for API telemetry indexed after the first thirty polls' {
        $queryState.ApiQueries = 0
        Mock Invoke-RestMethod {
            $query = ($Body | ConvertFrom-Json).query
            if ($query -eq 'API requests and failures') {
                $queryState.ApiQueries++
                if ($queryState.ApiQueries -le 35) { return @{ tables = @(@{ rows = @() }) } }
            }
            @{ tables = @(@{ rows = @(@('observed')) }) }
        } -ParameterFilter { $Uri -like 'https://api.loganalytics.io/*' }

        & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId

        $queryState.ApiQueries | Should -Be 36
        Should -Invoke Start-Sleep -Exactly 35
    }

    It 'sends a fresh authenticated probe when the first request record is dropped' {
        $queryState.Probes = 0
        $queryState.ApiQueries = 0
        Mock Invoke-WebRequest {
            $queryState.Probes++
            @{ StatusCode = 404 }
        }
        Mock Invoke-RestMethod {
            $request = $Body | ConvertFrom-Json
            $queryState.Starts.Add(($request.timespan -split '/')[0])
            if ($request.query -eq 'API requests and failures') {
                $queryState.ApiQueries++
                if ($queryState.Probes -lt 2) { return @{ tables = @(@{ rows = @() }) } }
            }
            @{ tables = @(@{ rows = @(@('observed')) }) }
        } -ParameterFilter { $Uri -like 'https://api.loganalytics.io/*' }

        & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId -MaxAttempts 6

        $queryState.ApiQueries | Should -Be 6
        @($queryState.Starts | Sort-Object -Unique).Count | Should -Be 1
        Should -Invoke Invoke-WebRequest -Exactly 2 -ParameterFilter {
            "$Uri" -eq 'https://products.example/api/products/-1' -and
                $Headers['X-API-Key'] -ceq ('a' * 64) -and $MaximumRedirection -eq 0
        }
    }

    It 'retries a timed-out API probe before checking fresh telemetry' {
        $queryState.Probes = 0
        Mock Invoke-WebRequest {
            $queryState.Probes++
            if ($queryState.Probes -eq 1) {
                throw [System.Threading.Tasks.TaskCanceledException]::new(
                    'The request exceeded HttpClient.Timeout.', [System.TimeoutException]::new())
            }
            @{ StatusCode = 404 }
        }

        & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId -MaxAttempts 2 -RetryDelaySeconds 1

        Should -Invoke Invoke-WebRequest -Exactly 2 -ParameterFilter { $TimeoutSec -eq 30 -and $MaximumRedirection -eq 0 }
        Should -Invoke Start-Sleep -Exactly 2
        $queryState.Calls | Should -Be 6
    }

    It 'bounds repeated API probe timeouts before failing' {
        Mock Invoke-WebRequest { throw [System.TimeoutException]::new('The request exceeded the client timeout.') }

        { & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId -RetryDelaySeconds 1 } |
            Should -Throw '*telemetry probe timed out after 3 attempts*'

        Should -Invoke Invoke-WebRequest -Exactly 3
        Should -Invoke Start-Sleep -Exactly 2
        $queryState.Calls | Should -Be 0
    }

    It 'fails immediately when the API probe receives HTTP <Code>' -ForEach @(
        @{ Code = 401 }
        @{ Code = 403 }
    ) {
        Mock Invoke-WebRequest { @{ StatusCode = $Code } }

        { & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId } |
            Should -Throw "*telemetry probe returned HTTP $Code*"

        Should -Invoke Invoke-WebRequest -Exactly 1
        Should -Invoke Start-Sleep -Exactly 0
        $queryState.Calls | Should -Be 0
    }

    It 'retries a <Kind> timeout without skipping the other panes' -TestCases @(
        @{ Kind = 'client' }
        @{ Kind = 'gateway' }
    ) {
        param($Kind)
        $queryState.Failure = if ($Kind -eq 'client') {
            [System.Threading.Tasks.TaskCanceledException]::new(
                'The request exceeded HttpClient.Timeout.', [System.TimeoutException]::new())
        } else {
            $response = [System.Net.Http.HttpResponseMessage]::new([System.Net.HttpStatusCode]::GatewayTimeout)
            [Microsoft.PowerShell.Commands.HttpResponseException]::new('Gateway timeout', $response)
        }
        Mock Invoke-RestMethod {
            $queryState.Calls++
            $queryState.Starts.Add((($Body | ConvertFrom-Json).timespan -split '/')[0])
            if ($queryState.Calls -eq 1) { throw $queryState.Failure }
            @{ tables = @(@{ rows = @(@('observed')) }) }
        } -ParameterFilter { $Uri -like 'https://api.loganalytics.io/*' }

        & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId -MaxAttempts 2 -RetryDelaySeconds 1

        Should -Invoke Start-Sleep -Exactly 1
        $queryState.Calls | Should -Be 6
        @($queryState.Starts | Sort-Object -Unique).Count | Should -Be 1
    }

    It 'fails with the timed-out pane after exhausting the configured attempts' {
        Mock Invoke-RestMethod {
            $query = ($Body | ConvertFrom-Json).query
            if ($query -eq 'PostgreSQL active and failed connections') {
                throw [System.TimeoutException]::new('The request exceeded the client timeout.')
            }
            @{ tables = @(@{ rows = @(@('observed')) }) }
        } -ParameterFilter { $Uri -like 'https://api.loganalytics.io/*' }

        { & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId -MaxAttempts 2 -RetryDelaySeconds 1 } |
            Should -Throw '*after 2 attempts*PostgreSQL active and failed connections (query timed out)*'

        Should -Invoke Start-Sleep -Exactly 1
        Should -Invoke Invoke-RestMethod -Exactly 6 -ParameterFilter { $Uri -like 'https://api.loganalytics.io/*' }
    }

    It 'fails immediately when Log Analytics denies access' {
        Mock Invoke-RestMethod {
            $response = [System.Net.Http.HttpResponseMessage]::new([System.Net.HttpStatusCode]::Forbidden)
            throw [Microsoft.PowerShell.Commands.HttpResponseException]::new('Forbidden', $response)
        } -ParameterFilter { $Uri -like 'https://api.loganalytics.io/*' }

        { & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId -MaxAttempts 2 -RetryDelaySeconds 1 } |
            Should -Throw '*Forbidden*'

        Should -Invoke Start-Sleep -Exactly 0
        Should -Invoke Invoke-RestMethod -Exactly 1 -ParameterFilter { $Uri -like 'https://api.loganalytics.io/*' }
    }

    It 'requires a well-formed probe key before making requests' {
        Remove-Item Env:PRODUCTS_TELEMETRY_API_KEY
        { & $scriptPath -AppUrl 'https://products.example' -WorkbookResourceId $workbookId } |
            Should -Throw '*telemetry API key*'
        Should -Invoke Invoke-RestMethod -Exactly 0
        Should -Invoke Invoke-WebRequest -Exactly 0
    }

    It 'rejects cleartext probe URLs before making requests' {
        { & $scriptPath -AppUrl 'http://products.example' -WorkbookResourceId $workbookId } |
            Should -Throw '*HTTPS*'
        Should -Invoke Invoke-RestMethod -Exactly 0
        Should -Invoke Invoke-WebRequest -Exactly 0
    }
}
