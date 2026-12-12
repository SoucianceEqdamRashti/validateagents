#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Model,
    [Parameter(Mandatory)][string]$Report
)
$ErrorActionPreference = 'Stop'
$root = (Get-Location).Path
$data = Get-Content -LiteralPath $Model -Raw | ConvertFrom-Json -AsHashtable
$mapped = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$problems = [Collections.Generic.List[string]]::new()
foreach ($item in $data.elements.GetEnumerator()) {
    $metadata = $item.Value.metadata
    if (!$metadata -or !$metadata.Contains('csproj')) { continue }
    if ($metadata.csproj -isnot [string] -or !$metadata.csproj) {
        $problems.Add("Expected one csproj path on model element: $($item.Key)")
        continue
    }
    $mapped.Add($item.Key, $metadata.csproj)
}
$declared = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($relation in $data.relations.Values) {
    $source = $relation.source.model
    $target = $relation.target.model
    if ($mapped.ContainsKey($source) -and $mapped.ContainsKey($target)) {
        $null = $declared.Add("$($mapped[$source]) -> $($mapped[$target])")
    }
}
$inventory = & git ls-files -z --cached --others --exclude-standard -- '*.csproj'
if ($LASTEXITCODE) { throw "Could not list project files (exit $LASTEXITCODE)." }
$projects = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($path in (($inventory -join [Environment]::NewLine) -split '\x00')) {
    if ($path) { $null = $projects.Add($path) }
}
if (!$projects.Count) { throw 'No .NET projects were discovered.' }
$actual = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($project in $projects) {
    $xml = [xml](Get-Content -LiteralPath $project -Raw)
    $parent = Split-Path -Parent (Join-Path $root $project)
    foreach ($reference in $xml.SelectNodes('//*[local-name()="ProjectReference"][@Include]')) {
        $include = $reference.GetAttribute('Include').Replace('\','/')
        $target = [IO.Path]::GetRelativePath($root, [IO.Path]::GetFullPath($include, $parent)).Replace('\','/')
        if ($projects.Contains($target)) { $null = $actual.Add("$project -> $target") }
    }
    $output = & dotnet msbuild $project '-nologo' '-p:Configuration=Release' '-getItem:ProjectReference'
    if ($LASTEXITCODE) { throw "Could not evaluate project references for $project (exit $LASTEXITCODE)." }
    $evaluated = ($output -join [Environment]::NewLine) | ConvertFrom-Json -AsHashtable
    foreach ($reference in $evaluated.Items.ProjectReference) {
        $target = [IO.Path]::GetRelativePath($root, $reference.FullPath).Replace('\','/')
        if ($projects.Contains($target)) { $null = $actual.Add("$project -> $target") }
    }
}
$counts = [Collections.Generic.Dictionary[string,int]]::new([StringComparer]::Ordinal)
foreach ($path in $mapped.Values) {
    $counts[$path] = if ($counts.ContainsKey($path)) { $counts[$path] + 1 } else { 1 }
}
foreach ($project in ($projects | Sort-Object -CaseSensitive)) {
    if (!$counts.ContainsKey($project)) { $problems.Add("Project missing from model: $project") }
}
foreach ($item in ($counts.GetEnumerator() | Sort-Object -Property Key -CaseSensitive)) {
    if (!$projects.Contains($item.Key)) { $problems.Add("Model project does not exist: $($item.Key)") }
    if ($item.Value -gt 1) { $problems.Add("Project mapped more than once: $($item.Key)") }
}
foreach ($reference in ($actual | Sort-Object -CaseSensitive)) {
    if (!$declared.Contains($reference)) { $problems.Add("Reference missing from model: $reference") }
}
foreach ($reference in ($declared | Sort-Object -CaseSensitive)) {
    if (!$actual.Contains($reference)) { $problems.Add("Model reference not in code: $reference") }
}
$result = if ($problems.Count) { $problems } else { 'Model matches the projects' }
Set-Content -LiteralPath $Report -Value $result -Encoding utf8
$result
if ($problems.Count) { exit 1 }
