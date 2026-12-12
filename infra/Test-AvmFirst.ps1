#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Bicep = 'bicep',
    [string]$Repository = (Split-Path -Parent $PSScriptRoot)
)
$ErrorActionPreference = 'Stop'

function ConvertFrom-AvmCatalog([string]$Content) {
    $rows = @(ConvertFrom-Csv -InputObject $Content.TrimStart([char]0xfeff))
    $fields = 'ProviderNamespace', 'ResourceType', 'ModuleName', 'ModuleStatus'
    if (!$rows.Count -or ($fields | Where-Object { $_ -cnotin $rows[0].PSObject.Properties.Name })) {
        throw 'The AVM catalog is missing required columns or rows.'
    }
    $modules = @{}
    foreach ($row in $rows) {
        if ($row.ModuleStatus -cin 'Proposed', 'Deprecated') { continue }
        if ($row.ModuleStatus -cnotin 'Available', 'Orphaned') { throw "Unrecognised AVM catalog status $($row.ModuleStatus)." }
        $type = "$($row.ProviderNamespace)/$($row.ResourceType)"
        if ($type -cnotmatch '\A[\w.]+(?:/[\w-]+)+\z' -or $row.ModuleName -cnotmatch '\Aavm/res(?:/[a-z0-9-]+)+\z') {
            throw "Invalid published resource module record for $type."
        }
        if (!$modules.ContainsKey($type)) { $modules[$type] = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal) }
        $null = $modules[$type].Add($row.ModuleName)
    }
    if (!$modules.Count) { throw 'The AVM catalog contains no published resource modules.' }
    $modules
}

function Get-AvmCatalog {
    $uri = 'https://raw.githubusercontent.com/Azure/Azure-Verified-Modules/refs/heads/main/docs/static/module-indexes/BicepResourceModules.csv'
    $client = [Net.Http.HttpClient]::new()
    $deadline = [Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds(20))
    try {
        $response = $client.GetAsync($uri, [Net.Http.HttpCompletionOption]::ResponseHeadersRead, $deadline.Token).GetAwaiter().GetResult()
        try {
            $null = $response.EnsureSuccessStatusCode()
            $stream = $response.Content.ReadAsStream($deadline.Token)
            $buffer = [byte[]]::new(2000001)
            $count = $stream.ReadAtLeastAsync([Memory[byte]]::new($buffer), $buffer.Length, $false, $deadline.Token).AsTask().GetAwaiter().GetResult()
            if ($count -ge $buffer.Length) { throw 'The AVM catalog exceeds the response size limit.' }
            [Text.Encoding]::UTF8.GetString($buffer, 0, $count)
        } finally { $response.Dispose() }
    } finally {
        $deadline.Dispose()
        $client.Dispose()
    }
}

function Read-BicepReply($Stream, [Threading.CancellationToken]$Token) {
    $header = [Collections.Generic.List[byte]]::new()
    $one = [byte[]]::new(1)
    do {
        $count = $Stream.ReadAsync($one, 0, 1, $Token).GetAwaiter().GetResult()
        if (!$count -or $header.Count -ge 1024) { throw 'Bicep returned an incomplete or oversized JSON-RPC header.' }
        $header.Add($one[0])
        $end = $header.Count
    } until ($end -ge 4 -and $header[$end-4] -eq 13 -and $header[$end-3] -eq 10 -and
        $header[$end-2] -eq 13 -and $header[$end-1] -eq 10)
    $text = [Text.Encoding]::ASCII.GetString($header.ToArray())
    if ($text -notmatch '(?im)^Content-Length:[ \t]*([0-9]+)\r?$') { throw 'Bicep JSON-RPC reply has no content length.' }
    $length = [int]$Matches[1]
    if ($length -lt 1 -or $length -gt 67108864) { throw 'Bicep JSON-RPC reply size is invalid.' }
    $body = [byte[]]::new($length)
    [void]$Stream.ReadExactlyAsync([Memory[byte]]::new($body), $Token).AsTask().GetAwaiter().GetResult()
    ConvertFrom-Json -InputObject ([Text.Encoding]::UTF8.GetString($body)) -AsHashtable
}

function Invoke-BicepRpc($Process, [int]$Id, [string]$Method, [string]$Path) {
    $payload = @{ jsonrpc = '2.0'; id = $Id; method = "bicep/$Method"; params = @{ path = $Path } } |
        ConvertTo-Json -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($payload)
    $header = [Text.Encoding]::ASCII.GetBytes("Content-Length: $($bytes.Length)" + [char]13 + [char]10 + [char]13 + [char]10)
    $deadline = [Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds(60))
    try {
        $inputStream = $Process.StandardInput.BaseStream
        [void]$inputStream.WriteAsync($header, 0, $header.Length, $deadline.Token).GetAwaiter().GetResult()
        [void]$inputStream.WriteAsync($bytes, 0, $bytes.Length, $deadline.Token).GetAwaiter().GetResult()
        [void]$inputStream.FlushAsync($deadline.Token).GetAwaiter().GetResult()
        $reply = Read-BicepReply $Process.StandardOutput.BaseStream $deadline.Token
        if ($reply.id -ne $Id -or $reply.Contains('error')) { throw "Unexpected JSON-RPC result for $Method on $Path." }
        $reply.result
    } finally { $deadline.Dispose() }
}

function Get-LocalModules([string]$Root, $Graphs, [string[]]$EntryPoints) {
    $local = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($path in $Graphs.Keys) {
        if ($path -cnotin $EntryPoints) { $null = $local.Add($path) }
        foreach ($node in $Graphs[$path]) {
            if ($node.type -cne '<module>' -or $node.relativePath -cmatch '^(br|ts)[:/]') { continue }
            $basePath = Split-Path -Parent (Join-Path $Root $path)
            $target = [IO.Path]::GetRelativePath($Root, [IO.Path]::GetFullPath($node.relativePath, $basePath)).Replace('\', '/')
            if ($target -match '^\.\.(?:/|$)' -or [IO.Path]::IsPathRooted($target) -or
                (!$Graphs.Contains($target) -and ($target -notmatch '\.json$' -or
                    !(Test-Path -LiteralPath (Join-Path $Root $target) -PathType Leaf)))) {
                throw "$path has a local module missing from the repository inventory: $($node.relativePath)"
            }
            $null = $local.Add($target)
        }
    }
    $local
}

function Get-ArmResourceTypes($Resources, [string]$Parent = '') {
    if ($Resources -is [System.Collections.IDictionary]) { $Resources = $Resources.Values }
    foreach ($resource in $Resources) {
        $type = $resource.type
        if (!$type -or $type.StartsWith('[')) { throw 'A local ARM module has a resource type that cannot be checked statically.' }
        if ($Parent -and !$type.Split('/')[0].Contains('.')) { $type = "$Parent/$type" }
        if (!$resource.existing) { $type }
        Get-ArmResourceTypes $resource.resources $type
        Get-ArmResourceTypes $resource.properties.template.resources
    }
}

function Find-AvmViolations([string]$Root, $Graphs, [string[]]$Local, [hashtable]$Modules) {
    foreach ($path in ($Local | Sort-Object -CaseSensitive)) {
        $resources = if ($Graphs.Contains($path)) {
            foreach ($node in $Graphs[$path]) {
                if ($node.type -cne '<module>' -and !$node.isExisting) {
                    @{ type = $node.type; location = "${path}:$($node.range.start.line + 1)" }
                }
            }
        } else {
            $template = Get-Content -LiteralPath (Join-Path $Root $path) -Raw | ConvertFrom-Json -AsHashtable
            if (!$template.Contains('resources')) { throw "No resources inventory in $path." }
            foreach ($type in Get-ArmResourceTypes $template.resources) { @{ type = $type; location = $path } }
        }
        foreach ($resource in $resources) {
            if ($Modules.ContainsKey($resource.type)) {
                $choices = ($Modules[$resource.type] | Sort-Object -CaseSensitive |
                    ForEach-Object { "br/public:${_}:<version>" }) -join ', '
                "$($resource.location): AVM-001: local module creates $($resource.type). Use a pinned published AVM ($choices)."
            }
        }
    }
}

if ($MyInvocation.InvocationName -eq '.') { return }
try {
    $root = (Resolve-Path -LiteralPath $Repository).Path
    $paths = & git -C $root ls-files -z --cached --others --exclude-standard -- ':(glob,icase)**/*.bicep'
    if ($LASTEXITCODE) { throw "Could not list Bicep sources (exit $LASTEXITCODE)." }
    $files = @(($paths -join [Environment]::NewLine) -split '\x00' | Where-Object {
        $_ -and (Test-Path -LiteralPath (Join-Path $root $_) -PathType Leaf)
    } | Sort-Object -CaseSensitive -Unique)
    $policy = Get-Content -LiteralPath (Join-Path $root 'governance/avm-first.json') -Raw | ConvertFrom-Json -AsHashtable
    $entryPoints = $policy.deploymentEntryPoints
    if ($policy.ruleId -cne 'AVM-001' -or !$entryPoints.Count -or ($entryPoints | Where-Object { $_ -cnotin $files })) {
        throw 'The AVM policy must reference existing deployment entry points.'
    }
    $modules = ConvertFrom-AvmCatalog (Get-AvmCatalog)
    $start = [Diagnostics.ProcessStartInfo]::new($Bicep)
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.ArgumentList.Add('jsonrpc')
    $start.ArgumentList.Add('--stdio')
    $process = [Diagnostics.Process]::Start($start)
    try {
        $id = 0
        $graphs = [Collections.Specialized.OrderedDictionary]::new([StringComparer]::Ordinal)
        foreach ($path in $files) {
            $id++
            $result = Invoke-BicepRpc $process $id 'getDeploymentGraph' (Join-Path $root $path)
            if ($result.nodes -isnot [array]) { throw "Missing deployment graph for $path." }
            $graphs[$path] = $result.nodes
        }
        $local = @(Get-LocalModules $root $graphs $entryPoints)
        foreach ($path in ($local | Sort-Object -CaseSensitive)) {
            if (!$graphs.Contains($path)) { continue }
            $id++
            $compiled = Invoke-BicepRpc $process $id 'compile' (Join-Path $root $path)
            if (!$compiled.success) {
                $errors = ($compiled.diagnostics | Where-Object level -eq 'error' | ForEach-Object message) -join '; '
                throw "$path failed Bicep compilation. $errors"
            }
        }
        $violations = @(Find-AvmViolations $root $graphs $local $modules)
    } finally {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
} catch {
    [Console]::Error.WriteLine("AVM-001: evaluation failed: $($_.Exception.Message)")
    exit 2
}
foreach ($finding in $violations) { [Console]::Error.WriteLine($finding) }
"AVM-001: checked $($local.Count) local modules against $($modules.Count) published AVM resource types; $($violations.Count) violations."
if ($violations.Count) { exit 1 }
