# Run after the final MSBuild restore, on the same runner and with the
# same solution configuration as Build. Never rewrite project.assets.json.
[CmdletBinding()]
param(
    [string]$Solution = "NosGm.sln",
    [string]$Configuration = "Release",
    [string]$Platform = "x64"
)
$ErrorActionPreference = "Stop"
if ($env:NosGmLegacyBuild -ne "true") {
    throw "This check requires the isolated legacy restore environment."
}
$solutionPath = (Resolve-Path -LiteralPath $Solution).Path
$root = Split-Path -Parent $solutionPath
$solutionText = Get-Content -LiteralPath $solutionPath -Raw
$queue = [System.Collections.Generic.Queue[string]]::new()
$seen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$platforms = @{}
foreach ($entry in [regex]::Matches($solutionText, '(?m)^Project\("[^"]+"\) = "[^"]+", "([^"]+\.csproj)", "(\{[^}]+\})"')) {
    $project = [IO.Path]::GetFullPath((Join-Path $root $entry.Groups[1].Value))
    $key = [regex]::Escape($entry.Groups[2].Value + "." + $Configuration + "|" + $Platform + ".ActiveCfg")
    $mapping = [regex]::Match($solutionText, "(?m)^\s*$key\s*=\s*([^|\r\n]+)\|([^\r\n]+)")
    if (-not $mapping.Success) { throw "Missing solution platform mapping: $project" }
    $platforms[$project] = @($mapping.Groups[1].Value.Trim(), $mapping.Groups[2].Value.Trim().Replace(" ", ""))
    $queue.Enqueue($project)
}
if ($queue.Count -eq 0) { throw "No solution projects discovered." }
$sdkCount = 0
while ($queue.Count -gt 0) {
    $project = $queue.Dequeue()
    if (-not $seen.Add($project)) { continue }
    [xml]$xml = Get-Content -LiteralPath $project -Raw
    $projectDir = Split-Path -Parent $project
    # Discover the transitive project graph including the bridge projects
    # not explicitly listed in the solution.
    foreach ($reference in $xml.SelectNodes("//*[local-name()='ProjectReference'][@Include]")) {
        $include = $reference.GetAttribute("Include")
        if ($include.Contains('$(') -or $include.Contains('*')) {
            throw "Cannot statically audit project reference '$include' in $project"
        }
        $next = [IO.Path]::GetFullPath((Join-Path $projectDir $include))
        if (-not (Test-Path -LiteralPath $next -PathType Leaf)) {
            throw "Missing referenced project: $next"
        }
        $queue.Enqueue($next)
    }
    if ([string]::IsNullOrEmpty($xml.DocumentElement.GetAttribute("Sdk"))) { continue }
    $sdkCount++
    $cfg = $Configuration
    $arch = "AnyCPU"
    if ($platforms.ContainsKey($project)) {
        $cfg = $platforms[$project][0]
        $arch = $platforms[$project][1]
    }
    $propertiesOutput = & msbuild $project /nologo /nr:false "/p:Configuration=$cfg" "/p:Platform=$arch" /p:NosGmLegacyBuild=true /getProperty:TargetFramework,TargetFrameworkMoniker,RuntimeIdentifier,RuntimeIdentifiers,PlatformTarget,Prefer32Bit,ProjectAssetsFile,MSBuildProjectExtensionsPath
    if ($LASTEXITCODE -ne 0) { throw "SDK property evaluation failed: $project" }
    $p = ($propertiesOutput -join [Environment]::NewLine | ConvertFrom-Json).Properties
    if ([string]::IsNullOrWhiteSpace($p.TargetFramework)) { throw "Missing legacy target framework: $project" }
    if ($p.TargetFramework -match '^net10\.') { throw "Modern target leaked into legacy evaluation: $project" }
    $assetsPath = $p.ProjectAssetsFile
    if ([string]::IsNullOrWhiteSpace($assetsPath)) {
        $assetsPath = Join-Path $p.MSBuildProjectExtensionsPath "project.assets.json"
    }
    if (-not [IO.Path]::IsPathRooted($assetsPath)) {
        $assetsPath = Join-Path $projectDir $assetsPath
    }
    if (-not (Test-Path -LiteralPath $assetsPath -PathType Leaf)) {
        throw "Missing restored assets: $assetsPath"
    }
    $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json -AsHashtable
    $frameworks = @($p.TargetFramework, $p.TargetFrameworkMoniker) | Where-Object { $_ }
    foreach ($key in $assets.project.frameworks.Keys) {
        if ($assets.project.frameworks[$key].targetAlias -eq $p.TargetFramework) { $frameworks += $key }
    }
    $keys = @($assets.targets.Keys)
    $requiredRids = @($p.RuntimeIdentifier) + @($p.RuntimeIdentifiers -split ';')
    # Explicitly exercise both native Windows targets of the benchmark even
    # when SDK evaluation has not inferred a RuntimeIdentifier yet.
    if ([IO.Path]::GetFileName($project) -eq "PathFinderBenchmark.csproj") {
        $requiredRids += @("win-x86", "win-x64")
    }
    $requiredRids = @($requiredRids | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Sort-Object -Unique)
    if (-not @($frameworks | Where-Object { $keys -contains $_ }).Count) {
        throw "Missing target $($p.TargetFramework) in $assetsPath. Available: $($keys -join ', ')"
    }
    foreach ($rid in $requiredRids) {
        if (-not @($frameworks | Where-Object { $keys -contains "$_/$rid" }).Count) {
            throw "Missing target $($p.TargetFramework)/$rid in $assetsPath. Available: $($keys -join ', ')"
        }
    }
    Write-Host "[PASS] $([IO.Path]::GetFileName($project)) framework=$($p.TargetFramework) platform=$arch target=$($p.PlatformTarget) prefer32=$($p.Prefer32Bit) RIDs=$($requiredRids -join ';')"
}
if ($sdkCount -lt 8) { throw "Unexpectedly incomplete SDK project graph: $sdkCount projects." }
Write-Host "[PASS] Restored assets verified for $sdkCount SDK projects across $($seen.Count) solution/dependency projects."
