#Requires -Version 7.0
param(
    [string]$TlcJar,
    [string]$ResultsDirectory = 'TestResults/auth-01',
    [switch]$UpdateFixture
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$results = (New-Item -ItemType Directory -Force -Path $ResultsDirectory).FullName
$log = Join-Path $results 'tlc.log'
$stateDump = Join-Path $results 'states'
$generatedFixture = Join-Path $results 'AUTH-01.json'
$fixture = Join-Path $PSScriptRoot '../../Products.Api.Tests/Shared/Authentication/Fixtures/AUTH-01.json'
$modelDirectory = Join-Path $PSScriptRoot '../../engineering/features/AUTH-01-api-key-authentication/models/auth-01'
$expectedJarHash = '936A262061C914694DFD669A543BE24573C45D5AA0FF20A8B96B23D01E050E88'

try {
    if (!$TlcJar) {
        $TlcJar = Join-Path $results 'tla2tools.jar'
        $release = 'https://github.com/tlaplus/tlaplus/releases/download/v1.7.4/tla2tools.jar'
        Invoke-WebRequest -Uri $release -OutFile $TlcJar -TimeoutSec 60
    }
    $TlcJar = (Get-Item -LiteralPath $TlcJar).FullName
    if ((Get-FileHash -LiteralPath $TlcJar).Hash -cne $expectedJarHash) {
        throw 'TLC jar does not match the pinned SHA-256.'
    }
    $java = Get-Command java -CommandType Application | Select-Object -First 1
}
catch {
    "TLC did not run. $($_.Exception.Message)" | Set-Content -LiteralPath $log
    throw
}

$tlcArguments = @(
    '-XX:+UseParallelGC', '-Xmx512m', '-jar', $TlcJar, '-workers', '1',
    '-metadir', (Join-Path $results 'metadata'), '-dump', $stateDump, '-config', 'Auth01.cfg', 'Auth01.tla'
)
Push-Location $modelDirectory
try {
    & $java.Source @tlcArguments 2>&1 | Tee-Object -FilePath $log
    $tlcExit = $LASTEXITCODE
}
catch {
    "TLC could not complete. $($_.Exception.Message)" | Add-Content -LiteralPath $log
    throw
}
finally {
    Pop-Location
}

if ($tlcExit -ne 0 -or !(Select-String -LiteralPath $log -SimpleMatch 'Model checking completed. No error has been found.' -Quiet)) {
    if ($env:GITHUB_OUTPUT) { 'tlc=Failed' >> $env:GITHUB_OUTPUT }
    throw "AUTH-01 model checking failed (TLC exit $tlcExit)."
}
if ($env:GITHUB_OUTPUT) { 'tlc=Passed' >> $env:GITHUB_OUTPUT }

& (Join-Path $PSScriptRoot 'Export-Scenarios.ps1') -StateDump "$stateDump.dump" -OutputPath $generatedFixture
if ($UpdateFixture) {
    Copy-Item -LiteralPath $generatedFixture -Destination $fixture
    Write-Host 'Updated the checked-in AUTH-01 fixture.'
}
elseif ((Get-FileHash -LiteralPath $generatedFixture).Hash -cne (Get-FileHash -LiteralPath $fixture).Hash) {
    throw 'The checked-in AUTH-01 fixture differs from TLC output. Run Invoke-Model.ps1 -UpdateFixture.'
}
if ($env:GITHUB_OUTPUT) { 'fixture=Passed' >> $env:GITHUB_OUTPUT }
