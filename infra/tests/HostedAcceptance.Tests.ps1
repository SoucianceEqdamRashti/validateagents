BeforeAll {
    $runner = Join-Path $PSScriptRoot '../../scripts/Invoke-HostedAcceptance.ps1'
    $endpoint = 'http://127.0.0.1:8080'
    $key = 'a' * 64
    $cases = @'
[{"id":"AZURE-DELETE","requirement":"PROD-DELETE","steps":[{"action":"create","status":201},{"action":"read","status":200},{"action":"update","status":204,"precondition":"current"},{"action":"read","status":200},{"action":"delete","status":401,"anonymous":true,"precondition":"stale"},{"action":"delete","status":204,"precondition":"current"}]}]
'@
    $keyedCase = @'
[{"id":"KEYED-CREATE","requirement":"PROD-09-REPLAY","kind":"keyed-create","steps":[{"action":"create","status":201},{"action":"read","status":200},{"action":"replay","status":201},{"action":"conflict","status":409},{"action":"anonymous-replay","status":401},{"action":"read","status":200}]}]
'@
}

Describe 'Hosted acceptance PowerShell runner' {
    BeforeEach {
        $script:fixtureName = $null
        $script:readCount = 0
        Mock Invoke-WebRequest {
            switch ($Method) {
                POST {
                    $script:fixtureName = ($Body | ConvertFrom-Json).name
                    @{ StatusCode = 201; Content = '{"id":42}'; Headers = @{} }
                }
                GET {
                    $script:readCount++
                    @{
                        StatusCode = 200
                        Content = @{ id = 42; name = $script:fixtureName; price = $script:readCount } | ConvertTo-Json
                        Headers = @{ ETag = '"version-' + $script:readCount + '"' }
                    }
                }
                PUT { @{ StatusCode = 204 } }
                DELETE {
                    if ($Headers.ContainsKey('X-API-Key')) { @{ StatusCode = 204 } }
                    else { @{ StatusCode = 401 } }
                }
            }
        }
        $output = Join-Path $TestDrive 'preview-acceptance.json'
    }

    It 'Uses the fixture ETags and omits the probe key for anonymous requests' {
        & $runner -OutputPath $output -Endpoint $endpoint -ApiKey $key -CasesJson $cases
        $report = Get-Content -Raw -LiteralPath $output | ConvertFrom-Json
        $report.steps.Count | Should -Be 6
        @($report.steps | Where-Object { !$_.passed }).Count | Should -Be 0
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly -ParameterFilter {
            $Method -eq 'DELETE' -and !$Headers.ContainsKey('X-API-Key') -and
            $Headers['If-Match'] -ceq '"version-1"' -and $Uri.AbsolutePath -ceq '/api/products/42'
        }
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly -ParameterFilter {
            $Method -eq 'DELETE' -and $Headers.ContainsKey('X-API-Key') -and
            $Headers['If-Match'] -ceq '"version-2"' -and $MaximumRedirection -eq 0
        }
    }

    It 'uses the generated key for creation, replay, conflict and anonymous replay' {
        Mock Invoke-WebRequest {
            $payload = $Body | ConvertFrom-Json
            $requestKey = $Headers['Idempotency-Key']
            if ($requestKey -cnotmatch '^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$') {
                throw 'Expected a canonical UUID v4.'
            }
            if ($null -eq $script:fixtureName) {
                $script:fixtureName = $payload.name
                $script:fixtureKey = $requestKey
            }
            if ($requestKey -cne $script:fixtureKey -or $payload.name -cne $script:fixtureName) {
                throw 'Expected the original key and fixture.'
            }
            if (!$Headers.ContainsKey('X-API-Key')) { return @{ StatusCode = 401 } }
            if ($payload.price -eq 2) { return @{ StatusCode = 409 } }
            $result = @{ id = 42; name = $script:fixtureName; price = 1 }
            @{ StatusCode = 201; Content = ($result | ConvertTo-Json); Headers = @{ Location = '/api/products/42' } }
        } -ParameterFilter { $Method -ceq 'POST' -and $Uri.AbsolutePath -ceq '/api/products' }
        Mock Invoke-WebRequest {
            $result = @{ id = 42; name = $script:fixtureName; price = 1 }
            @{ StatusCode = 200; Content = ($result | ConvertTo-Json); Headers = @{ ETag = '"version-1"' } }
        } -ParameterFilter { $Method -ceq 'GET' -and $Uri.AbsolutePath -ceq '/api/products/42' }

        try {
            & $runner -OutputPath $output -Endpoint $endpoint -ApiKey $key -CasesJson $keyedCase
        } catch {
            if (Test-Path -LiteralPath $output) { Get-Content -Raw -LiteralPath $output | Write-Host }
            throw
        }

        $json = Get-Content -Raw -LiteralPath $output
        $report = $json | ConvertFrom-Json
        ($report.steps.observed -join ',') | Should -Be '201,200,201,409,401,200'
        $json.Contains($script:fixtureKey) | Should -BeFalse
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly -ParameterFilter {
            $Method -ceq 'POST' -and !$Headers.ContainsKey('X-API-Key') -and ($Body | ConvertFrom-Json).price -eq 1
        }
    }

    It 'fails and records a mismatched replay <mismatch>' -ForEach @(
        @{ mismatch = 'ID'; replayResponse = {
            $payload = $Body | ConvertFrom-Json
            $result = @{ id = 43; name = $payload.name; price = 1 }
            @{ StatusCode = 201; Content = ($result | ConvertTo-Json); Headers = @{ Location = '/api/products/42' } }
        } }
        @{ mismatch = 'Location'; replayResponse = {
            $payload = $Body | ConvertFrom-Json
            $result = @{ id = 42; name = $payload.name; price = 1 }
            @{ StatusCode = 201; Content = ($result | ConvertTo-Json); Headers = @{ Location = '/api/products/43' } }
        } }
    ) {
        Mock Invoke-WebRequest {
            $payload = $Body | ConvertFrom-Json
            $script:fixtureName = $payload.name
            $result = @{ id = 42; name = $payload.name; price = 1 }
            @{ StatusCode = 201; Content = ($result | ConvertTo-Json); Headers = @{ Location = '/api/products/42' } }
        } -ParameterFilter { $Method -ceq 'POST' -and $null -eq $script:fixtureName }
        Mock Invoke-WebRequest $replayResponse -ParameterFilter { $Method -ceq 'POST' -and $null -ne $script:fixtureName }

        { & $runner -OutputPath $output -Endpoint $endpoint -ApiKey $key -CasesJson $keyedCase } |
            Should -Throw '*Hosted acceptance failed*'

        $report = Get-Content -Raw -LiteralPath $output | ConvertFrom-Json
        $report.steps[0].passed | Should -BeTrue
        $report.steps[1].passed | Should -BeTrue
        $report.steps[2].passed | Should -BeFalse
        $report.steps[2].observed | Should -Be 'Request or fixture validation failed'
        $report.steps[3].observed | Should -Be 'Skipped'
    }

    It 'Verifies that HEAD matches the fixture ETag and has no body' -ForEach @(
        @{ scenario = 'valid'; passed = $true }
        @{ scenario = 'wrong tag'; passed = $false }
        @{ scenario = 'unexpected body'; passed = $false }
    ) {
        $headCase = '[{"id":"PRODUCT-HEAD","requirement":"PROD-02-HEAD-ETAG","steps":[{"action":"create","status":201},{"action":"read","status":200},{"action":"head","status":200}]}]'
        $response = switch ($scenario) {
            'valid' { { @{ StatusCode = 200; RawContentLength = 0; Headers = @{ ETag = '"version-1"' } } } }
            'wrong tag' { { @{ StatusCode = 200; RawContentLength = 0; Headers = @{ ETag = '"different"' } } } }
            'unexpected body' { { @{ StatusCode = 200; RawContentLength = 1; Headers = @{ ETag = '"version-1"' } } } }
        }
        Mock Invoke-WebRequest $response -ParameterFilter { $Method -eq 'HEAD' }

        if ($passed) {
            & $runner -OutputPath $output -Endpoint $endpoint -ApiKey $key -CasesJson $headCase
        } else {
            { & $runner -OutputPath $output -Endpoint $endpoint -ApiKey $key -CasesJson $headCase } |
                Should -Throw '*Hosted acceptance failed*'
        }

        $report = Get-Content -Raw -LiteralPath $output | ConvertFrom-Json
        $report.steps[2].passed | Should -Be $passed
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly -ParameterFilter {
            $Method -eq 'HEAD' -and $Uri.AbsolutePath -ceq '/api/products/42'
        }
    }

    It 'verifies covered creation, invisibility and approval with separate credentials' {
        $script:approved = $false
        $approvalCase = '[{"id":"APPROVAL","requirement":"PROD-08-VISIBILITY","kind":"approval","steps":[{"action":"create","status":202},{"action":"read","status":404},{"action":"approve","status":200},{"action":"read","status":200}]}]'
        Mock Invoke-WebRequest {
            $script:fixtureName = ($Body | ConvertFrom-Json).name
            $result = @{
                productId = 42; submissionId = '2979efe9-bee7-4565-8833-294f809fd82d'; name = $script:fixtureName
                status = 'pending'; price = 1; submittedBy = 'ci-submitter'
            }
            @{ StatusCode = 202; Content = ($result | ConvertTo-Json) }
        } -ParameterFilter { $Uri.AbsolutePath -ceq '/api/products' -and $Headers['X-API-Key'] -ceq ('b' * 64) }
        Mock Invoke-WebRequest {
            $script:approved = $true
            $result = @{ productId = 42; submissionId = '2979efe9-bee7-4565-8833-294f809fd82d'; status = 'approved'; decidedBy = 'ci-approver' }
            @{ StatusCode = 200; Content = ($result | ConvertTo-Json) }
        } -ParameterFilter {
            $Uri.AbsolutePath -ceq '/api/products/42/approvals/2979efe9-bee7-4565-8833-294f809fd82d/approve' -and
            $Headers['X-API-Key'] -ceq ('c' * 64)
        }
        Mock Invoke-WebRequest {
            if (!$script:approved) { return @{ StatusCode = 404 } }
            $result = @{ id = 42; name = $script:fixtureName; price = 1 }
            @{ StatusCode = 200; Content = ($result | ConvertTo-Json); Headers = @{ ETag = '"version-1"' } }
        } -ParameterFilter { $Method -ceq 'GET' -and $Uri.AbsolutePath -ceq '/api/products/42' }
        try {
            & $runner -OutputPath $output -Endpoint $endpoint -ApiKey $key -CasesJson $approvalCase -SubmitterKey ('b' * 64) -ApproverKey ('c' * 64)
        } catch {
            if (Test-Path -LiteralPath $output) { Get-Content -Raw -LiteralPath $output | Write-Host }
            throw
        }
        $report = Get-Content -Raw -LiteralPath $output | ConvertFrom-Json
        $report.steps.Count | Should -Be 4
        @($report.steps | Where-Object { !$_.passed }).Count | Should -Be 0
    }

    It 'Fails with case evidence before mutation when the read fixture does not match' {
        Mock Invoke-WebRequest { @{ StatusCode = 200; Content = '{"id":42,"name":"another fixture","price":1}'; Headers = @{} } } `
            -ParameterFilter { $Method -eq 'GET' }
        { & $runner -OutputPath $output -Endpoint $endpoint -ApiKey $key -CasesJson $cases } | Should -Throw
        $report = Get-Content -Raw -LiteralPath $output | ConvertFrom-Json
        $report.steps[1].passed | Should -BeFalse
        $report.steps[2].observed | Should -Be 'Skipped'
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly -ParameterFilter { $Method -in 'PUT', 'DELETE' }
    }

    It 'Rejects an endpoint outside loopback before sending credentials' {
        { & $runner -OutputPath $output -Endpoint 'https://elsewhere.test' -ApiKey $key -CasesJson $cases } | Should -Throw
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
    }

    It 'Runs loopback cases without following redirects or using a proxy' {
        & $runner -OutputPath $output -Endpoint $endpoint -ApiKey $key -CasesJson $cases
        $report = Get-Content -Raw -LiteralPath $output | ConvertFrom-Json
        @($report.steps | Where-Object { !$_.passed }).Count | Should -Be 0
        Should -Invoke Invoke-WebRequest -Times 6 -Exactly -ParameterFilter {
            $Uri.Host -ceq '127.0.0.1' -and $Uri.Port -eq 8080 -and $MaximumRedirection -eq 0 -and $NoProxy
        }
    }

    It 'Rejects <address> before sending credentials' -ForEach @(
        @{ address = 'https://127.0.0.1:8080' }
        @{ address = 'http://localhost:8080' }
        @{ address = 'http://127.0.0.1' }
        @{ address = 'http://127.0.0.1:0' }
        @{ address = 'http://127.0.0.1:65536' }
        @{ address = 'http://127.0.0.1:8080@elsewhere.test' }
        @{ address = 'http://127.0.0.1:8080/path' }
        @{ address = 'http://127.0.0.1:8080?query' }
    ) {
        { & $runner -OutputPath $output -Endpoint $address -ApiKey $key -CasesJson $cases } |
            Should -Throw '*loopback endpoint*'
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly
    }

    It 'Requires the created ID to match the deletion evidence fixture in a fresh rehearsal database' {
        { & $runner -OutputPath $output -Endpoint $endpoint -ApiKey $key -CasesJson $cases -RequireSequentialFixtures } |
            Should -Throw
        $report = Get-Content -Raw -LiteralPath $output | ConvertFrom-Json
        $report.steps[0].passed | Should -BeFalse
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly
    }

    It 'Cleans an ordinary preview fixture by its verified ID and latest strong ETag' {
        $simpleCase = '[{"id":"AZURE-READ","requirement":"PROD-READ","steps":[{"action":"create","status":201},{"action":"read","status":200}]}]'
        Mock Invoke-WebRequest {
            $script:readCount++
            @{
                StatusCode = 200
                Content = @{ id = 42; name = $script:fixtureName; price = 1 } | ConvertTo-Json
                Headers = @{ ETag = '"version-' + $script:readCount + '"' }
            }
        } -ParameterFilter { $Method -eq 'GET' }
        & $runner -OutputPath $output -Endpoint $endpoint -ApiKey $key -CasesJson $simpleCase -CleanFixtures
        $report = Get-Content -Raw -LiteralPath $output | ConvertFrom-Json
        $report.fixtureCleanup | Should -Be 'delete-acknowledged'
        Should -Invoke Invoke-WebRequest -Times 1 -Exactly -ParameterFilter {
            $Method -eq 'DELETE' -and $Headers['If-Match'] -ceq '"version-2"' -and $Uri.AbsolutePath -ceq '/api/products/42'
        }
    }

    It 'Leaves an unowned fixture untouched and fails the acceptance run' {
        $simpleCase = '[{"id":"AZURE-READ","requirement":"PROD-READ","steps":[{"action":"create","status":201},{"action":"read","status":200}]}]'
        Mock Invoke-WebRequest {
            @{ StatusCode = 200; Content = '{"id":42,"name":"different fixture","price":1}'; Headers = @{ ETag = '"version-1"' } }
        } -ParameterFilter { $Method -eq 'GET' }
        { & $runner -OutputPath $output -Endpoint $endpoint -ApiKey $key -CasesJson $simpleCase -CleanFixtures } | Should -Throw
        $report = Get-Content -Raw -LiteralPath $output | ConvertFrom-Json
        $report.fixtureCleanup | Should -Be 'failed'
        Should -Invoke Invoke-WebRequest -Times 0 -Exactly -ParameterFilter { $Method -eq 'DELETE' }
    }
}
